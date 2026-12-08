param([xml]$Options, [switch]$All)

$ErrorActionPreference = 'Stop'
if ($null -eq $Options) {
    [xml]$Options = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Build.Options.props') -Raw
}
$variants = @(
    @{ Option = 'BuildRhino8Net10'; Host = 8; Runtime = 'net10.0-windows' },
    @{ Option = 'BuildRhino8Net7'; Host = 8; Runtime = 'net7.0-windows' },
    @{ Option = 'BuildRhino9Net10'; Host = 9; Runtime = 'net10.0-windows' }
)
$enabled = @(
    foreach ($variant in $variants) {
        $values = @($options.SelectNodes("/Project/PropertyGroup/$($variant.Option)"))
        $active = $false
        if ($values.Count -ne 1 -or -not [bool]::TryParse($values[0].InnerText.Trim(), [ref]$active)) {
            throw "Set $($variant.Option) to true or false exactly once in Build.Options.props."
        }
        if ($active -or $All) { [pscustomobject]$variant }
    }
)
if ($enabled.Count -eq 0) { throw 'Enable at least one build target in Build.Options.props.' }
$enabled
