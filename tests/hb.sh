C=/c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe; export MSYS_NO_PATHCONV=1
$C -nologo -optimize /out:tests\\HandReplayHarness.exe tests\\HandReplayHarness.cs src\\C2FingerSkin.cs src\\C2WorkerPool.cs src\\C2FastSdf.cs src\\C2SkinSmooth.cs 2>&1 | grep -E "error|warn"
$C -nologo -optimize /out:tests\\FingerSkinHarness.exe tests\\FingerSkinHarness.cs src\\C2FingerSkin.cs src\\C2WorkerPool.cs src\\C2FastSdf.cs 2>&1 | grep -E "error|warn"
/c/Windows/Microsoft.NET/Framework64/v4.0.30319/MSBuild.exe StudioSoftBody.csproj /t:Rebuild /p:Configuration=Release "/p:GameRoot=Z:\torrent\[ScrewThisNoise] Koikatsu BetterRepack RX22" /v:m 2>&1 | grep -E "error|warn|->"
