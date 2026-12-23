# the skirt as cloth over a copied dance: sh tests/skirt.sh [mono] [setting=value ...]  (out: ../softbody-video/skirt3/out.f32)
{ echo "using System; namespace StudioSoftBody {"; sed -n '/^    internal sealed class C2FastColliders/,/^    }/p' src/C2FastSoftSolver.cs; echo "}"; } > tests/SkirtColliders.cs # the solver's shapes alone
. ./tests/game.sh; P='..\softbody-video\skirt3\pack.bin'; O='..\softbody-video\skirt3\out.f32'
S="tests\\SkirtHarness.cs src\\C2SkirtCloth.cs src\\C2SkirtRide.cs src\\C2SkirtLayers.cs src\\C2SkirtTouch.cs src\\C2SkirtGround.cs tests\\SkirtColliders.cs src\\C2FastSdf.cs src\\C2HostParallel.cs src\\C2WorkerPool.cs"
if [ "$1" = mono ]; then shift; $C -nologo -optimize -unsafe -define:TESTVER /r:assets\\Mono.Simd.dll -nostdlib -noconfig "/r:$M\\mscorlib.dll" "/r:$M\\System.dll" "/r:$M\\System.Core.dll" /out:tests\\mono\\Skirt.exe $S && ./tests/mono/MonoHost.exe "$D" tests\\mono\\Skirt.exe "$P" "$@"; rm -f tests/mono/Skirt.exe
else $C -nologo -optimize -define:TESTVER /out:tests\\Skirt.exe $S && ./tests/Skirt.exe "$P" "$O" "$@"; rm -f tests/Skirt.exe; fi
