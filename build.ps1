param(
    [switch]$Publish,
    [switch]$ReleaseTargets,
    [switch]$Rebuild,
    [switch]$ComposeOnly,
    [string]$Message,
    [switch]$NoRetry
)

$releaseLockPollSeconds = 2 # Delay in seconds between Release DLL lock checks.

function Test-InteractiveBuildInput {
    param(
        [string[]]$LaunchArguments = [Environment]::GetCommandLineArgs(),
        [bool]$Interactive = (-not [Console]::IsInputRedirected -and -not [Console]::IsOutputRedirected)
    )
    if (-not $Interactive -or $env:CI -or $env:TF_BUILD -or $env:GITHUB_ACTIONS -or $env:CODEX_CI) {
        return $false
    }
    return -not ($LaunchArguments | Where-Object { $_ -match '^[-/]noni' })
}

function Test-ExplorerBuildLaunch {
    param(
        [Parameter(Mandatory = $true)][string]$ScriptPath,
        [string[]]$LaunchArguments = [Environment]::GetCommandLineArgs(),
        [bool]$Interactive = (-not [Console]::IsInputRedirected -and -not [Console]::IsOutputRedirected)
    )

    if (-not $Interactive -or $env:CI -or $env:TF_BUILD -or $env:GITHUB_ACTIONS) {
        return $false
    }
    if ($LaunchArguments | Where-Object { $_ -match '^[-/](?:noe(?:xit)?|noni(?:nteractive)?)$' }) {
        return $false
    }

    $scriptLaunch = $false
    for ($index = 1; $index -lt $LaunchArguments.Count; $index++) {
        if ([string]::Equals($LaunchArguments[$index], $ScriptPath, [StringComparison]::OrdinalIgnoreCase)) {
            $scriptLaunch = $true
            break
        }
        if ($LaunchArguments[$index] -match '^[-/](?:f|fi|fil|file)$' -and $index + 1 -lt $LaunchArguments.Count) {
            $scriptLaunch = [string]::Equals($LaunchArguments[$index + 1], $ScriptPath, [StringComparison]::OrdinalIgnoreCase)
            break
        }
        if ($LaunchArguments[$index] -match '^[-/](?:c|co|com|comm|comma|comman|command)$') {
            $command = $LaunchArguments[($index + 1)..($LaunchArguments.Count - 1)] -join ' '
            $tokens = $null; $parseErrors = $null
            $ast = [Management.Automation.Language.Parser]::ParseInput($command, [ref]$tokens, [ref]$parseErrors)
            $scriptLaunch = $null -ne $ast.Find({
                param($node)
                $node -is [Management.Automation.Language.CommandAst] -and
                    [string]::Equals($node.GetCommandName(), $ScriptPath, [StringComparison]::OrdinalIgnoreCase)
            }, $true)
            break
        }
    }
    if (-not $scriptLaunch) { return $false }

    try {
        $process = Get-CimInstance Win32_Process -Filter "ProcessId = $PID" -ErrorAction Stop
        # Only follow transient launch intermediaries, never an existing PowerShell session.
        for ($depth = 0; $depth -lt 4 -and $process.ParentProcessId; $depth++) {
            $process = Get-CimInstance Win32_Process -Filter ("ProcessId = " + $process.ParentProcessId) -ErrorAction Stop
            if ($process.Name -ieq 'explorer.exe') { return $true }
            if ($process.Name -ieq 'cmd.exe' -and $process.CommandLine -match '(?:^|\s)/c(?:\s|$)') { continue }
            if ($process.Name -in @('WindowsTerminal.exe', 'OpenConsole.exe', 'conhost.exe')) { continue }
            return $false
        }
    } catch {
        return $false
    }
    return $false
}

