# Troubleshooting

The assistant writes its messages in Indonesian or English. Both are listed, shortened.

## Ctrl+G is refused

The assistant opens only when it is certain the `mysql` input line is empty. The message appears below the cursor, or above it on the last row, and
is gone at the next key. It changes nothing.

| Message | What to do |
|---|---|
| Baris input mungkin berisi teks<br>The input line may contain text | Something was typed, recalled with an arrow key, or completed with a function key. Press Esc, then Ctrl+G. After F2, F4, F7 or F9 press Esc twice. |
| SQL sebelumnya belum selesai<br>The SQL before this is unfinished | The prompt is `->`. Type `\c` and press Enter. If it is `'>`, `">` or `` `> ``, a quote is still open: type the same quote first, for example `'\c`. |
| Klien sedang sibuk atau meminta kata sandi<br>The client is busy or asks for a password | Wait for the prompt. |
| Prompt ini tidak dikenali<br>This prompt is not recognised | You changed the prompt. Describe it with `--prompt-pattern`, for example `--prompt-pattern '\w+@\w+> '`. The expression must match the whole prompt, including the space at the end. Escape `[`, `(`, `.` and similar characters. |

Ctrl+G does something else:

- The terminal of VS Code uses Ctrl+G itself and passes it on as Ctrl+Alt+G. You can also choose another key with `--shortcut ctrl-t`.
- While another program uses the window, for example one started with `\!`, the key goes to that program.

## Connecting

| Message | Cause |
|---|---|
| Login metadata ditolak<br>The metadata login was refused | Wrong password or user. You can try three times; `mysql` starts anyway, and `:schema name` tries again later with the last password. |
| Tidak bisa terhubung ke ...<br>Cannot connect to ... | Server not running, or wrong host or port. |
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
| Klien berubah selama asisten terbuka, jadi SQL tidak disisipkan<br>The client changed while the assistant was open, so the SQL is not typed in | For example, the client lost the server and printed something. The SQL is shown so that you can copy it. |

The SQL is not what you meant: read the lines that start with `Catatan:` or `Note:`, press Esc, and write the request in other words.

## AI modes

| Message | What to do |
|---|---|
| ... menolak API key itu<br>... rejected the API key | The key is wrong, revoked, or meant for another provider. You can enter it again on the spot. |
| Saldo atau kredit di ... habis<br>The ... account has no credit left | Add credit at the provider. A subscription to a chat website usually does not include API use. |
| Batas pemakaian ... tercapai<br>The usage limit of ... is reached | Wait a moment, or check the quota of the account. |
| Key itu tidak boleh memakai ..., atau ... tidak melayani wilayah ini<br>The key may not use ..., or ... does not serve this region | Choose another model with `:model NAME`. |
| Model ... tidak ada di ...<br>... has no model ... | Providers retire models. `:model` lists what your key can use; put your choice under `models` in the configuration file. |
| Coba :model claude-opus-5-5<br>Try :model claude-opus-5-5 | The account lets Anthropic store nothing, and the default model needs 30 days of data retention. |
| Alamat ... tidak ditemukan, Tidak bisa terhubung<br>The address ... was not found, Cannot connect | No internet, or a firewall. A proxy is taken from `HTTPS_PROXY`, otherwise from the settings of Windows. |
| Sambungan aman ke ... gagal<br>The secure connection to ... failed | Wrong clock, or a proxy or virus scanner that opens TLS connections. |
| Ollama belum terpasang<br>Ollama is not installed | Install it from https://ollama.com/download, and open a new terminal window. |
| Ollama tidak berjalan di ...<br>Ollama is not running at ... | Start Ollama from the Start menu, or run `ollama serve` in another window. Set `OLLAMA_HOST` if it runs elsewhere. |
| Model ... belum ada di Ollama<br>Ollama does not have the model ... | Run the `ollama pull ...` command from the message in another window. |
| Skema ini terlalu besar untuk model lokal<br>This schema is too large for a local model | More than about 90,000 characters of tables and columns. Use the `nlp` mode or a provider. |
| SQL dari ... ditolak<br>The SQL from ... was refused | The answer was not a harmless `SELECT` on your tables, twice in a row. Nothing was typed. Write the request in other words. |
| ... menolak menjawab permintaan ini<br>... declined to answer this request | The provider's own safety check. Use other words or another mode. |

