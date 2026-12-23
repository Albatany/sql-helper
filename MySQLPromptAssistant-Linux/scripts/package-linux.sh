#!/usr/bin/env bash
# Builds both release archives in artifacts/ and checks their contents. Nothing is uploaded.
set -euo pipefail
source "$(dirname "$0")/env.sh"
for tool in zip unzip sha256sum; do
  command -v "$tool" >/dev/null || fail "'$tool' is missing. Install it with: sudo apt install zip unzip coreutils"
done

./scripts/build-linux.sh

root="$PWD"
source_zip="$root/artifacts/MySQLPromptAssistant-Linux-Debian-source.zip"
portable_zip="$root/artifacts/MySQLPromptAssistant-Linux-Debian-portable.zip"
staging="$(mktemp -d "$root/artifacts/staging.XXXXXX")"
trap 'rm -r "${staging:?}"' EXIT

# Source: an explicit list, so a stray file in the project folder can never be included.
source_dir="$staging/MySQLPromptAssistant-Linux"
mkdir "$source_dir"
cp -r src native tests fixtures scripts docs README.md THIRD-PARTY-NOTICES.txt \
  MySQLPromptAssistant.sln Directory.Build.props global.json .gitignore "$source_dir"
find "$source_dir" -type d \( -name bin -o -name obj -o -name TestResults \) -prune -exec rm -r {} +

# Portable: what runs, plus what must accompany it.
portable_dir="$staging/mysql-prompt-assistant"
mkdir "$portable_dir"
cp artifacts/publish/mysql-assistant artifacts/publish/mysql-pty-host THIRD-PARTY-NOTICES.txt "$portable_dir"
cp docs/PORTABLE_README.md "$portable_dir/README.md"
cp docs/USER_GUIDE.md "$portable_dir"
cp "$DOTNET_ROOT/ThirdPartyNotices.txt" "$portable_dir/DOTNET-THIRD-PARTY-NOTICES.txt"

license=LICENSE
if [[ -e ../.git ]]; then license=../LICENSE; fi # in the repository it stands one folder up

for dir in "$source_dir" "$portable_dir"; do
  if [[ -f $license ]]; then cp "$license" "$dir"; fi
  (cd "$dir" && find . -type f ! -name SHA256SUMS.txt -printf '%P\0' | sort -z | xargs -0 sha256sum > "$staging/sums" && mv "$staging/sums" SHA256SUMS.txt)
done

rm -f "$source_zip" "$portable_zip"
(cd "$staging" && zip -qrX "$source_zip" MySQLPromptAssistant-Linux && zip -qrX "$portable_zip" mysql-prompt-assistant)

# Check the finished archives rather than the folders they came from.
for zip in "$source_zip" "$portable_zip"; do
  unzip -tq "$zip"
  if unzip -Z1 "$zip" | grep -E '(^|/)(bin|obj|\.git|\.vs|\.idea|TestResults)/|\.(log|pdb|cnf)$|config\.json$'; then
    fail "unwanted files in $zip"
  fi
  name="$(basename "$zip" .zip)"
  mkdir "$staging/$name"
  unzip -q "$zip" -d "$staging/$name"
  (cd "$staging/$name"/* && sha256sum --quiet -c SHA256SUMS.txt)
done
"$staging"/MySQLPromptAssistant-Linux-Debian-portable/mysql-prompt-assistant/mysql-assistant --version >/dev/null

(cd artifacts && sha256sum ./*.zip | sed 's|\./||' | tee SHA256SUMS.txt)
stat -c '%s bytes  %n' "$source_zip" "$portable_zip"