function Test-BuildOutputIssue {
    param([object]$Value)
    if ($Value -is [Management.Automation.WarningRecord] -or $Value -is [Management.Automation.ErrorRecord]) { return $true }
    $text = [regex]::Replace([string]$Value, '\x1B\[[0-?]*[ -/]*[@-~]', '').Trim()
    if ($text -match '^(?:0 Warning\(s\)|0 Error\(s\))$') { return $false }
    return $text -match '(?i)(?:^|\s)(?:warning|error)(?:\s+[A-Z]+\d+)?\s*:|^[1-9]\d*\s+(?:warning|error)\(s\)|^build\s+failed\b|^Write-Error\b'
}

function Write-CompilerOutput {
    param([Parameter(ValueFromPipeline = $true)][AllowNull()][object]$Value)
    process {
        if (Test-BuildOutputIssue $Value) { $script:buildHadIssues = $true }
        if ($Value -is [string] -and $Value -match '^\s*Completed Rhino \d+ / net\S+ \(\w+\) - \S+\s*$') {
            Write-Host $Value.Trim() -ForegroundColor Green
        } else {
            Write-Host $Value
        }
    }
}

function Test-PauseBuildWindow {
    param([bool]$Explorer, [bool]$Completed, [bool]$HadIssues)
    return $Explorer -and (-not $Completed -or $HadIssues)
}

function Update-InstalledToolbar {
    $sync = Join-Path $PSScriptRoot 'Toolbar\SyncToolbarIcons.ps1'
    if (-not (Test-Path -LiteralPath $sync -PathType Leaf)) { return }
    try {
        & powershell -NoProfile -ExecutionPolicy Bypass -File $sync -CheckOnly 2>&1 | ForEach-Object {
            if (Test-BuildOutputIssue $_) { $script:buildHadIssues = $true }
            Write-Host $_
        }
        $checkExitCode = $LASTEXITCODE
        if ($checkExitCode -eq 0) { Write-Host 'Installed toolbar buttons and icons are current.'; return }
        if ($checkExitCode -ne 2) { throw 'Could not check installed toolbar contents.' }
        Write-Host 'Synchronizing changed toolbar buttons and icons...' -ForegroundColor Cyan
        & powershell -NoProfile -ExecutionPolicy Bypass -File $sync 2>&1 | ForEach-Object {
            if (Test-BuildOutputIssue $_) { $script:buildHadIssues = $true }
            Write-Host $_
        }
        if ($LASTEXITCODE -ne 0) { throw 'Close Rhino and run build.ps1 again to finish the toolbar update.' }
    } catch {
        $script:buildHadIssues = $true
        Write-Warning "Toolbar synchronization failed: $($_.Exception.Message)"
    }
}

$script:buildHadIssues = $false
$script:buildCompletedCleanly = $false
$script:lockRetryDeclined = $false
$script:waitingForReleaseUnlock = $false

