# several settings at once: sh tests/skirt_try.sh "Gap=.003" "Gap=.004 Bend=.4" ...
{ echo "using System; namespace StudioSoftBody {"; sed -n '/^    internal sealed class C2FastColliders/,/^    }/p' src/C2FastSoftSolver.cs; echo "}"; } > tests/SkirtColliders.cs # the solver's shapes alone
export MSYS_NO_PATHCONV=1; C=/c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe; $C -nologo -optimize -define:TESTVER /out:tests\\SkirtTry.exe tests\\SkirtHarness.cs src\\C2SkirtCloth.cs src\\C2SkirtRide.cs src\\C2SkirtLayers.cs src\\C2SkirtTouch.cs src\\C2SkirtGround.cs tests\\SkirtColliders.cs src\\C2FastSdf.cs src\\C2HostParallel.cs src\\C2WorkerPool.cs || exit 1
i=0; for x in "$@"; do i=$((i+1)); (./tests/SkirtTry.exe "${PACK:-..\\softbody-video\\skirt3\\pack.bin}" $x > tests/try_$i.txt 2>&1) & [ $((i%5)) = 0 ] && wait; done; wait
i=0; for x in "$@"; do i=$((i+1)); echo "[$x]"; tail -2 tests/try_$i.txt; rm -f tests/try_$i.txt; done; rm -f tests/SkirtTry.exe
