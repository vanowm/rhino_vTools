$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere -PathType Leaf)) {
    throw 'Sweep2 needs Visual Studio 2022 Build Tools with the v142 C++ toolset and Windows SDK 19041.'
}
$msbuild = & $vswhere -latest -products '*' -find 'MSBuild/Current/Bin/MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) {
    throw 'Sweep2 could not find Visual Studio MSBuild.'
}
$project = Join-Path $PSScriptRoot 'Native\Sweep2\vTools.Sweep2.Native.vcxproj'
& $msbuild $project /nologo /v:minimal /p:Configuration=Release /p:Platform=x64
exit $LASTEXITCODE
