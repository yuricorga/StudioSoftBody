# the cloth wall on skin and cloth copied from Studio, in the game's Mono: sh tests/wall.sh
. ./tests/game.sh
W="${WALL:-src\\C2ClothWall.cs}"
$C -nologo -optimize -unsafe -define:TESTVER -nostdlib -noconfig "/r:$M\\mscorlib.dll" "/r:$M\\System.dll" "/r:$M\\System.Core.dll" "/r:$M\\UnityEngine.dll" /r:assets\\Mono.Simd.dll /out:tests\\mono\\Wall.exe tests\\WallHarness.cs "$W" src\\C2ClothWallLanes.cs src\\C2HostParallel.cs src\\C2WorkerPool.cs 2>&1 | grep error | head -20
cp assets/Mono.Simd.dll tests/mono/; ./tests/mono/MonoHost.exe "$D" tests\\mono\\Wall.exe ..\\softbody-video\\wall; rm -f tests/mono/Wall.exe
