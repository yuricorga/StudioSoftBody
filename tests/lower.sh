# the butt and upper thighs beside the breasts, in the game's Mono: sh tests/lower.sh [0 4 ...]  (breast skin parts); SET="VolumeStiffness=2;..." tries other settings (C2LowerBody)
. ./tests/game.sh
S=""
for f in C2HostParallel C2ClothWall C2FastSoftBackend C2ColliderBuilder C2LowerVolume C2LowerBody C2LowerJiggle C2LowerWaves C2Nearness C2PaintMap C2DentSpread C2FastSoftSolver C2Vectors C2SoftLanes C2SoftHalves C2RibCage C2FastSdf C2FingerSkin C2PreparedNativeBank C2VolumeFit C2WorkerPool C2SkinSmooth C2SkinNormals C2SkinLanes C2SkinEdge C2NippleShape C2BreastSubdivision C2RefinedRenderLayout C2RefinementValidation C2DeformationBackend C2DeformationOverlay C2NativeRuntime C2MaterialProfile C2BodyRemap SBSettings SBBuild; do S="$S src\\$f.cs"; done
# of the snapshot only its data: the exporter needs the game
{ sed "/internal sealed class C2NativeCollisionSnapshotExporter/,\$d" src/C2NativeCollisionSnapshot.cs; echo "}"; } > tests/mono/Snapshot_$$.cs
$C -nologo -optimize -unsafe -define:TESTVER /r:assets\\Mono.Simd.dll -nostdlib -noconfig "/r:$M\\mscorlib.dll" "/r:$M\\System.dll" "/r:$M\\System.Core.dll" "/r:$M\\UnityEngine.dll" "/r:$M\\Assembly-CSharp.dll" "/r:$M\\Assembly-CSharp-firstpass.dll" \
 /res:assets\\isotropic10-native-bank.bin,StudioSoftBody.isotropic10-native-bank.bin /res:assets\\lower-body-volume.bin,StudioSoftBody.lower-body-volume.bin /res:assets\\small-breast-volume.bin,StudioSoftBody.small-breast-volume.bin /res:assets\\Mono.Simd.dll,StudioSoftBody.Mono.Simd.dll /res:assets\\default.materials.json,StudioSoftBody.default.materials.json /res:src\\breast-source-reference.txt,StudioSoftBody.breast-source-reference.txt \
 /out:tests\\mono\\Lower.exe tests\\LowerHarness.cs tests\\mono\\Snapshot_$$.cs $S 2>&1 | grep -E "error" | sort -u | head -30
[ $# = 0 ] && set -- 0
[ -n "$BUILD" ] || for x in "$@"; do ./tests/mono/MonoHost.exe "$D" tests\\mono\\Lower.exe ..\\softbody-video\\butt\\plugin $x; done
[ -n "$KEEP" ] || rm -f tests/mono/Snapshot_$$.cs tests/mono/Lower.exe
