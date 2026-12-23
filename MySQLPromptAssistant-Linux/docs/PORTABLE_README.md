# MySQL Prompt Assistant 0.2.0-alpha.1 (experimental), Debian x64

Needs Debian 12 or later on x64, and the `mysql` client. .NET is included. Root is not needed.

```bash
./mysql-assistant launch --db-user myuser --db-name toko
```

This connects to `127.0.0.1`, port 3306; for another server add `--db-host` and `--db-port`.

At an empty `mysql>` prompt press **Ctrl+G**, write a request such as `3 produk termahal` or `the 3 most expensive products`, and press Enter.
The SQL appears on the `mysql>` line. It runs only when you press Enter there.

The built-in `nlp` mode works offline. Type `:mode` on the `~>` line to use OpenAI, Gemini, Claude, another service, or Ollama instead.

- Keep `mysql-assistant` and `mysql-pty-host` in the same folder; both are needed.
- "Permission denied" from a USB drive: copy the folder to your home directory, then `chmod +x mysql-assistant mysql-pty-host`.
- Check the files with `sha256sum -c SHA256SUMS.txt`.
- [USER_GUIDE.md](USER_GUIDE.md) lists the modes, what you can ask, all commands and all options.

Source code and license: https://github.com/Albatany/sql-helper. Third-party notices are in the two NOTICES files.
