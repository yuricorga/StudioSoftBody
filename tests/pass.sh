# clothes following with vector instructions against the plain loops, in the game's Mono: [DATA=knee2] sh tests/pass.sh [motion times] [frames]
. ./tests/game.sh
$C -nologo -optimize -unsafe -define:TESTVER -nostdlib -noconfig "/r:$M\\mscorlib.dll" "/r:$M\\System.dll" "/r:$M\\System.Core.dll" "/r:$M\\UnityEngine.dll" /r:assets\\Mono.Simd.dll /out:tests\\mono\\Pass.exe tests\\PassHarness.cs src\\C2ClothPass.cs src\\C2ClothShade.cs src\\C2ClothCover.cs src\\C2ClothMath.cs src\\C2ClothWall.cs src\\C2HostParallel.cs src\\C2WorkerPool.cs 2>&1 | grep error | head -20
cp assets/Mono.Simd.dll tests/mono/; ./tests/mono/MonoHost.exe "$D" tests\\mono\\Pass.exe "..\\softbody-video\\${DATA:-knee2}" ${1:-1} ${2:-99}; rm -f tests/mono/Pass.exe
