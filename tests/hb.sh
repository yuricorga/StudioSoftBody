. ./tests/game.sh
$C -nologo -optimize -define:TESTVER /out:tests\\HandReplayHarness.exe tests\\HandReplayHarness.cs src\\C2FingerSkin.cs src\\C2WorkerPool.cs src\\C2FastSdf.cs src\\C2SkinSmooth.cs src\\C2SkinLanes.cs 2>&1 | grep -E "error|warn"
$C -nologo -optimize -define:TESTVER /out:tests\\FingerSkinHarness.exe tests\\FingerSkinHarness.cs src\\C2FingerSkin.cs src\\C2WorkerPool.cs src\\C2FastSdf.cs 2>&1 | grep -E "error|warn"
/c/Windows/Microsoft.NET/Framework64/v4.0.30319/MSBuild.exe StudioSoftBody.csproj /t:Rebuild /p:Configuration=Release "/p:GameRoot=$KK_GAME_ROOT" /v:m 2>&1 | grep -E "error|warn|->"
