param([ValidateSet(8, 9)][int]$RhinoHostMajor = 8)

$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere -PathType Leaf)) {
    throw 'Sweep2 needs Visual Studio C++ Build Tools and the matching Rhino and Windows SDKs.'
}
$msbuild = & $vswhere -latest -products '*' -find 'MSBuild/Current/Bin/MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) {
    throw 'Sweep2 could not find Visual Studio MSBuild.'
}
$project = Join-Path $PSScriptRoot 'Native\Sweep2\vTools.Sweep2.Native.vcxproj'
& $msbuild $project /nologo /v:minimal /p:Configuration=Release /p:Platform=x64 "/p:RhinoHostMajor=$RhinoHostMajor"
exit $LASTEXITCODE
