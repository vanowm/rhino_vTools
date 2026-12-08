param([xml]$Options, [switch]$ForPublish)

$ErrorActionPreference = 'Stop'
if ($null -eq $Options) {
    [xml]$Options = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Build.Options.props') -Raw
}

function Read-BuildSwitch([string]$Name) {
    $values = @($options.SelectNodes("/Project/PropertyGroup/$Name"))
    $active = $false
    if ($values.Count -ne 1 -or -not [bool]::TryParse($values[0].InnerText.Trim(), [ref]$active)) {
        throw "Set $Name to true or false exactly once in Build.Options.props."
    }
    $active
}

$publishRhino9 = $ForPublish -and (Read-BuildSwitch 'PublishRhino9Net10')
$variants = @(
    @{ Option = 'BuildRhino8Net10'; Host = 8; Runtime = 'net10.0-windows' },
    @{ Option = 'BuildRhino8Net7'; Host = 8; Runtime = 'net7.0-windows' },
    @{ Option = 'BuildRhino9Net10'; Host = 9; Runtime = 'net10.0-windows' }
)
$enabled = @(
    foreach ($variant in $variants) {
        $active = Read-BuildSwitch $variant.Option
        if ($ForPublish) {
            $active = $variant.Host -eq 8 -or $publishRhino9
        }
        if ($active) { [pscustomobject]$variant }
    }
)
if ($enabled.Count -eq 0) { throw 'Enable at least one build target in Build.Options.props.' }
$enabled
