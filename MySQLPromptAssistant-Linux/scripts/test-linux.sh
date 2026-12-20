#!/usr/bin/env bash
# Restores, builds and runs every test. Tests that need MySQL start a private server; without MySQL they are skipped.
set -euo pipefail
source "$(dirname "$0")/env.sh"

dotnet restore
dotnet build -c Release --no-restore
dotnet test -c Release --no-build
