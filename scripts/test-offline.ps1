<#
.SYNOPSIS
    Runs the deformation core on real pack meshes, outside the game, and renders before/after images.

.DESCRIPTION
    1. tools/export_mesh.py pulls every worn mesh variant of the chosen packs out of the game's
       bundles (read only) into .work/pmsh.
    2. tests/Harness runs the same Core code the plugin runs and checks each result: the harness
       never moves, no triangle turns over, nothing grows outward or goes behind the back panel,
       normals stay unit length. Exit code = failed checks.
    3. tools/render.py draws full / half / empty from the side and from behind into .work/png.

    Needs Python with UnityPy, numpy and Pillow. Run through PowerShell, not Bash.

.EXAMPLE
    scripts\test-offline.ps1 -SPTPath H:\SPT4.1.X
    scripts\test-offline.ps1 -SPTPath H:\SPT4.1.X -Packs pilgrim,mech -NoRender
#>
param(
    [Parameter(Mandatory = $true)][string] $SPTPath,
    [string[]] $Packs = @('pilgrim', 'trizip', 'mech', 'blackjack', '6sh118', 'molle', 'vkbo', 'daypack', 'sso'),
    [switch] $NoRender
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$equipment = Join-Path $SPTPath 'EscapeFromTarkov_Data\StreamingAssets\Windows\assets\content\items\equipment'
$work = Join-Path $root '.work'
$pmsh = Join-Path $work 'pmsh'; $pdef = Join-Path $work 'pdef'; $png = Join-Path $work 'png'
New-Item -ItemType Directory -Force -Path $pmsh, $pdef, $png | Out-Null

foreach ($pack in $Packs) {
    $bundle = Get-ChildItem (Join-Path $equipment "backpack_$pack") -Filter *.bundle | Select-Object -First 1
    if (-not $bundle) { Write-Warning "No bundle for $pack"; continue }
    python -I (Join-Path $root 'tools\export_mesh.py') $bundle.FullName $pmsh
    if ($LASTEXITCODE -ne 0) { throw "Export failed for $pack" }
}

dotnet run --project (Join-Path $root 'tests\Harness\Harness.csproj') -c Release -- $pmsh $pdef
$failed = $LASTEXITCODE

if (-not $NoRender) {
    Get-ChildItem $pmsh -Filter '*Body*lod0.pmsh' | ForEach-Object {
        $def = Join-Path $pdef ($_.BaseName + '.pdef')
        if (Test-Path $def) { python -I (Join-Path $root 'tools\render.py') $_.FullName $def (Join-Path $png ($_.BaseName + '.png')) 0 0.5 1 }
    }
}
exit $failed
