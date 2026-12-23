# a skirt on a floor, a bench, at a wall: sh tests/ground.sh [mono] <scene> [option ...] [-- <scene> ...]  (options: tests/GroundHarness.cs), five at the same time.
# OUT: folder for the results, KEEP=1: only run what was built before
O="${OUT:-$TEMP/skirt-ground}"; mkdir -p "$O"
{ echo "using System; namespace StudioSoftBody {"; sed -n '/^    internal sealed class C2FastColliders/,/^    }/p' src/C2FastSoftSolver.cs; echo "}"; } > tests/SkirtColliders.cs
W=$(cygpath -w "$O"); S="tests\\GroundHarness.cs src\\C2SkirtCloth.cs src\\C2SkirtLayers.cs src\\C2SkirtRide.cs src\\C2SkirtTouch.cs src\\C2SkirtGround.cs tests\\SkirtColliders.cs src\\C2FastSdf.cs src\\C2HostParallel.cs src\\C2WorkerPool.cs"
. ./tests/game.sh; X=net; [ "$1" = mono ] && { X=mono; shift; }
if [ -z "$KEEP" ]; then
 if [ $X = mono ]; then $C -nologo -optimize -define:TESTVER -nostdlib -noconfig "/r:$M\\mscorlib.dll" "/r:$M\\System.dll" "/r:$M\\System.Core.dll" "/out:$W\\Ground_mono.exe" $S || exit 1
 else $C -nologo -optimize -define:TESTVER "/out:$W\\Ground_net.exe" $S || exit 1; fi; fi
run() { if [ $X = mono ]; then ./tests/mono/MonoHost.exe "$D" "$W\\Ground_mono.exe" "$@"; else "$O/Ground_net.exe" "$@"; fi; }
a=""; i=0; for x in "$@" --; do if [ "$x" = -- ]; then i=$((i+1)); (echo "[$a ]"; run $a 2>&1) > "$O/$i.txt" & a=""; [ $((i%5)) = 0 ] && wait; else a="$a $x"; fi; done; wait; for k in $(seq 1 $i); do cat "$O/$k.txt"; done
