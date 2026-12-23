# the clothes' loops in the game's Mono, plain numbers against Unity's vectors: sh tests/cloth.sh
. ./tests/game.sh
$C -nologo -optimize -unsafe -define:TESTVER -nostdlib -noconfig "/r:$M\\mscorlib.dll" "/r:$M\\System.dll" "/r:$M\\System.Core.dll" "/r:$M\\UnityEngine.dll" /r:assets\\Mono.Simd.dll /out:tests\\mono\\Cloth.exe tests\\ClothHarness.cs src\\C2ClothMath.cs src\\C2ClothLanes.cs src\\C2HostParallel.cs src\\C2WorkerPool.cs 2>&1 | grep error | head -20
cp assets/Mono.Simd.dll tests/mono/; ./tests/mono/MonoHost.exe "$D" tests\\mono\\Cloth.exe; rm -f tests/mono/Cloth.exe
