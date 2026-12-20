# MySQL Prompt Assistant (Debian Linux)

Write a request in Indonesian (or simple English), get a checked `SELECT` on the input line of the **real** `mysql` client.
You press Enter yourself; nothing runs on its own.

```text
mysql>                                                   <- press Ctrl+G here
asisten> tampilkan nama pegawai yang gajinya di atas 5 juta
SELECT nama_pegawai
FROM pegawai
WHERE gaji > 5000000;
mysql> SELECT nama_pegawai FROM pegawai WHERE gaji > 5000000;█   <- edit it, or press Enter to run it
```

- Works offline. A fixed grammar and your database's own table structure do the work: no AI model, no service, no API key.
- The `mysql` client is started unmodified on a real pseudo-terminal, so colours, history, paging and Ctrl+C work as usual.
- It refuses instead of guessing: unknown words, ambiguous columns and missing relationships produce a question, not SQL.

**Status: 0.1.0-alpha.1, experimental.** Tested on Debian 13 x64 with the MySQL 8.4.13 client. Not tested with a real MariaDB client.
See [docs/TEST_REPORT.md](docs/TEST_REPORT.md).

## Start

```bash
./mysql-assistant launch --db-host 127.0.0.1 --db-user myuser --db-name perusahaan
```

You are asked for the password twice: once by the assistant, to read the table structure, and once by `mysql` itself.

| Read | For |
|---|---|
| [INSTALL_LINUX.md](docs/INSTALL_LINUX.md) | Requirements, installing, building from source |
| [USER_GUIDE.md](docs/USER_GUIDE.md) | What you can ask, commands, options |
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

No license has been chosen for this project yet. Until the owner adds one, no permission to copy or redistribute is granted.
Third-party components keep their own licenses: see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
