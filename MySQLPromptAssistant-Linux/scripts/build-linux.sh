#!/usr/bin/env bash
# Publishes the self-contained application and the native PTY helper to artifacts/publish.
set -euo pipefail
source "$(dirname "$0")/env.sh"

dotnet publish src/MySQLPromptAssistant.Cli -c Release -r linux-x64 --self-contained -o artifacts/publish \
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none

for file in mysql-assistant mysql-pty-host; do
  [[ -x "artifacts/publish/$file" ]] || fail "artifacts/publish/$file was not produced"
done
artifacts/publish/mysql-assistant --version
