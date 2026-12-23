# sh tests/finger.sh [env...]: the finger press harness (fingers as meshes: SDF=1) on the BP innie body
C=/c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe; export MSYS_NO_PATHCONV=1
$C -nologo -optimize -define:TESTVER '-out:tests\mono\F.exe' 'tests\FingerHarness.cs' 'src\C2FastSoftSolver.cs' 'src\C2Vectors.cs' 'tests\PluginStub.cs' 'src\C2SoftLanes.cs' 'src\C2SkinLanes.cs' 'src\C2SkinNormals.cs' '-r:assets\Mono.Simd.dll' -unsafe 'src\C2SoftHalves.cs' 'src\C2RibCage.cs' 'src\C2FastSdf.cs' 'src\C2PreparedNativeBank.cs' 'src\C2VolumeFit.cs' 'src\C2WorkerPool.cs' 'tests\HarnessStubs.cs' 2>&1 | grep "error" && exit 1
./tests/mono/F.exe assets/isotropic10-native-bank.bin ../softbody-video/bodies/bp.sac_innie_nt.mesh
