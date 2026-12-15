# drawn skin of an older source tree's backend against this one, on a captured hand: sh tests/compare.sh <older tree>
export MSYS_NO_PATHCONV=1; C=/c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe
M='Z:/torrent/[ScrewThisNoise] Koikatsu BetterRepack RX22/CharaStudio_Data/Managed'
build() { # tree out defines
 S=""; for f in C2FastSoftBackend C2PaintMap C2DentSpread C2FastSoftSolver C2RibCage C2FastSdf C2FingerSkin C2PreparedNativeBank C2VolumeFit C2WorkerPool C2SkinSmooth C2SkinEdge C2NippleShape C2BreastSubdivision C2RefinedRenderLayout C2RefinementValidation C2DeformationBackend C2NativeRuntime C2MaterialProfile C2AllocProfile C2BodyRemap SBSettings SBBuild; do [ -f "$1/src/$f.cs" ] && S="$S $(cygpath -w "$1/src/$f.cs")"; done
 { sed "/internal sealed class C2NativeCollisionSnapshotExporter/,\$d" "$1/src/C2NativeCollisionSnapshot.cs"; echo "}"; } > tests/mono/Snapshot.cs
 $C -nologo -optimize -nostdlib -noconfig $3 "/r:$M/mscorlib.dll" "/r:$M/System.dll" "/r:$M/System.Core.dll" "/r:$M/UnityEngine.dll" "/r:$M/Assembly-CSharp.dll" "/r:$M/Assembly-CSharp-firstpass.dll" /res:assets/isotropic10-native-bank.bin,StudioSoftBody.isotropic10-native-bank.bin /res:assets/small-breast-volume.bin,StudioSoftBody.small-breast-volume.bin /res:assets/default.materials.json,StudioSoftBody.default.materials.json /res:src/breast-source-reference.txt,StudioSoftBody.breast-source-reference.txt "/out:tests/mono/$2" 'tests\CompareHarness.cs' 'tests\mono\Snapshot.cs' $S 2>&1 | grep error | sort -u | head
}
[ -f tests/mono/MonoHost.exe ] || $C -nologo -optimize -platform:x64 '/out:tests\mono\MonoHost.exe' 'tests\mono\MonoHost.cs'
build "$1" CmpOld.exe ""; build . CmpNew.exe "/define:NEW"; rm -f tests/mono/Snapshot.cs
