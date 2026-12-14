export MSYS_NO_PATHCONV=1
/c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe -nologo -optimize '-out:tests\HandLiftHarness.exe' 'tests\HandLiftHarness.cs' 'tests\HarnessStubs.cs' 'src\C2FastSoftSolver.cs' 'src\C2RibCage.cs' 'src\C2FastSdf.cs' 'src\C2PreparedNativeBank.cs' 'src\C2VolumeFit.cs' 'src\C2WorkerPool.cs' 2>&1 | grep error