$pauseForExplorer = -not $ComposeOnly -and (Test-ExplorerBuildLaunch -ScriptPath $PSCommandPath)
$canRetryRelease = -not $ComposeOnly -and -not $NoRetry -and (Test-InteractiveBuildInput)
# Finally also covers current-output skips, locked DLLs, and nonzero build exits.
try {
Set-Location $PSScriptRoot

$projectFile = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.csproj' -File | Select-Object -First 1
if (-not $projectFile) {
    $script:buildHadIssues = $true; Write-Error "No project file found in $PSScriptRoot."
    $script:buildHadIssues = $true; exit 1
}

$projectName = [System.IO.Path]::GetFileNameWithoutExtension($projectFile.Name)
$gitDirectory = Join-Path $PSScriptRoot '.git'
$pendingFile = Join-Path $PSScriptRoot '.git\release-pending-message.txt'
$helpGeneratorPath = Join-Path $PSScriptRoot 'GenerateCommandHelp.ps1'
$helpSourcePath = Join-Path $PSScriptRoot 'README.md'
$helpTemplatePath = Join-Path $PSScriptRoot 'Help\vToolsHelp.template.html'
$generatedHelpPath = Join-Path $PSScriptRoot 'Help\vToolsHelp.html'
$helpStampPath = Join-Path $PSScriptRoot 'obj\CommandHelp.stamp'

function Normalize-ChangedTextFiles {
    $changedPaths = @(
        & git diff --name-only --diff-filter=ACMRTUXB
        & git diff --cached --name-only --diff-filter=ACMRTUXB
        & git ls-files --others --exclude-standard
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        Sort-Object -Unique
    if ($LASTEXITCODE -ne 0) {
        throw 'Unable to enumerate changed files for CRLF normalization.'
    }

    $normalizedCount = 0
    foreach ($relativePath in $changedPaths) {
        $attribute = & git check-attr eol -- $relativePath
        if ($LASTEXITCODE -ne 0 -or $attribute -notmatch ':\s+eol:\s+crlf$') {
            continue
        }

        $fullPath = Join-Path $PSScriptRoot $relativePath
        if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
            continue
        }

        $bytes = [System.IO.File]::ReadAllBytes($fullPath)
        if ($bytes.Length -eq 0 -or $bytes -contains 0) {
            continue
        }

        $hasUtf8Bom = $bytes.Length -ge 3 -and
            $bytes[0] -eq 0xEF -and
            $bytes[1] -eq 0xBB -and
            $bytes[2] -eq 0xBF
        $offset = if ($hasUtf8Bom) { 3 } else { 0 }
        $strictUtf8 = New-Object System.Text.UTF8Encoding($false, $true)
        try {
            $text = $strictUtf8.GetString($bytes, $offset, $bytes.Length - $offset)
        } catch {
            continue
        }

        $normalized = [System.Text.RegularExpressions.Regex]::Replace(
            $text,
            '\r\n|\r|\n',
            "`r`n")
        if ([string]::Equals(
                $text,
                $normalized,
                [System.StringComparison]::Ordinal)) {
            continue
        }

        $encoding = New-Object System.Text.UTF8Encoding($hasUtf8Bom)
        [System.IO.File]::WriteAllText($fullPath, $normalized, $encoding)
        $normalizedCount++
    }

    if ($normalizedCount -gt 0) {
        $fileLabel = if ($normalizedCount -eq 1) { 'file' } else { 'files' }
        Write-Host "Normalized $normalizedCount changed text $fileLabel to CRLF." -ForegroundColor Green
    }
}

function Update-CommandHelp {
    $inputs = Get-Item -LiteralPath @($helpGeneratorPath, $helpSourcePath, $helpTemplatePath) -ErrorAction Stop
    $stamp = Get-Item -LiteralPath $helpStampPath -ErrorAction SilentlyContinue
    if (-not $stamp -or -not (Test-Path -LiteralPath $generatedHelpPath -PathType Leaf) -or
        ($inputs | Where-Object LastWriteTimeUtc -gt $stamp.LastWriteTimeUtc)) {
        & powershell -NoProfile -ExecutionPolicy Bypass -File $helpGeneratorPath `
            -SourcePath $helpSourcePath `
            -TemplatePath $helpTemplatePath `
            -OutputPath $generatedHelpPath `
            -StampPath $helpStampPath
        if ($LASTEXITCODE -ne 0) {
            throw "Command-help generation failed with exit code $LASTEXITCODE."
        }
    }

    $generatedHash = (Get-FileHash -LiteralPath $generatedHelpPath -ErrorAction Stop).Hash
    foreach ($relativeOutputPath in $helpOutputPaths) {
        $outputPath = Join-Path $PSScriptRoot $relativeOutputPath
        $outputDirectory = Split-Path -Parent $outputPath
        if (-not (Test-Path -LiteralPath $outputDirectory -PathType Container)) {
            continue
        }

        if (-not (Test-Path -LiteralPath $outputPath -PathType Leaf) -or
            (Get-FileHash -LiteralPath $outputPath -ErrorAction Stop).Hash -ne $generatedHash) {
            Copy-Item -LiteralPath $generatedHelpPath -Destination $outputPath -Force -ErrorAction Stop
        }
    }
}

function Test-FileLocked {
    param([Parameter(Mandatory = $true)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        return $false
    }

    $stream = $null
    try {
        $stream = [System.IO.File]::Open(
            $Path,
            [System.IO.FileMode]::Open,
            [System.IO.FileAccess]::ReadWrite,
            [System.IO.FileShare]::None)
        return $false
    } catch [System.IO.FileNotFoundException] {
        return $false
    } catch [System.IO.DirectoryNotFoundException] {
        return $false
    } catch [System.IO.IOException] {
        $code = $_.Exception.GetBaseException().HResult -band 0xffff
        if ($code -in 32, 33, 1224) { return $true } # Sharing violation, lock violation, or a mapped file.
        throw
    } catch [System.UnauthorizedAccessException] {
        throw "Cannot check write access to '$Path': $($_.Exception.GetBaseException().Message)"
    } finally {
        if ($null -ne $stream) {
            $stream.Dispose()
        }
    }
}

function Get-LockedReleaseDlls {
    foreach ($relativePath in $releaseDllPaths) {
        $dllPath = Join-Path $PSScriptRoot $relativePath
        if (Test-FileLocked -Path $dllPath) { $dllPath }
    }
}

function Wait-ReleaseLockRetry {
    param([string[]]$Paths, [string]$Action)
    if (-not $waitForReleaseUnlock -and -not $canRetryRelease) { return $false }
    Write-Host 'Waiting for locked Release DLLs:' -ForegroundColor Yellow
    $Paths | ForEach-Object { Write-Host "  $_" -ForegroundColor Yellow }
    if ($waitForReleaseUnlock) {
        Write-Host "Close Rhino or the app using the DLL. The build will $Action automatically. Press Ctrl+C to cancel."
        $script:waitingForReleaseUnlock = $true
        do {
            Start-Sleep -Seconds $releaseLockPollSeconds
            $locked = @(Get-LockedReleaseDlls)
        } while ($locked.Count -gt 0)
        $script:waitingForReleaseUnlock = $false
        Write-Host 'Release DLLs are available; continuing.' -ForegroundColor Green
        return $true
    }
    try {
        $answer = Read-Host "Close Rhino or the app using the DLL, then press Enter to $Action, or type Q to stop"
        if ($null -ne $answer -and [string]::IsNullOrWhiteSpace($answer)) { return $true }
        $script:lockRetryDeclined = $true
    } catch { }
    return $false
}

function Resolve-ReleaseOutputDirectory {
    param([Parameter(Mandatory = $true)][string]$RelativeDllPath)

    $releaseRoot = [System.IO.Path]::GetFullPath(
        (Join-Path $PSScriptRoot 'bin\Release')).TrimEnd('\') + '\'
    $outputDirectory = [System.IO.Path]::GetFullPath(
        (Join-Path $PSScriptRoot (Split-Path -Parent $RelativeDllPath)))
    if (-not $outputDirectory.StartsWith(
            $releaseRoot,
            [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to manage Release output outside '$releaseRoot': $outputDirectory"
    }
    return $outputDirectory
}

function New-ReleaseOutputSnapshot {
    param([Parameter(Mandatory = $true)][string[]]$DllPaths)

    $snapshotRoot = Join-Path -Path ([System.IO.Path]::GetTempPath()) -ChildPath ("$projectName-release-" + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $snapshotRoot -Force -ErrorAction Stop | Out-Null

    $entries = [System.Collections.Generic.List[object]]::new()
    foreach ($relativeDllPath in $DllPaths) {
        $outputDirectory = Resolve-ReleaseOutputDirectory -RelativeDllPath $relativeDllPath
        $releaseRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'bin\Release')).TrimEnd('\') + '\'
        $snapshotDirectory = Join-Path $snapshotRoot $outputDirectory.Substring($releaseRoot.Length)
        $existed = Test-Path -LiteralPath $outputDirectory -PathType Container
        if ($existed) {
            New-Item -ItemType Directory -Path $snapshotDirectory -Force -ErrorAction Stop | Out-Null
            Get-ChildItem -LiteralPath $outputDirectory -Force |
                Copy-Item -Destination $snapshotDirectory -Recurse -Force -ErrorAction Stop
        }
        $entries.Add([pscustomobject]@{
            OutputDirectory = $outputDirectory
            SnapshotDirectory = $snapshotDirectory
            Existed = $existed
        })
    }

    return [pscustomobject]@{
        Root = $snapshotRoot
        Entries = $entries.ToArray()
    }
}

function Restore-ReleaseOutputSnapshot {
    param([Parameter(Mandatory = $true)]$Snapshot)

    foreach ($entry in $Snapshot.Entries) {
        $outputDirectory = [System.IO.Path]::GetFullPath($entry.OutputDirectory)
        $releaseRoot = [System.IO.Path]::GetFullPath(
            (Join-Path $PSScriptRoot 'bin\Release')).TrimEnd('\') + '\'
        if (-not $outputDirectory.StartsWith(
                $releaseRoot,
                [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to restore Release output outside '$releaseRoot': $outputDirectory"
        }

        # Roll back compiler artifacts only; live profiles, toolbars and diagnostics may
        # have changed since the build began and must never be deleted or overwritten.
        New-Item -ItemType Directory -Path $outputDirectory -Force -ErrorAction Stop | Out-Null
        foreach ($name in @("$projectName.dll", "$projectName.pdb", "$projectName.deps.json", "$projectName.runtimeconfig.json", "${projectName}Help.html")) {
            $destination = Join-Path $outputDirectory $name
            $source = Join-Path $entry.SnapshotDirectory $name
            if ($entry.Existed -and (Test-Path -LiteralPath $source -PathType Leaf)) {
                if ((Test-Path -LiteralPath $destination -PathType Leaf) -and
                    (Get-FileHash -LiteralPath $source).Hash -eq (Get-FileHash -LiteralPath $destination).Hash) {
                    continue
                }
                Copy-Item -LiteralPath $source -Destination $destination -Force -ErrorAction Stop
            } elseif (Test-Path -LiteralPath $destination -PathType Leaf) {
                Remove-Item -LiteralPath $destination -Force -ErrorAction Stop
            }
        }
    }
}

function Remove-ReleaseOutputSnapshot {
    param([Parameter(Mandatory = $true)]$Snapshot)

    $temporaryRoot = [System.IO.Path]::GetFullPath(
        [System.IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    $snapshotRoot = [System.IO.Path]::GetFullPath($Snapshot.Root)
    if (-not $snapshotRoot.StartsWith(
            $temporaryRoot,
            [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to remove snapshot outside '$temporaryRoot': $snapshotRoot"
    }
    if (Test-Path -LiteralPath $snapshotRoot) {
        Remove-Item -LiteralPath $snapshotRoot -Recurse -Force -ErrorAction Stop
    }
}

if (-not $Publish -and -not $ComposeOnly -and -not [string]::IsNullOrWhiteSpace($Message)) {
    $script:buildHadIssues = $true; Write-Error 'The -Message option is only valid with -Publish or -ComposeOnly.'
    $script:buildHadIssues = $true; exit 1
}

if ($Publish -or $ComposeOnly) {
    if (-not (Test-Path -LiteralPath $gitDirectory -PathType Container)) {
        $script:buildHadIssues = $true; Write-Error 'Publishing requires a Git working copy. Run build.ps1 without -Publish for a standalone build.'
        $script:buildHadIssues = $true; exit 1
    }

    try {
        Normalize-ChangedTextFiles
    } catch {
        $script:buildHadIssues = $true; Write-Error "Unable to normalize changed text files: $($_.Exception.Message)"
        $script:buildHadIssues = $true; exit 1
    }

    $messageWasSupplied = -not [string]::IsNullOrWhiteSpace($Message)
    $messageWasPrompted = $false

    if ($messageWasSupplied) {
        $summary = $Message.Trim()
    } elseif (Test-Path -LiteralPath $pendingFile) {
        $summary = [System.IO.File]::ReadAllText($pendingFile).Trim()
        Write-Host "Using existing semantic pending message: $summary" -ForegroundColor Green
    } elseif ($ComposeOnly) {
        $script:buildHadIssues = $true; Write-Error 'A semantic release message is required. Supply it with -Message.'
        $script:buildHadIssues = $true; exit 1
    } else {
        $promptedMessage = Read-Host 'Describe net plug-in and build changes relative to HEAD; omit intermediate changes that were later reverted'
        $summary = if ($null -eq $promptedMessage) { '' } else { $promptedMessage.Trim() }
        $messageWasPrompted = $true
    }

    $genericPart = '(?i)(^|;\s*)(?:add commands?:\s*[^;]+|update commands?:\s*[^;]+|[^:;]+:\s*update|build:\s*(?:align release workflow|publish release binary)|maintenance:\s*apply project updates)(?=\s*(?:;|$))'
    if ([string]::IsNullOrWhiteSpace($summary) -or $summary.Length -lt 20 -or $summary -match $genericPart) {
        $script:buildHadIssues = $true; Write-Error 'The release message must describe the actual behavior changed; category-only summaries such as "panel: update" are rejected.'
        $script:buildHadIssues = $true; exit 1
    }

    if ($summary -match '(?i)\b[^\s;]+\.py\b') {
        $script:buildHadIssues = $true; Write-Error 'Release messages must describe plug-in behavior without naming source script files.'
        $script:buildHadIssues = $true; exit 1
    }

    if ($messageWasSupplied -or $messageWasPrompted) {
        $encoding = New-Object System.Text.UTF8Encoding($false)
        [System.IO.File]::WriteAllText($pendingFile, $summary, $encoding)
        Write-Host "Saved semantic pending message: $summary" -ForegroundColor Green
    }

    if ($ComposeOnly) { $script:buildCompletedCleanly = $true; exit 0 }
}

try {
    [xml]$options = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Build.Options.props') -Raw -ErrorAction Stop
    $usePublishTargets = $Publish -or $ReleaseTargets
    $variants = @(& (Join-Path $PSScriptRoot 'GetEnabledBuildTargets.ps1') -Options $options -ForPublish:$usePublishTargets)
    $waitNodes = @($options.SelectNodes('/Project/PropertyGroup/WaitForReleaseDllUnlock'))
    $waitConfigured = $false
    if ($waitNodes.Count -ne 1 -or -not [bool]::TryParse($waitNodes[0].InnerText.Trim(), [ref]$waitConfigured)) {
        throw 'Set WaitForReleaseDllUnlock to true or false exactly once in Build.Options.props.'
    }
    $waitForReleaseUnlock = $waitConfigured -and -not $NoRetry
} catch {
    $script:buildHadIssues = $true; Write-Error $_
    exit 1
}
$releaseDllPaths = @($variants | ForEach-Object { "bin\Release\Rhino$($_.Host)\$($_.Runtime)\$projectName.dll" })
$helpOutputPaths = @(foreach ($variant in $variants) {
    foreach ($configuration in 'Release', 'Debug') {
        "bin\$configuration\Rhino$($variant.Host)\$($variant.Runtime)\vToolsHelp.html"
    }
})
$targetNames = ($variants | ForEach-Object { "Rhino $($_.Host) / $($_.Runtime)" }) -join ', '
$targetOverrides = @()
if ($usePublishTargets) {
    $targetOverrides = @($variants | ForEach-Object { "-p:$($_.Option)=true" })
    if (-not ($variants | Where-Object Host -EQ 9)) {
        $targetOverrides += '-p:BuildRhino9Net10=false'
    }
    $action = if ($Publish) { 'Publishing' } else { 'Building' }
    Write-Host "$action release targets: $targetNames (local build options unchanged)" -ForegroundColor Cyan
} else {
    Write-Host "Enabled build targets: $targetNames" -ForegroundColor Cyan
}

try {
    Write-Host "${projectName}: checking command help..." -ForegroundColor Cyan
    Update-CommandHelp
} catch {
    $script:buildHadIssues = $true; Write-Error "Unable to update command help: $($_.Exception.Message)"
    $script:buildHadIssues = $true; exit 1
}

$sourceFiles = Get-ChildItem -LiteralPath $PSScriptRoot -Recurse -File -Filter '*.cs' |
    Where-Object {
        $_.FullName -notmatch '\\(bin|obj|logs|backups|\.git)\\' -and
        $_.Name -notlike '*.Generated*'
    }
$latestSource = $sourceFiles | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
$expectedVersion = if ($latestSource) {
    $latestSource.LastWriteTime.ToString('yy.M.d.Hmm')
} else {
    [DateTime]::Now.ToString('yy.M.d.Hmm')
}
$releaseOutputsCurrent = $null -ne $latestSource
$sweep2Inputs = @('Commands/vSweep2.Native.cpp', 'Commands/vSweep2.Native.h',
    'Native/Sweep2/vTools.Sweep2.Native.vcxproj', 'BuildSweep2Native.ps1')
$latestSweep2Input = $sweep2Inputs | ForEach-Object { Get-Item -LiteralPath (Join-Path $PSScriptRoot $_) } |
    Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
Write-Host "${projectName} ${expectedVersion}: checking Release outputs..." -ForegroundColor Cyan

foreach ($relativePath in $releaseDllPaths) {
    $dllPath = Join-Path $PSScriptRoot $relativePath
    if (-not (Test-Path -LiteralPath $dllPath -PathType Leaf)) {
        $releaseOutputsCurrent = $false
        break
    }

    $dll = Get-Item -LiteralPath $dllPath
    $dllVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($dll.FullName).FileVersion
    if ($dllVersion -ne $expectedVersion -or $dll.LastWriteTimeUtc -lt $latestSource.LastWriteTimeUtc -or
        $dll.LastWriteTimeUtc -lt $latestSweep2Input.LastWriteTimeUtc) {
        $releaseOutputsCurrent = $false
        break
    }
}

if ($releaseOutputsCurrent -and -not $Rebuild) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Register.ps1') 2>&1 | ForEach-Object { if (Test-BuildOutputIssue $_) { $script:buildHadIssues = $true }; Write-Host $_ }
    if ($LASTEXITCODE -ne 0) { if ($LASTEXITCODE -ne 0) { $script:buildHadIssues = $true }; $script:buildCompletedCleanly = ($LASTEXITCODE -eq 0); exit $LASTEXITCODE }
    Update-InstalledToolbar
    if ($Publish) {
        Write-Host "$projectName Release DLLs already match source version $expectedVersion; skipping compilation." -ForegroundColor Green
        Write-Host 'Continuing publish commit flow with the existing Release outputs.' -ForegroundColor Green
        $publishArguments = @(
            'msbuild',
            $projectFile.FullName,
            '-t:CommitReleaseVersion',
            '-p:Configuration=Release',
            '-p:SkipHostVariantBuild=true',
            "-p:BuildVersion=$expectedVersion",
            "-p:Version=$expectedVersion"
        ) + $targetOverrides
        & dotnet @publishArguments 2>&1 | Write-CompilerOutput
        if ($LASTEXITCODE -ne 0) { $script:buildHadIssues = $true }; $script:buildCompletedCleanly = ($LASTEXITCODE -eq 0); exit $LASTEXITCODE
    }

    Write-Host "$projectName Release DLLs already match source version $expectedVersion; skipping compilation." -ForegroundColor Green
    $script:buildCompletedCleanly = $true; exit 0
}

$buildArguments = @('build', $projectFile.FullName, '-c', 'Release', '--no-incremental') + $targetOverrides
if (-not $Publish) {
    $buildArguments += '-p:AutoCommitVersionOnRelease=false'
}

while ($true) {
    Write-Host 'Checking Release DLL availability...' -ForegroundColor Cyan
    $lockedReleaseDlls = @(Get-LockedReleaseDlls)
    if ($lockedReleaseDlls.Count -gt 0) {
        if (Wait-ReleaseLockRetry -Paths $lockedReleaseDlls -Action 'retry') { continue }
        $script:buildHadIssues = $true
        Write-Host 'WARNING: Release build skipped because the following DLL is locked:' -ForegroundColor Yellow
        $lockedReleaseDlls | ForEach-Object { Write-Host "  $_" -ForegroundColor Yellow }
        if ($Publish) { Write-Host 'The pending message remains for the next build.' -ForegroundColor Yellow }
        $script:buildCompletedCleanly = $true; exit 0
    }

    try {
        Write-Host 'Preserving current Release outputs...' -ForegroundColor Cyan
        $releaseSnapshot = New-ReleaseOutputSnapshot -DllPaths $releaseDllPaths -ErrorAction Stop
    } catch {
        $script:buildHadIssues = $true; Write-Error "Unable to preserve the existing Release outputs before building: $($_.Exception.Message)"
        exit 1
    }
    $buildExitCode = 1
    $buildInvocationException = $null
    try {
        Write-Host "Compiling ${projectName} ${expectedVersion}; streaming compiler output..." -ForegroundColor Cyan
        & dotnet @buildArguments 2>&1 | Write-CompilerOutput
        $buildExitCode = $LASTEXITCODE
    } catch {
        $buildInvocationException = $_
    }
    if ($buildExitCode -eq 0) {
        Remove-ReleaseOutputSnapshot -Snapshot $releaseSnapshot
        break
    }

    $retryAfterRestore = $false
    while ($true) {
        try {
            Restore-ReleaseOutputSnapshot -Snapshot $releaseSnapshot
            Write-Host 'Restored the previous Release outputs after the failed build.' -ForegroundColor Yellow
            break
        } catch {
            $restoreError = $_
            $lockedDuringRestore = @(Get-LockedReleaseDlls)
            if ($lockedDuringRestore.Count -gt 0 -and
                (Wait-ReleaseLockRetry -Paths $lockedDuringRestore -Action 'restore the previous outputs and retry')) {
                $retryAfterRestore = $true
                continue
            }
            $script:buildHadIssues = $true; Write-Warning "Release recovery snapshot retained at '$($releaseSnapshot.Root)'."
            Write-Error "Release build failed and the previous outputs could not be restored: $($restoreError.Exception.Message)"
            exit $buildExitCode
        }
    }
    Remove-ReleaseOutputSnapshot -Snapshot $releaseSnapshot
    if ($null -ne $buildInvocationException) {
        $script:buildHadIssues = $true; Write-Error "Unable to start the Release build: $($buildInvocationException.Exception.Message)"
        exit $buildExitCode
    }
    if ($retryAfterRestore) { continue }

    $lockedAfterBuild = @(Get-LockedReleaseDlls)
    if ($lockedAfterBuild.Count -gt 0) {
        if (Wait-ReleaseLockRetry -Paths $lockedAfterBuild -Action 'retry') { continue }
        $script:buildHadIssues = $true
        Write-Host 'WARNING: Release build failed because the following DLL became locked:' -ForegroundColor Yellow
        $lockedAfterBuild | ForEach-Object { Write-Host "  $_" -ForegroundColor Yellow }
        if ($Publish) { Write-Host 'The pending message remains for the next build.' -ForegroundColor Yellow }
        $script:buildCompletedCleanly = $true; exit 0
    }
    $script:buildHadIssues = $true
    exit $buildExitCode
}

Update-InstalledToolbar
Write-Host "${projectName} ${expectedVersion}: Release build completed." -ForegroundColor Green
$script:buildCompletedCleanly = $true
} finally {
    if (-not $script:lockRetryDeclined -and -not $script:waitingForReleaseUnlock -and
        (Test-PauseBuildWindow -Explorer $pauseForExplorer -Completed $script:buildCompletedCleanly -HadIssues $script:buildHadIssues)) {
        try { [void](Read-Host 'Press Enter to close this build window') } catch { }
    }
}
