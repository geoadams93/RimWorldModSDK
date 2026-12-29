#!/usr/bin/env bash
# Bootstraps RimSdk: builds the rimsdk tool, locates RimWorld and builds the SDK library.
#   ./build.sh [--game "/path/to/RimWorld"] [--test]
set -euo pipefail
cd "$(dirname "$0")"

GAME=""
TEST=0
while [[ $# -gt 0 ]]; do
  case "$1" in
    --game) GAME="$2"; shift 2 ;;
    --test) TEST=1; shift ;;
    -h|--help) sed -n '2,3p' "$0"; exit 0 ;;
    *) echo "unknown option: $1" >&2; exit 2 ;;
  esac
done

command -v dotnet >/dev/null || { echo "The .NET SDK (10 or newer) is required: https://dotnet.microsoft.com/download" >&2; exit 1; }
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

echo "==> Building the rimsdk tool"
dotnet build src/RimSdk.Tool/RimSdk.Tool.csproj -c Release -nologo -v:q

if [[ -n "$GAME" ]]; then
  dotnet artifacts/tool/rimsdk.dll setup --game "$GAME"
elif [[ ! -f RimSdk.user.props ]]; then
  dotnet artifacts/tool/rimsdk.dll setup
fi

echo "==> Building RimSdk (generates the typed vanilla catalog)"
dotnet build src/RimSdk/RimSdk.csproj -nologo -v:q

if [[ $TEST == 1 ]]; then
  echo "==> Running the tests"
  dotnet test tests/RimSdk.Tests -nologo
fi

echo
echo "RimSdk is ready. Create a mod with:  ./rimsdk new MyMod --output ../MyMod"