A long wait: a counter runs while the model works. Esc stops waiting; the provider may still bill the request.

## Starting the program

| Message | What to do |
|---|---|
| mysql.exe atau mariadb.exe tidak ditemukan<br>No mysql.exe or mariadb.exe was found | Install a MySQL client, or show where it is with `--mysql-path`. |
| Ada beberapa klien<br>There are several clients | Choose one of the listed paths with `--mysql-path`, or put it into the configuration file as `mysqlPath`. |
| Perintah ini harus dijalankan langsung di terminal<br>This command must run directly in a terminal | Do not start it through a pipe or with redirected output. |
| Konsol ini memakai mode lama<br>This console is in its old mode | Right-click the title bar, open Properties, switch off "Use legacy console", and open a new window. |
| Program ini membutuhkan Windows 10 versi 1809<br>This program needs Windows 10 version 1809 | Older versions of Windows have no pseudoconsole. |
| Konfigurasi ...: baris ... tidak valid atau tidak dikenal<br>Configuration ...: line ... is not valid or not known | A typing error in `config.json`, or a name that does not exist. In a path, write `/` or `\\` instead of a single `\`. |

- **A window opens and closes at once.** You started the `.exe` with a double click. Open Windows Terminal or PowerShell in its folder and start it there with `launch`.
- **"Running scripts is disabled on this system"** concerns only the scripts for building from source. See [INSTALL_WINDOWS.md](INSTALL_WINDOWS.md) in the source code.

## Windows warns about the program

The program has no digital signature. On the test computer, a copy with the mark that browsers give to downloads started from PowerShell and from
`cmd.exe` without a question, and a scan with Microsoft Defender found no threat. The first start took 4 seconds, while Defender looked at the new file.

Other settings are stricter:

- Smart App Control, a part of Windows 11, blocks programs that have no signature and are unknown to Microsoft. It has
  [no exception for a single program](https://support.microsoft.com/en-us/windows/security/threat-malware-protection/smart-app-control-frequently-asked-questions),
  and a copy that you build yourself has no signature either. It was off on the test computer.
- SmartScreen may show "Windows protected your PC" after a double click in the Explorer. This was not tried, because the program has to be started in
  a terminal.
- A company can allow only certain programs.

Do not switch off a protection for this program. If it is blocked, ask whoever looks after the computer.

## While it runs

- **Two lines of `mysql` are mixed after Ctrl+C stopped a query.** That is `mysql.exe` itself: two of its threads write at the same time. It happens
  without this program too. The lines after it are complete.
- **A table appears letter by letter.** Something keeps all processors busy. `mysql.exe` writes its tables one character at a time, and then every
  character has to wait. On the test computer a table of five rows took about 6 seconds without this program and 7 to 9 with it, instead of less than
  0.1 seconds.
- **The arrow keys bring back nothing at the start.** The history of the prompt lives in the console and starts empty with this program.
- **The mouse does nothing in a program started with `\!`.** Only keys are passed on.
- **The last keys are missing.** What you type in the instant after `quit` can be lost.

## After the program was killed

If you end `MySQLPromptAssistant.exe` in the Task Manager, a second copy of it cleans up: it ends `mysql.exe` and gives the window back to the shell.

On a very busy computer the shell can be quicker. Then the text of the assistant stays on the screen, with the prompt of the shell below it. The shell
works normally there. Close the window to get rid of the text.

If both copies are killed at the same moment, for example with `taskkill /T /F`, nobody cleans up. Close the window and open a new one.

## Server setting NO_BACKSLASH_ESCAPES

Values stay safely quoted, but a backslash in a value is doubled, so searches for text containing `\`, `%` or `_` may not match under this mode.
