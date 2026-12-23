# sh tests/regress.sh "<sed edits to the solver>" "<harness names>" "<grep>": item harnesses with other solver constants
C=/c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe; export MSYS_NO_PATHCONV=1; cp "$TEMP/sbout/rod.txt" tests/mono/rod.txt
sed "s/float LooseBase = 0f; /float LooseBase = .7f; /; s/float Together = 0f; /float Together = 1f; /; s/float PropGrip = .25f;/float PropGrip = .1f;/;$1" src/C2FastSoftSolver.cs > tests/mono/S_x.cs
for h in $2; do cp "tests/${h:?}.cs" tests/mono/H.cs; $C -nologo -optimize -define:TESTVER '-out:tests\mono\T.exe' 'tests\mono\H.cs' 'tests\mono\S_x.cs' 'src\C2RibCage.cs' 'src\C2FastSdf.cs' 'src\C2PreparedNativeBank.cs' 'src\C2VolumeFit.cs' 'src\C2WorkerPool.cs' 'src\C2SoftHalves.cs' 'tests\HarnessStubs.cs' 2>&1 | grep "error"
./tests/mono/T.exe assets/isotropic10-native-bank.bin ../softbody-video/hand/0.bind.f32 'tests\mono\rod.txt' | grep "$3" | cut -c1-210; done
rm -f tests/mono/S_x.cs tests/mono/H.cs tests/mono/T.exe tests/mono/rod.txt
