# Troubleshooting

The assistant writes its messages in Indonesian or English. Both are listed, shortened.

## Ctrl+G is refused

The assistant opens only when it is certain the `mysql` input line is empty. The message appears below the cursor and changes nothing.

| Message | What to do |
|---|---|
| Baris input mungkin berisi teks<br>The input line may contain text | Something was typed, recalled with an arrow key, or completed with Tab. Press Ctrl+C. With MariaDB or MySQL 5.7, type `\c` and press Enter. |
| SQL sebelumnya belum selesai<br>The SQL before this is unfinished | The prompt is `->`. Same as above. |
| Klien sedang sibuk atau meminta kata sandi<br>The client is busy or asks for a password | Wait for the prompt. Just after starting with `mysql --silent`, press Enter once. |
| Prompt ini tidak dikenali<br>This prompt is not recognised | You changed the prompt. Describe it with `--prompt-pattern`, for example `--prompt-pattern '\w+@\w+> '`. The expression must match the whole prompt, including the space at the end. Escape `[`, `(`, `.` and similar characters. |
| Only a beep | `TERM` is `dumb`, so no message can be placed. |

Ctrl+G does something else: in a pager or editor the key goes to that program. The terminal of VS Code
uses Ctrl+G itself and passes it on as Ctrl+Alt+G. If your terminal or tmux uses Ctrl+G too, choose
another key with `--shortcut ctrl-t`.

## Connecting

| Message | Cause |
|---|---|
| Login metadata ditolak<br>The metadata login was refused | Wrong password or user. You can try three times; `mysql` starts anyway, and `:schema name` tries again later with the last password. |
| Tidak bisa terhubung ke ...<br>Cannot connect to ... | Server not running, or wrong host or port. With `--db-host localhost` the assistant uses TCP but `mysql` uses the socket; use `127.0.0.1` or `--db-socket` for both. |
| Database ... tidak ada, atau akun ini tidak punya izin<br>The database ... does not exist, or this account may not see it | Misspelled, or the account has no rights there. MySQL does not say which. |
| Tidak ada tabel yang terlihat<br>No tables are visible | Empty database, or the account lacks `SELECT` on its tables. |
| Sertifikat TLS server tidak bisa diverifikasi<br>The server's TLS certificate cannot be verified | With `VerifyCA` or `VerifyFull`, give the CA file with `--tls-ca`. |

## Requests in the nlp mode

| Message | What to do |
|---|---|
| Kata '...' tidak dikenal<br>The word '...' is not known | The word is neither vocabulary nor a table or column. If it is a value, put it between quotes. Add your own words under `synonyms` in the configuration file. |
| Kolom mana yang berisi '...'?<br>Which column holds '...'? | The assistant never reads rows, so it cannot know. Write `yang kotanya Jakarta` instead of `di Jakarta`. |
| ... bisa berarti ... atau ...<br>... can mean ... or ... | Several tables or columns fit. Write one of the names shown. |
| Tidak ada foreign key ...<br>No foreign key links ... | The tables are not linked in the database. The assistant will not invent a join. |
| SQL terakhir sudah diubah manual<br>The last SQL was edited by hand | Write a complete request, or `:reset`. |
| ... tidak didukung, ... belum didukung<br>... is not supported | See "Not supported" in the [user guide](USER_GUIDE.md). An AI mode may be able to do it. |

The SQL is not what you meant: read the lines that start with `Catatan:` or `Note:`, press Ctrl+C, and write the request in other words.

## AI modes

| Message | What to do |
|---|---|
| ... menolak API key itu<br>... rejected the API key | The key is wrong, revoked, or meant for another provider. You can enter it again on the spot. |
| Saldo atau kredit di ... habis<br>The ... account has no credit left | Add credit at the provider. A subscription to a chat website usually does not include API use. |
| Batas pemakaian ... tercapai<br>The usage limit of ... is reached | Wait a moment, or check the quota of the account. |
| Key itu tidak boleh memakai ..., atau ... tidak melayani wilayah ini<br>The key may not use ..., or ... does not serve this region | Choose another model with `:model NAME`. |
| Model ... tidak ada di ...<br>... has no model ... | Providers retire models. `:model` lists what your key can use; put your choice under `models` in the configuration file. |
| Coba :model claude-opus-5-5<br>Try :model claude-opus-5-5 | The account lets Anthropic store nothing, and the default model needs 30 days of data retention. |
| Alamat ... tidak ditemukan, Tidak bisa terhubung<br>The address ... was not found, Cannot connect | No internet, or a firewall. A proxy is taken from `HTTPS_PROXY`. |
| Sambungan aman ke ... gagal<br>The secure connection to ... failed | Wrong clock, a proxy that opens TLS connections, or missing root certificates (`sudo apt install ca-certificates`). |
| Ollama belum terpasang<br>Ollama is not installed | Install it from https://ollama.com/download. |
| Ollama tidak berjalan di ...<br>Ollama is not running at ... | Run `ollama serve` in another terminal, or set `OLLAMA_HOST` if it runs elsewhere. |
| Model ... belum ada di Ollama<br>Ollama does not have the model ... | Run the `ollama pull ...` command from the message in another terminal. |
| Skema ini terlalu besar untuk model lokal<br>This schema is too large for a local model | More than about 90,000 characters of tables and columns. Use the `nlp` mode or a provider. |
| SQL dari ... ditolak<br>The SQL from ... was refused | The answer was not a harmless `SELECT` on your tables, twice in a row. Nothing was typed. Write the request in other words. |
| ... menolak menjawab permintaan ini<br>... declined to answer this request | The provider's own safety check. Use other words or another mode. |

A long wait: a counter runs while the model works. Esc stops waiting; the provider may still bill the request.

## Running

- **Berkas pembantu ... tidak ada / The helper file ... is missing**: `mysql-pty-host` must be next to `mysql-assistant`.
- **Permission denied**: `chmod +x mysql-assistant mysql-pty-host`; on a USB drive, copy the folder to your home directory first.
- **harus dijalankan langsung di terminal / must run directly in a terminal**: do not start it through a pipe or with redirected output.
- **The terminal behaves strangely after a crash**: type `reset` and Enter. The modes are restored even after `kill -9` of the application,
  but not if the application and its helper are both killed with `kill -9` at the same moment.
- **Ctrl+Z** suspends the assistant together with `mysql`; `fg` brings both back.

## Server setting NO_BACKSLASH_ESCAPES

Values stay safely quoted, but a backslash in a value is doubled, so searches for text containing `\`, `%` or `_` may not match under this mode.
