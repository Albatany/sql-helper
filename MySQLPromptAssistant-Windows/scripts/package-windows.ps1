# Builds both release archives in artifacts\ and checks their contents. Nothing is uploaded.
. "$PSScriptRoot\env.ps1"
& "$PSScriptRoot\build-windows.ps1"
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$repository = Split-Path $project
$artifacts = "$project\artifacts"

# $files: name in the archive -> file. Every archive has one folder, with the checksums of its files.
function New-Archive([string]$zip, [string]$folder, [Collections.IDictionary]$files) {
    Remove-Item $zip -ErrorAction Ignore
    $archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        $sums = foreach ($name in $files.Keys) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $files[$name], "$folder/$name")
            '{0}  {1}' -f (Get-FileHash $files[$name]).Hash.ToLower(), $name
        }
        $writer = New-Object IO.StreamWriter $archive.CreateEntry("$folder/SHA256SUMS.txt").Open()
        $writer.Write(($sums -join "`n") + "`n")
        $writer.Dispose()
    }
    finally { $archive.Dispose() }
}

# Source: an explicit list, so a stray file in the project folder can never be included.
# Both folders, side by side as in the repository, because this version is built on the shared projects of the other one.
$paths = @('LICENSE') + $(
    'src', 'native', 'tests', 'fixtures', 'scripts', 'docs', 'README.md', 'THIRD-PARTY-NOTICES.txt',
    'MySQLPromptAssistant.sln', 'Directory.Build.props', 'global.json', '.gitignore' | ForEach-Object { "MySQLPromptAssistant-Linux\$_" }
    'src', 'tests', 'scripts', 'docs', 'README.md', 'THIRD-PARTY-NOTICES.txt',
    'MySQLPromptAssistant-Windows.sln', 'Directory.Build.props', 'global.json', '.gitignore' | ForEach-Object { "MySQLPromptAssistant-Windows\$_" })
$source = [ordered]@{}
foreach ($path in $paths) {
    foreach ($file in Get-ChildItem "$repository\$path" -Recurse -File -Force) {
        $name = $file.FullName.Substring($repository.Length + 1).Replace('\', '/')
        if ($name -notmatch '/(bin|obj|TestResults)/') { $source[$name] = $file.FullName }
    }
}
$sourceZip = "$artifacts\MySQLPromptAssistant-Windows-source.zip"
New-Archive $sourceZip 'sql-helper' $source

# Portable: what runs, plus what must accompany it.
$portableZip = "$artifacts\MySQLPromptAssistant-Windows-portable.zip"
New-Archive $portableZip 'mysql-prompt-assistant' ([ordered]@{
    'MySQLPromptAssistant.exe' = "$artifacts\publish\MySQLPromptAssistant.exe"
    'README.md' = "$project\docs\PORTABLE_README.md"
    'USER_GUIDE.md' = "$project\docs\USER_GUIDE.md"
    'LICENSE' = "$repository\LICENSE"
    'THIRD-PARTY-NOTICES.txt' = "$project\THIRD-PARTY-NOTICES.txt"
    'DOTNET-THIRD-PARTY-NOTICES.txt' = "$(Split-Path (Get-Command dotnet).Source)\ThirdPartyNotices.txt"
})

# Check the finished archives rather than the files they came from.
$personal = @($env:USERPROFILE, $env:USERPROFILE.Replace('\', '/'))
if (Get-Command git -ErrorAction Ignore) { $personal += git config user.email }
$bytes = [Text.Encoding]::GetEncoding(28591) # one character for every byte
$personal = $personal | Where-Object { $_ } | ForEach-Object { $_; $bytes.GetString([Text.Encoding]::Unicode.GetBytes($_)) }
$withUserName = @() # only a warning, because the name of an account can be an ordinary word
$check = New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) "mpa-package-$PID")
try {
    foreach ($zip in $sourceZip, $portableZip) {
        $target = Join-Path $check (Split-Path $zip -Leaf)
        Expand-Archive $zip $target
        $root = (Get-ChildItem $target).FullName
        $expected = @{}
        foreach ($line in Get-Content "$root\SHA256SUMS.txt") { $expected[$line.Substring(66)] = $line.Substring(0, 64) }
        foreach ($file in Get-ChildItem $root -Recurse -File -Force) {
            $name = $file.FullName.Substring($root.Length + 1).Replace('\', '/')
            if ($name -match '(^|/)(bin|obj|\.git|\.vs|\.idea|TestResults|artifacts)/|\.(log|pdb|cnf|user|suo)$|(^|/)config\.json$') { throw "$zip contains $name" }
            if ($name -ne 'SHA256SUMS.txt' -and $expected[$name] -ne (Get-FileHash $file.FullName).Hash) { throw "$zip has another $name than its SHA256SUMS.txt" }
            $expected.Remove($name)
            $text = $bytes.GetString([IO.File]::ReadAllBytes($file.FullName))
            foreach ($word in $personal) { if ($text.Contains($word)) { throw "$name in $zip contains the home folder or the e-mail address of this computer" } }
            if ($text -match "\b$([regex]::Escape($env:USERNAME))\b") { $withUserName += "$name in $zip" }
        }
        if ($expected.Count) { throw "$zip lacks $($expected.Keys)" }
    }
    Invoke-Checked { & "$root\MySQLPromptAssistant.exe" --version }
}
finally { Remove-Item $check -Recurse -Force }
if ($withUserName) { Write-Warning "The name of your account, $env:USERNAME, is in these files. Look at them before you publish:`n$($withUserName -join "`n")" }

$sums = Get-FileHash $sourceZip, $portableZip | ForEach-Object { '{0}  {1}' -f $_.Hash.ToLower(), (Split-Path $_.Path -Leaf) }
[IO.File]::WriteAllText("$artifacts\SHA256SUMS.txt", ($sums -join "`n") + "`n")
$sums
Get-Item $sourceZip, $portableZip | ForEach-Object { '{0} bytes  {1}' -f $_.Length, $_.FullName }
