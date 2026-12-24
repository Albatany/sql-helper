# Installing on Windows

## Requirements

| | |
|---|---|
| System | Windows 11, x64. Tested only on Windows 11 Pro 26H2, build 26300.10253. It is written to run on Windows 10 version 1809 or later as well, but nobody has tested it there. |
| Terminal | Windows Terminal or the classic console window, without its option "Use legacy console". |
| Client | `mysql.exe` (MySQL 8 or later) or `mariadb.exe`. It comes with MySQL Server, XAMPP, Laragon and WAMP. Tested with `mysql.exe` 8.0.46 only. |
| Server account | Must be able to see the tables it asks about. `SELECT` on them is enough. |
| Only for the AI modes | An API key and the internet, or [Ollama](https://ollama.com/download) with one model. |

.NET does not have to be installed, and administrator rights are not needed. In the default mode the program uses the network only for the
MySQL connection you configure.

## Portable ZIP

```powershell
Expand-Archive MySQLPromptAssistant-Windows-portable.zip .
```

```powershell
cd mysql-prompt-assistant
```

```powershell
.\MySQLPromptAssistant.exe launch --db-user myuser --db-name toko
```

The program is this one `.exe` with .NET inside. It changes nothing on the computer: no registry entry, no `PATH`, no service. To remove it,
delete the folder and, if you created it, `%APPDATA%\mysql-prompt-assistant`.

It has to run in a terminal. A double click in the Explorer only shows a window for a moment.

The program has no digital signature, so Windows may warn about it. See [troubleshooting](TROUBLESHOOTING.md#windows-warns-about-the-program).

**Checking the files.** `SHA256SUMS.txt` in the folder lists the checksum of every file. This prints the ones you have:

```powershell
Get-FileHash * | Format-List Hash, Path
```

**USB drives.** Copy the folder; the program runs from there. The computer still needs the MySQL client.

## Which client is started

The program takes `mysql.exe`, then `mariadb.exe`, from `PATH`. If `PATH` has none, it looks in these folders:

- `C:\Program Files\MySQL\*\bin` and `C:\Program Files\MariaDB *\bin`
- `C:\xampp\mysql\bin`, `C:\laragon\bin\mysql\*\bin`, `C:\wamp64\bin\mysql\*\bin`

If it finds several, it lists them and you choose one with `--mysql-path`. The chosen path and its version are shown at the start.

## Optional: a model on your own computer

Install Ollama from https://ollama.com/download, download one model, and type `:mode ollama` on the assistant's `~>` line.
`qwen2.5-coder:3b` is a 1.9 GB download and is made for code. On a computer without a graphics card, answers can take a while.

```powershell
ollama pull qwen2.5-coder:3b
```

## Build from source

Needs the .NET 10 SDK (LTS, supported until November 2028):

```powershell
winget install Microsoft.DotNet.SDK.10
```

The folder `MySQLPromptAssistant-Linux` must lie next to `MySQLPromptAssistant-Windows`, as in the repository and in the source ZIP. The language
engine, the AI modes and the schema reader are there, and this version uses them directly.

In the folder `MySQLPromptAssistant-Windows`:

```powershell
.\scripts\test-windows.ps1
```

```powershell
.\scripts\build-windows.ps1
```

```powershell
.\scripts\package-windows.ps1
```

Restoring packages needs the internet once; building and testing afterwards does not. The tests take about two minutes.

Tests that need MySQL start their own private server from the `mysqld.exe` next to `mysql.exe`: with an empty data directory in `%TEMP%`, on a free
port of `127.0.0.1`, and without access to your databases. They remove it afterwards. Without `mysqld.exe` these tests are reported as skipped.

**"Running scripts is disabled on this system."** Read the script first. Then allow it for this one process, which changes no setting of the computer:

```powershell
powershell -ExecutionPolicy RemoteSigned -File .\scripts\build-windows.ps1
```

**"The file ... is not digitally signed."** Windows marks files from a downloaded ZIP. After reading the scripts, remove the mark:

```powershell
Unblock-File .\scripts\*.ps1
```
