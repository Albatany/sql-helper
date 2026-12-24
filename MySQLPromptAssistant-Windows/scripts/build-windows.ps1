# Publishes the self-contained program to artifacts\publish.
. "$PSScriptRoot\env.ps1"
Push-Location $project
try {
    Invoke-Checked { dotnet publish src/MySQLPromptAssistant.WindowsCli -c Release -r win-x64 --self-contained -o artifacts/publish '-p:PublishSingleFile=true' '-p:DebugType=none' }
    Invoke-Checked { artifacts\publish\MySQLPromptAssistant.exe --version }
}
finally { Pop-Location }
