#!/bin/sh
# Jet Moto 2 Recompiled - regenerate the C# from the disc, then build.
#   sh rebuild.sh          recompile + build
#   sh rebuild.sh --maps   also redo the function maps first (after a RecompOne update)
set -e
cd "$(dirname "$0")"
CUE="disc/Jet Moto 2 - Championship Edition (USA).cue"

# a dotnet on the PATH, or the SDK the launcher unpacked into dotnet-sdk/
if command -v dotnet >/dev/null 2>&1; then
    DOTNET=dotnet
elif [ -x dotnet-sdk/dotnet ]; then
    DOTNET=./dotnet-sdk/dotnet
    export DOTNET_ROOT="$PWD/dotnet-sdk"
elif [ -x dotnet-sdk/dotnet.exe ]; then
    DOTNET=./dotnet-sdk/dotnet.exe
    export DOTNET_ROOT="$PWD/dotnet-sdk"
else
    echo "no .NET 10 SDK found: install one (https://dotnet.microsoft.com/download/dotnet/10.0)"
    echo "or run the game launcher once, which unpacks one into dotnet-sdk/"
    exit 1
fi

# the recompiler builds an apphost: recompone.exe on Windows, recompone elsewhere
RECOMP=RecompOne/RecompOne.Recompiler/bin/Release/net10.0/recompone.exe
[ -f "$RECOMP" ] || RECOMP=RecompOne/RecompOne.Recompiler/bin/Release/net10.0/recompone

# stock macOS and minimal Linux images have python3 only
PY=$(command -v python3 || command -v python) || { echo "python3 not found"; exit 1; }

"$DOTNET" build RecompOne/RecompOne.Recompiler -c Release -v q --nologo | grep -E " error " || true
if [ "$1" = "--maps" ] || [ ! -f config/funcmaps/main.json ]; then
    "$DOTNET" run --project tools/FuncMapGen -c Release -- "$CUE" config \
        RecompOne/RecompOne.Recompiler/AutoConfigure/signatures/psyq.json | grep "^\[funcmap\]"
    "$PY" -I tools/fix_funcmaps.py "$CUE" config
fi
"$PY" -I tools/merge_config.py config
"$RECOMP" config/JetMoto2.json > recompile.log 2>&1 || { tail -20 recompile.log; exit 1; }
grep -E "WARNING|applied" recompile.log || true
"$PY" -I tools/apply_fixups.py .
"$DOTNET" build JetMoto2Recomp.csproj -c Release -o build --nologo 2>&1 | grep -E " error |Build succeeded"
