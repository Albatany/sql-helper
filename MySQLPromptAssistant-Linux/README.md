# MySQL Prompt Assistant for Debian Linux

This folder is the complete Linux project: source, tests, scripts and documentation.
What the program does, with a recording, is on the front page: https://github.com/Albatany/sql-helper

```text
mysql>                                                                <- press Ctrl+G here
nlp ~> 3 produk termahal yang stoknya di bawah 20
SELECT *
FROM produk
WHERE stok < 20
ORDER BY harga DESC
LIMIT 3;
mysql> SELECT * FROM produk WHERE stok < 20 ORDER BY harga DESC LIMIT 3;█   <- edit it, or press Enter to run it
```

- The `mysql` client is started unmodified on a real pseudo-terminal, so colours, history, paging and Ctrl+C work as usual.
- The default mode, `nlp`, is a fixed grammar that works offline. It refuses instead of guessing.
- `:mode` switches to an AI model: OpenAI, Gemini, Claude, any service with the OpenAI format, or Ollama on your own computer.
  Its SQL is checked before it is typed.
- Nothing runs until you press Enter yourself.

**Status: 0.2.0-alpha.1, experimental.** Tested on Debian 13 x64 with MySQL 8.4.13. Not tested with a real MariaDB client, and the AI modes
were tested with stand-in servers only. See [docs/TEST_REPORT.md](docs/TEST_REPORT.md).

| Read | For |
|---|---|
| [INSTALL_LINUX.md](docs/INSTALL_LINUX.md) | Requirements, installing, building from source |
| [USER_GUIDE.md](docs/USER_GUIDE.md) | Modes, what you can ask, commands, options, privacy |
| [TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md) | Messages and what to do about them |
| [ARCHITECTURE.md](docs/ARCHITECTURE.md) | Design decisions and the measurements behind them |
| [TEST_REPORT.md](docs/TEST_REPORT.md) | What was tested, what was not |

## Scripts

```bash
./scripts/test-linux.sh      # restore, build, run every test
./scripts/build-linux.sh     # artifacts/publish/
./scripts/package-linux.sh   # both ZIP files and SHA256SUMS.txt in artifacts/
```

## License

The license is the `LICENSE` file of the repository, https://github.com/Albatany/sql-helper.
Third-party components keep their own licenses: see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
