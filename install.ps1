# Copies the built plugin and its data into a Koikatsu install (CharaStudio must be closed).
#   .\install.ps1 -GameRoot "C:\Games\Koikatsu"            install / update
#   .\install.ps1 -GameRoot "C:\Games\Koikatsu" -Rollback  restore the previous DLL
# The tested settings and skin tuning are only copied when the game has none yet, so
# your own changes are kept on updates.
param([string]$GameRoot = $env:KK_GAME_ROOT, [switch]$Rollback)
$ErrorActionPreference = 'Stop'
if (!$GameRoot) { throw 'Pass -GameRoot "<Koikatsu folder>" or set KK_GAME_ROOT.' }
if (@(Get-Process -Name CharaStudio -ErrorAction SilentlyContinue).Count) { throw 'Close CharaStudio first.' }
$bep = Join-Path $GameRoot 'BepInEx'
if (!(Test-Path -LiteralPath $bep)) { throw "No BepInEx folder in $GameRoot" }
$plugin = Join-Path $bep 'plugins\StudioSoftBody'
$dll = Join-Path $plugin 'KoikatsuStudioSoftBody.dll'
$backups = Join-Path $bep 'StudioSoftBody-backups'
if ($Rollback) {
    $last = Get-ChildItem -LiteralPath $backups -Directory -ErrorAction SilentlyContinue | Sort-Object Name | Select-Object -Last 1
    if (!$last) { throw 'No backup found.' }
    Copy-Item -LiteralPath (Join-Path $last.FullName 'KoikatsuStudioSoftBody.dll') -Destination $dll -Force
    "Restored $($last.FullName)"; return
}
$built = Join-Path $PSScriptRoot 'build\KoikatsuStudioSoftBody.dll'
if (!(Test-Path -LiteralPath $built)) { throw 'Run build.ps1 first.' }
$assets = Join-Path $PSScriptRoot 'assets'
New-Item -ItemType Directory -Force -Path (Join-Path $plugin 'native-soft\0.2.12'), (Join-Path $bep 'StudioSoftBody-data\skin-authoring'), (Join-Path $bep 'config') | Out-Null
if (Test-Path -LiteralPath $dll) {
    $backup = Join-Path $backups ('update-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    New-Item -ItemType Directory -Force -Path $backup | Out-Null
    Copy-Item -LiteralPath $dll -Destination $backup
}
Copy-Item -LiteralPath $built -Destination $dll -Force
Copy-Item -LiteralPath (Join-Path $assets 'isotropic10-native-bank.bin') -Destination (Join-Path $plugin 'native-soft\0.2.12\isotropic10-native-bank.bin') -Force
$keep = @(
    @{ from = 'active.materials.json'; to = Join-Path $bep 'StudioSoftBody-data\skin-authoring\active.materials.json' },
    @{ from = 'org.codex.koikatsu.studiosoftbody.cfg'; to = Join-Path $bep 'config\org.codex.koikatsu.studiosoftbody.cfg' })
foreach ($k in $keep) { if (!(Test-Path -LiteralPath $k.to)) { Copy-Item -LiteralPath (Join-Path $assets $k.from) -Destination $k.to } }
if ((Get-FileHash -LiteralPath $built).Hash -ne (Get-FileHash -LiteralPath $dll).Hash) { throw 'Installed DLL hash mismatch.' }
"Installed $dll"
