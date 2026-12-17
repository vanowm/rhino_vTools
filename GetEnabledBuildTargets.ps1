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

[pscustomobject]@{ Host = 8; Runtime = 'net10.0-windows' }
if ($ForPublish) {
    [pscustomobject]@{ Host = 8; Runtime = 'net7.0-windows' }
    if (Read-BuildSwitch 'PublishRhino9Net10') {
        [pscustomobject]@{ Host = 9; Runtime = 'net10.0-windows' }
    }
}
