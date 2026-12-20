# Sourced by the other scripts: goes to the project root and finds the .NET SDK.
cd "$(dirname "${BASH_SOURCE[0]}")/.."

if [[ -z "${DOTNET_ROOT:-}" ]]; then
  if command -v dotnet >/dev/null; then
    DOTNET_ROOT="$(dirname "$(readlink -f "$(command -v dotnet)")")"
  else
    DOTNET_ROOT="$HOME/.dotnet"
  fi
fi
export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

fail() { echo "error: $*" >&2; exit 1; }

[[ "$(uname -s)-$(uname -m)" == Linux-x86_64 ]] || fail "only Linux x64 is supported, this is $(uname -s) $(uname -m)"
for tool in dotnet make cc; do
  command -v "$tool" >/dev/null || fail "'$tool' is missing. See docs/INSTALL_LINUX.md, section 'Build from source'."
done
dotnet --version >/dev/null 2>&1 || fail ".NET 10 SDK is required (see global.json). Found: $(dotnet --list-sdks 2>/dev/null | tr '\n' ' ')"
