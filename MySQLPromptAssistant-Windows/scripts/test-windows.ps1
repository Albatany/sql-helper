# Builds everything and runs every test. Tests that need MySQL start a private server; without MySQL they are skipped.
. "$PSScriptRoot\env.ps1"
Push-Location $project # dotnet looks for global.json here
try {
    Invoke-Checked { dotnet build -c Release }
    Invoke-Checked { dotnet test -c Release --no-build }
}
finally { Pop-Location }
