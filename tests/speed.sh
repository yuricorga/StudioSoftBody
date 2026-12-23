# builds SpeedHarness and runs it in the game's Mono: sh tests/speed.sh [.net]
. ./tests/game.sh
S="tests\\SpeedHarness.cs tests\\HarnessStubs.cs src\\C2FastSoftSolver.cs src\\C2Vectors.cs src\\C2SoftLanes.cs src\\C2NativeRuntime.cs src\\C2SoftHalves.cs src\\C2RibCage.cs src\\C2FastSdf.cs src\\C2FingerSkin.cs src\\C2PreparedNativeBank.cs src\\C2VolumeFit.cs src\\C2WorkerPool.cs src\\C2SkinSmooth.cs src\\C2SkinLanes.cs src\\C2SkinNormals.cs"
$C -nologo -optimize -unsafe -define:TESTVER /r:assets\\Mono.Simd.dll -nostdlib -noconfig "/r:$M\\mscorlib.dll" "/r:$M\\System.dll" "/r:$M\\System.Core.dll" /out:tests\\mono\\Speed.exe $S 2>&1 | grep -E "error" 
for x in 0 1; do ./tests/mono/MonoHost.exe "$D" tests\\mono\\Speed.exe assets\\isotropic10-native-bank.bin ..\\softbody-video\\hand $x; done
