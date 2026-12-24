# Dot-sourced by the other scripts, for Windows PowerShell 5.1 and PowerShell 7.
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = $env:DOTNET_NOLOGO = '1' # in this PowerShell window only

if (-not (Get-Command dotnet -ErrorAction Ignore)) {
    throw 'The .NET 10 SDK is missing. See docs\INSTALL_WINDOWS.md, section "Build from source".'
}

# PowerShell itself goes on after a program that failed.
function Invoke-Checked([scriptblock]$command) {
    & $command
    if ($LASTEXITCODE -ne 0) { throw "Exit code ${LASTEXITCODE} from:$command" }
}
