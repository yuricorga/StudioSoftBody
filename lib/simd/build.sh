# builds assets/Mono.Simd.dll (from StudioSoftBody): sh lib/simd/build.sh
. ./tests/game.sh
$C -nologo -optimize -nostdlib -noconfig -t:library "/r:$M\\mscorlib.dll" "/r:$M\\System.Core.dll" /out:assets\\Mono.Simd.dll lib\\simd\\Simd.cs
