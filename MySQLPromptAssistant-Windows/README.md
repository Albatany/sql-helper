# MySQL Prompt Assistant for Windows

This folder is the Windows version: the terminal part with its tests, scripts and documentation. The language engine, the AI modes and the schema reader
are in `../MySQLPromptAssistant-Linux` and are used from there, so building needs both folders next to each other.
What the program does, with a recording, is on the front page: https://github.com/Albatany/sql-helper

```text
mysql>                                                                <- press Ctrl+G here
```

```text
Write a request and press Enter. :help for help, Esc to go back to mysql.
nlp ~> the 3 most expensive products with stock below 20
```

```text
mysql> SELECT * FROM produk WHERE stok < 20 ORDER BY harga DESC LIMIT 3;█   <- edit it, or press Enter to run it
```

- `mysql.exe` is started unmodified in a pseudoconsole of Windows (ConPTY). Until you press Ctrl+G, it looks and behaves as without this program.
- The default mode, `nlp`, is a fixed grammar that works offline. It refuses instead of guessing.
- `:mode` switches to an AI model: OpenAI, Gemini, Claude, any service with the OpenAI format, or Ollama on your own computer.
  Its SQL is checked before it is typed.
- Nothing runs until you press Enter yourself.

**Status: 0.2.0-alpha.1, experimental.** Tested on Windows 11 Pro 26H2 x64 with MySQL 8.0.46. Not tested on Windows 10, with a real MariaDB client, or in
the terminal of VS Code. The AI modes were tested with stand-in servers only. See [docs/TEST_REPORT.md](docs/TEST_REPORT.md).

| Read | For |
|---|---|
| [INSTALL_WINDOWS.md](docs/INSTALL_WINDOWS.md) | Requirements, installing, building from source |
| [USER_GUIDE.md](docs/USER_GUIDE.md) | Modes, what you can ask, commands, options, privacy |
| [TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md) | Messages and what to do about them |
| [ARCHITECTURE.md](docs/ARCHITECTURE.md) | Design decisions and the measurements behind them |
| [TEST_REPORT.md](docs/TEST_REPORT.md) | What was tested, what was not |

## Scripts

```powershell
.\scripts\test-windows.ps1       # restore, build, run every test
.\scripts\build-windows.ps1      # artifacts\publish\MySQLPromptAssistant.exe
.\scripts\package-windows.ps1    # both ZIP files and SHA256SUMS.txt in artifacts\
```

## License

The license is the `LICENSE` file of the repository, https://github.com/Albatany/sql-helper.
Third-party components keep their own licenses: see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
