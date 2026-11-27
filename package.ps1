# Makes the "unzip into the game folder" release: dist\StudioSoftBody-<version>.zip
#   .\package.ps1            (run build.ps1 first)
$ErrorActionPreference = 'Stop'
$built = Join-Path $PSScriptRoot 'build\KoikatsuStudioSoftBody.dll'
if (!(Test-Path -LiteralPath $built)) { throw 'Run build.ps1 first.' }
$version = [regex]::Match((Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'src\SBPlugin.cs')), 'Version="([^"]+)"').Groups[1].Value
$assets = Join-Path $PSScriptRoot 'assets'
$files = [ordered]@{
    'BepInEx/plugins/StudioSoftBody/KoikatsuStudioSoftBody.dll' = $built
    'BepInEx/plugins/StudioSoftBody/README.md' = (Join-Path $PSScriptRoot 'docs\INSTALL.md')
    'BepInEx/plugins/StudioSoftBody/native-soft/0.2.12/isotropic10-native-bank.bin' = (Join-Path $assets 'isotropic10-native-bank.bin')
    'BepInEx/StudioSoftBody-data/skin-authoring/active.materials.json' = (Join-Path $assets 'active.materials.json')
    'BepInEx/config/org.codex.koikatsu.studiosoftbody.cfg' = (Join-Path $assets 'org.codex.koikatsu.studiosoftbody.cfg')
}
$dist = Join-Path $PSScriptRoot 'dist'
[void][IO.Directory]::CreateDirectory($dist)
$zip = Join-Path $dist "StudioSoftBody-$version.zip"
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$stream = [IO.File]::Open($zip, 'CreateNew')
$archive = New-Object IO.Compression.ZipArchive($stream, 'Create')
try { foreach ($e in $files.GetEnumerator()) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $e.Value, $e.Key, 'Optimal') } }
finally { $archive.Dispose(); $stream.Dispose() }
Get-Item -LiteralPath $zip | Select-Object FullName, Length
