# read by the other scripts: the compiler, the game's folder and its own Mono.
# Set KK_GAME_ROOT to the folder with CharaStudio.exe (Windows path), or put that line in tests/local.sh, which git ignores.
[ -n "$KK_GAME_ROOT" ] || { [ -f tests/local.sh ] && . ./tests/local.sh; }
[ -n "$KK_GAME_ROOT" ] || { echo "Set KK_GAME_ROOT to the game's folder."; exit 1; }
export MSYS_NO_PATHCONV=1; C=/c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe; D="$KK_GAME_ROOT\\CharaStudio_Data"; M="$D\\Managed"
[ tests/mono/MonoHost.exe -nt tests/mono/MonoHost.cs ] || $C -nologo -optimize -platform:x64 /out:tests\\mono\\MonoHost.exe tests\\mono\\MonoHost.cs
