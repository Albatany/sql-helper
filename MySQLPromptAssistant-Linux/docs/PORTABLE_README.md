# MySQL Prompt Assistant 0.1.0-alpha.1 (experimental), Debian x64

Needs Debian 12 or later on x64, and the `mysql` client. .NET is included. Root is not needed.

```bash
./mysql-assistant launch --db-host 127.0.0.1 --db-user myuser --db-name perusahaan
```

At an empty `mysql>` prompt press **Ctrl+G**, write a request such as `tampilkan semua data pegawai`, and press Enter.
The SQL appears on the `mysql>` line. It runs only when you press Enter there.

- Keep `mysql-assistant` and `mysql-pty-host` in the same folder; both are needed.
- "Permission denied" from a USB drive: copy the folder to your home directory, then `chmod +x mysql-assistant mysql-pty-host`.
- Check the files with `sha256sum -c SHA256SUMS.txt`.
- [USER_GUIDE.md](USER_GUIDE.md) lists what you can ask and all options.

No license has been chosen for this project yet. Third-party notices are in the two NOTICES files.
