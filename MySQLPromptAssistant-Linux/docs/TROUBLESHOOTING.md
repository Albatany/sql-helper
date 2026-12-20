# Troubleshooting

## Ctrl+G is refused

The assistant opens only when it is certain the `mysql` input line is empty. The message appears below the cursor and changes nothing.

| Message | What to do |
|---|---|
| Baris input mungkin berisi teks | Something was typed, recalled with an arrow key, or completed with Tab. Press Ctrl+C. With MariaDB or MySQL 5.7, type `\c` and press Enter. |
| SQL sebelumnya belum selesai | The prompt is `->`. Same as above. |
| Klien sedang sibuk atau meminta kata sandi | Wait for the prompt. Just after starting with `mysql --silent`, press Enter once. |
| Prompt ini tidak dikenali | You changed the prompt. Describe it with `--prompt-pattern`, for example `--prompt-pattern '\w+@\w+> '`. The expression must match the whole prompt, including the space at the end. Escape `[`, `(`, `.` and similar characters. |
| Only a beep | `TERM` is `dumb`, so no message can be placed. |

Ctrl+G does something else: in a pager or editor the key goes to that program. If your terminal or tmux uses Ctrl+G itself, choose
another key with `--shortcut ctrl-t`.

## Connecting

| Message | Cause |
|---|---|
| Login metadata ditolak | Wrong password or user. You can try three times; `mysql` starts anyway, and `:schema name` tries again later with the last password. |
| Tidak bisa terhubung | Server not running, or wrong host or port. With `--db-host localhost` the assistant uses TCP but `mysql` uses the socket; use `127.0.0.1` or `--db-socket` for both. |
| Database ... tidak ada, atau akun ini tidak punya izin | Misspelled, or the account has no rights there. MySQL does not say which. |
| Tidak ada tabel yang terlihat | Empty database, or the account lacks `SELECT` on its tables. |
| Sertifikat TLS server tidak bisa diverifikasi | With `VerifyCA` or `VerifyFull`, give the CA file with `--tls-ca`. |

## Requests

- **Kata '...' tidak dikenal**: a word that is neither vocabulary nor a table or column. Put values between quotes. Add your own words under `synonyms` in the configuration file.
- **bisa berarti ... atau ...**: the column exists in several tables. Write one of the names shown.
- **Tidak ada foreign key**: the tables are not linked in the database. The assistant will not invent a join.
- **SQL terakhir sudah diubah manual**: write a complete request, or `:reset`.

## Running

- **Berkas pembantu ... tidak ada**: `mysql-pty-host` must be next to `mysql-assistant`.
- **Permission denied**: `chmod +x mysql-assistant mysql-pty-host`; on a USB drive, copy the folder to your home directory first.
- **harus dijalankan langsung di terminal**: do not start it through a pipe or with redirected output.
- **The terminal behaves strangely after a crash**: type `reset` and Enter. The modes are restored even after `kill -9` of the application,
  but not if the application and its helper are both killed with `kill -9` at the same moment.
- **Ctrl+Z** suspends the assistant together with `mysql`; `fg` brings both back.

## Server setting NO_BACKSLASH_ESCAPES

Values stay safely quoted, but a backslash in a value is doubled, so searches for text containing `\`, `%` or `_` may not match under this mode.
