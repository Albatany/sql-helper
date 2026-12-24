# MySQL Prompt Assistant 0.2.0-alpha.1 (experimental), Windows x64

Needs Windows 11 on x64 and `mysql.exe` or `mariadb.exe`. .NET is included. Administrator rights are not needed.

Open Windows Terminal or PowerShell in this folder. A double click on the `.exe` only shows a window for a moment.

```powershell
.\MySQLPromptAssistant.exe launch --db-user myuser --db-name toko
```

This connects to `127.0.0.1`, port 3306; for another server add `--db-host` and `--db-port`. If the client is not found, add `--mysql-path "C:\...\mysql.exe"`.

At an empty `mysql>` prompt press **Ctrl+G**, write a request such as `3 produk termahal` or `the 3 most expensive products`, and press Enter.
The SQL appears on the `mysql>` line. It runs only when you press Enter there. In the terminal of VS Code the shortcut is Ctrl+Alt+G.

The built-in `nlp` mode works offline. Type `:mode` on the `~>` line to use OpenAI, Gemini, Claude, another service, or Ollama instead.

- The program has no digital signature, so Windows may warn about it. `Get-FileHash * | Format-List Hash, Path` prints the checksums to compare with `SHA256SUMS.txt`.
- [USER_GUIDE.md](USER_GUIDE.md) lists the modes, what you can ask, all commands and all options.

Tested on Windows 11 Pro 26H2 with `mysql.exe` 8.0.46. Not tested: Windows 10, the client of MariaDB, and the terminal of VS Code.
The AI modes were tested with stand-in servers only.

Source code and license: https://github.com/Albatany/sql-helper. Third-party notices are in the two NOTICES files.
