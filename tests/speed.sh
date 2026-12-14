# builds SpeedHarness and runs it in the game's Mono: sh tests/speed.sh [.net]
export MSYS_NO_PATHCONV=1; C=/c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe
D='Z:\torrent\[ScrewThisNoise] Koikatsu BetterRepack RX22\CharaStudio_Data'; M="$D\\Managed"
S="tests\\SpeedHarness.cs tests\\HarnessStubs.cs src\\C2FastSoftSolver.cs src\\C2RibCage.cs src\\C2FastSdf.cs src\\C2FingerSkin.cs src\\C2PreparedNativeBank.cs src\\C2VolumeFit.cs src\\C2WorkerPool.cs src\\C2SkinSmooth.cs"
$C -nologo -optimize -platform:x64 /out:tests\\mono\\MonoHost.exe tests\\mono\\MonoHost.cs
$C -nologo -optimize -nostdlib -noconfig "/r:$M\\mscorlib.dll" "/r:$M\\System.dll" "/r:$M\\System.Core.dll" /out:tests\\mono\\Speed.exe $S 2>&1 | grep -E "error" 
for x in 0 1; do ./tests/mono/MonoHost.exe "$D" tests\\mono\\Speed.exe assets\\isotropic10-native-bank.bin ..\\softbody-video\\hand $x; done
