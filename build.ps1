# Builds build\KoikatsuStudioSoftBody.dll against your own Koikatsu install.
#   .\build.ps1 -GameRoot "C:\Games\Koikatsu"
# The game, BepInEx and KKAPI assemblies are referenced from the game folder; none are
# stored in this repository. Uses the C# compiler that ships with .NET Framework 4.
param([string]$GameRoot = $env:KK_GAME_ROOT)
$ErrorActionPreference = 'Stop'
if (!$GameRoot) { throw 'Pass -GameRoot "<Koikatsu folder>" or set KK_GAME_ROOT.' }
$managed = Join-Path $GameRoot 'CharaStudio_Data\Managed'
$refs = @('mscorlib.dll','System.dll','System.Core.dll','UnityEngine.dll','UnityEngine.UI.dll','Assembly-CSharp.dll','Assembly-CSharp-firstpass.dll') | ForEach-Object { Join-Path $managed $_ }
$refs += @((Join-Path $GameRoot 'BepInEx\core\BepInEx.dll'), (Join-Path $GameRoot 'BepInEx\core\0Harmony.dll'), (Join-Path $GameRoot 'BepInEx\plugins\KKAPI.dll'))
$csc = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $csc)) { throw "C# compiler not found: $csc" }
$src = Join-Path $PSScriptRoot 'src'
$out = Join-Path $PSScriptRoot 'build\KoikatsuStudioSoftBody.dll'
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $out))
$cscArgs = @('/nologo','/noconfig','/target:library','/nostdlib','/langversion:5','/optimize+','/warn:4','/nowarn:675',('/out:' + $out))
foreach ($r in $refs) { if (!(Test-Path -LiteralPath $r)) { throw "Missing reference $r" }; $cscArgs += '/reference:' + $r }
$cscArgs += @(Get-ChildItem -LiteralPath $src -Filter '*.cs' -File | ForEach-Object { $_.FullName })
$cscArgs += '/resource:' + (Join-Path $src 'breast-source-reference.txt') + ',StudioSoftBody.breast-source-reference.txt'
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
Get-Item -LiteralPath $out | Select-Object FullName, Length, @{n='SHA256';e={(Get-FileHash -LiteralPath $_.FullName).Hash}}
