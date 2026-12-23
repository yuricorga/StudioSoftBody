# the skin between the clothes' points, on skin and clothes copied from Studio, in the game's Mono: sh tests/cover.sh [motion times]
. ./tests/game.sh
$C -nologo -optimize -define:TESTVER -nostdlib -noconfig "/r:$M\\mscorlib.dll" "/r:$M\\System.dll" "/r:$M\\System.Core.dll" "/r:$M\\UnityEngine.dll" /out:tests\\mono\\Cover.exe tests\\CoverHarness.cs src\\C2ClothCover.cs src\\C2ClothMath.cs src\\C2ClothWall.cs src\\C2HostParallel.cs src\\C2WorkerPool.cs 2>&1 | grep error | head -20
./tests/mono/MonoHost.exe "$D" tests\\mono\\Cover.exe "..\\softbody-video\\${DATA:-knee2}" ${1:-1}; rm -f tests/mono/Cover.exe
