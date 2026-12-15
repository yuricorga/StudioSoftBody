# dents of the captured hands held at several depths: sh tests/dent.sh ["0 0" "4 1" ...]  (skin detail, detailed fingers)
export MSYS_NO_PATHCONV=1; C=/c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe
D='Z:\torrent\[ScrewThisNoise] Koikatsu BetterRepack RX22\CharaStudio_Data'; M="$D\\Managed"; S=""
for f in C2FastSoftBackend C2PaintMap C2DentSpread C2FastSoftSolver C2RibCage C2FastSdf C2FingerSkin C2PreparedNativeBank C2VolumeFit C2WorkerPool C2SkinSmooth C2SkinEdge C2NippleShape C2BreastSubdivision C2RefinedRenderLayout C2RefinementValidation C2DeformationBackend C2NativeRuntime C2MaterialProfile C2AllocProfile C2BodyRemap SBSettings SBBuild; do S="$S src\\$f.cs"; done
# of the snapshot only its data: the exporter needs the game
{ sed "/internal sealed class C2NativeCollisionSnapshotExporter/,\$d" src/C2NativeCollisionSnapshot.cs; echo "}"; } > tests/mono/Snapshot.cs
$C -nologo -optimize -platform:x64 /out:tests\\mono\\MonoHost.exe tests\\mono\\MonoHost.cs
$C -nologo -optimize -nostdlib -noconfig "/r:$M\\mscorlib.dll" "/r:$M\\System.dll" "/r:$M\\System.Core.dll" "/r:$M\\UnityEngine.dll" "/r:$M\\Assembly-CSharp.dll" "/r:$M\\Assembly-CSharp-firstpass.dll" \
 /res:assets\\isotropic10-native-bank.bin,StudioSoftBody.isotropic10-native-bank.bin /res:assets\\small-breast-volume.bin,StudioSoftBody.small-breast-volume.bin /res:assets\\default.materials.json,StudioSoftBody.default.materials.json /res:src\\breast-source-reference.txt,StudioSoftBody.breast-source-reference.txt \
 /out:tests\\mono\\Dent.exe tests\\DentHarness.cs tests\\mono\\Snapshot.cs $S 2>&1 | grep -E "error" | sort -u | head -30
[ $# = 0 ] && set -- "0 0" "0 1" "4 0" "4 1"
for x in "$@"; do ./tests/mono/MonoHost.exe "$D" tests\\mono\\Dent.exe ..\\softbody-video\\hand $x; done
rm -f tests/mono/Snapshot.cs; [ -z "$KEEP" ] && rm -f tests/mono/Dent.exe
