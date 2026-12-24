# User guide

## The basics

1. Start: `.\MySQLPromptAssistant.exe launch --db-user myuser --db-name toko`. Two questions for the password follow: the first is from this
   program, which reads the structure of the database, and the second is from `mysql` itself.
2. At an empty `mysql>` prompt press **Ctrl+G**. The assistant opens on a screen of its own, with the line `nlp ~> `.
3. Write a request in Indonesian or English and press Enter. The screen closes, and the SQL is on one line at the `mysql>` prompt.
4. Change it if you like. **Press Enter to run it**, or Esc to throw it away.

```text
mysql>                                                                <- press Ctrl+G here
```

```text
Write a request and press Enter. :help for help, Esc to go back to mysql.
nlp ~> the 3 most expensive products with stock below 20
```

```text
mysql> SELECT * FROM produk WHERE stok < 20 ORDER BY harga DESC LIMIT 3;█   <- edit it, or press Enter
```

If the program had to interpret something, it shows the SQL with a note first and types it only after one more Enter:

```text
nlp ~> total orders per month
SELECT DATE_FORMAT(tanggal, '%Y-%m') AS month, SUM(total)
FROM pesanan
GROUP BY DATE_FORMAT(tanggal, '%Y-%m');
Note: 'total orders' is read as the sum of all total values (SUM). For the number of rows, write 'number of pesanan'.
Enter: type the SQL into mysql. Esc: back.
```

The SQL is typed on one line because the client treats a line break as Enter. Enter is ignored for 0.3 seconds after the SQL appears, or for
1 second after an answer from an AI model, so a double tap cannot run it. Whoever keeps pressing Enter waits longer.

To throw the SQL away, use Esc. Ctrl+C does it too with MySQL 8, but it can end the client of MariaDB.

The assistant answers in the language of the request. What it says before the first request follows the display language of Windows,
or `language` in the [configuration file](#configuration-file).

### Keys on the assistant's screen

| Key | |
|---|---|
| Enter | send the request |
| Esc, Ctrl+G, Ctrl+C, or Ctrl+D on an empty line | back to `mysql`, which is as you left it |
| Ctrl+U | clear the line |
| Up, Down, Page Up, Page Down | scroll the conversation |

The conversation is still there when you open the assistant again. It is kept in memory until the program ends.

## Modes

The mode decides who writes the SQL. Its name is part of the assistant's prompt: `nlp ~> `, `gemini ~> `.

| Mode | Who writes the SQL | Needs |
|---|---|---|
| `nlp` (default) | a grammar inside the program; the same sentence always gives the same SQL | nothing |
| `openai`, `gemini`, `claude` | an AI model of that provider | an API key and the internet |
| `custom` | any service with the OpenAI chat format | its address in the configuration file |
| `ollama` | an AI model on this computer | [Ollama](https://ollama.com/download) and a model |

`:mode` shows them all, `:mode gemini` changes the mode, and `:mode gemini MODEL` also chooses the model. `--mode ollama` starts in that mode.
The mode lasts until you change it or close the program. If something is missing, the mode stays as it was and the message says what to do.

### With an API key

| Mode | Variable | Default model |
|---|---|---|
| `openai` | `OPENAI_API_KEY` | `gpt-6.3-astra` |
| `gemini` | `GEMINI_API_KEY` | `gemini-flash-latest` |
| `claude` | `ANTHROPIC_API_KEY` | `claude-opus-5-6` |
| `custom` | `MPA_API_KEY` | none, name one |

**Leave the variable empty and type the key when the program asks for it.** You see stars while you type. A key stays in memory until the program
ends. It is never written to a file, never shown, and sent only to the address of its own provider. There is no option for it on the command
line, because other programs could read it there.

If you do want the variable, set it without writing the key into the command. This asks for it with stars, and the variable is gone when you close
the window:

```powershell
$env:GEMINI_API_KEY = [Net.NetworkCredential]::new('', (Read-Host 'API key' -AsSecureString)).Password
```

Every program that you start in this window gets the variable too. Do not use `setx`: it stores the key in the registry.

- The provider bills you for each request. The whole table structure goes along every time, so a database with hundreds of tables costs more.
- `claude-opus-5-6` is only available to accounts that let Anthropic keep data for 30 days. Under zero data retention, use `:model claude-opus-5-5`.
- `:model` lists the models your key can use.

### With Ollama

Start Ollama from the Start menu, and download a model once:

```powershell
ollama pull qwen2.5-coder:3b
```

Then type `:mode ollama`. If Ollama has exactly one model, it is used; otherwise name it, for example `:mode ollama llama3.2`.
The first answer can take long because the model has to be loaded. Press Esc to stop waiting.
No local model has been measured with this program yet, so read its SQL with extra care.

The program looks for Ollama at `127.0.0.1:11434`, or at the address in `OLLAMA_HOST`.
Ollama also offers models whose name ends in `cloud`. These run on the servers of ollama.com, and the program says so when you choose one.

### Another service

Put its address in the [configuration file](#configuration-file) as `customUrl`, for example `https://openrouter.ai/api/v1`, and choose a model
with `:mode custom MODEL`. The address must start with `https://`; plain `http://` is accepted only for this computer.

### What is checked before AI SQL is typed

An answer is typed only if it is one `SELECT` (or `WITH ... SELECT`) that uses existing tables and columns of the loaded database, and only functions
from a list of harmless ones. Everything else is refused: writing or locking statements, `INTO OUTFILE`, `SLEEP`, `LOAD_FILE`, variables,
other databases, stored functions, and anything longer than 4,000 characters. After a refusal the model gets one more try, and then you get the reason.

**The check cannot tell whether the model understood you.** Read the SQL before you press Enter.

## What you can ask in the nlp mode

The examples use `produk (id_produk, nama, harga, stok, stok_minimum, ...)`, `pelanggan (id_pelanggan, nama, kota, telepon, ...)` and
`pesanan (id_pesanan, id_pelanggan, tanggal, total, status, ...)`. English requests work on Indonesian table names and the other way round.

| Request | SQL |
|---|---|
| nama, harga, dan stok produk<br>*name, price and stock of products* | `SELECT nama, harga, stok FROM produk;` |
| kota unik dari pelanggan<br>*unique cities of customers* | `SELECT DISTINCT kota FROM pelanggan;` |
| pelanggan yang kotanya Jakarta atau Bandung<br>*customers whose city is Jakarta or Bandung* | `... WHERE kota = 'Jakarta' OR kota = 'Bandung';` |
| produk yang namanya mengandung 'kopi'<br>*products whose name contains 'kopi'* | `... WHERE nama LIKE '%kopi%';` |
| produk dengan harga antara 10 ribu dan 50 ribu<br>*products priced between 10 and 50 thousand* | `... WHERE harga BETWEEN 10000 AND 50000;` |
| pelanggan yang teleponnya kosong<br>*customers without a phone number* | `... WHERE telepon IS NULL;` |
| pesanan 7 hari terakhir<br>*orders in the last 7 days* | `... WHERE tanggal >= '2026-12-16';` (on 23 December 2026) |
| produk yang stoknya di bawah stok minimum<br>*products whose stock is below the minimum stock* | `... WHERE stok < stok_minimum;` |
| produk yang harganya di atas rata-rata<br>*products priced above average* | `... WHERE harga > (SELECT AVG(harga) FROM produk);` |
| harga tertinggi dan terendah<br>*highest and lowest price* | `SELECT MAX(harga), MIN(harga) FROM produk;` |
| 5 produk termahal<br>*the 5 most expensive products* | `... ORDER BY harga DESC LIMIT 5;` |
| jumlah pesanan per status<br>*number of orders per status* | `SELECT status, COUNT(*) FROM pesanan GROUP BY status;` |
| total pesanan per bulan<br>*total orders per month* | `SELECT DATE_FORMAT(tanggal, '%Y-%m') AS bulan, SUM(total) ... GROUP BY ...;` |
| kota yang pelanggannya lebih dari 1<br>*cities with more than 1 customer* | `... GROUP BY kota HAVING COUNT(*) > 1;` |
| nama pelanggan beserta tanggal pesanannya<br>*customer names with their order dates* | `... FROM pelanggan INNER JOIN pesanan ON ...;` |
| pelanggan yang belum pernah pesan<br>*customers who never ordered* | `... WHERE NOT EXISTS (SELECT 1 FROM pesanan WHERE ...);` |
| pelanggan yang punya lebih dari 2 pesanan<br>*customers with more than 2 orders* | `... WHERE (SELECT COUNT(*) FROM pesanan WHERE ...) > 2;` |

**Names.** Use spaces instead of underscores, add `-nya`, or use common synonyms (`karyawan`, `upah`, `salary`). If a name exists in
several tables, write it in full: `pelanggan.nama`. Names between backticks are taken literally.

**Values.** Text between quotes is always safe: `'Budi Santoso'`. After a column, a plain word works too: `yang kotanya Jakarta`. Without a column
(`pelanggan di Jakarta`) the assistant asks which one you mean, because it never reads the rows of a table.

**Numbers.** `5.000.000`, `5 juta`, `2,5 juta`, `1 juta 500 ribu`, `750rb`, `Rp 5.000`, `5k` and `2.5 million` all work. Dots in groups of three
separate thousands; any other dot is a decimal point.

**Dates.** `2024-01-31`, `17 Agustus 2020`, `August 17, 2020`, `kemarin`, `minggu ini`, `bulan lalu`, `last year`, `7 hari terakhir`.
The dates in the SQL are worked out from the clock of this computer.

**Joins** are made only from foreign keys declared in the database.

**Spelling.** An unknown word that is one typing slip away from a known one is usually corrected, and a note says so. Values are never corrected.

**Notes.** A line starting with `Catatan:` or `Note:` tells you how an unclear word was read, for example `total pesanan` as `SUM(total)`. If it is
not what you meant, press Esc and write the request in other words.

## Continuing a query

In every mode the next request can build on the last query:

`yang stoknya di bawah 20` · `with stock below 20` · `only the name and price` · `tambahkan kondisi harga minimal 5 juta` · `tambahkan nama bagian` ·
`urutkan dari gaji tertinggi` · `sort by highest salary` · `batasi 10 data` · `limit to 10` · `ubah batas menjadi 3` · `hapus pengurutan` ·
`remove the salary column` · `ganti kondisi menjadi gaji di atas 9 juta` · `kembali ke query sebelumnya` · `go back to the previous query`

If you edited the inserted SQL by hand, the assistant no longer knows what it says and asks for a new, complete request.

## Commands

Commands are typed on the `~>` line, so they never reach `mysql`.

| | |
|---|---|
| `:mode` | show all modes and the current one |
| `:mode NAME`, `:mode NAME MODEL` | change the mode, and the model with it |
| `:model`, `:model NAME` | show the available models, or change the model |
| `:schema` | show tables and columns |
| `:schema refresh` | read the structure again, after `ALTER TABLE` for example |
| `:schema NAME` | use another database's structure. This does not change the database in `mysql`; run `USE name;` there too |
| `:explain` | describe the last query in words |
| `:history`, `:undo`, `:reset` | queries of this session (up to 20, in memory only) |
| `:error` | explain the last error from `mysql` |
| `:help`, `:quit-assistant` | help; back to `mysql` |

## Not supported

In every mode: anything that changes data or structure (`INSERT`, `UPDATE`, `DELETE`, `CREATE`, `ALTER`, `DROP`, `TRUNCATE`), transactions and stored procedures.

In the `nlp` mode also:

- the latest or highest row of each group (`pesanan terakhir tiap pelanggan`, `highest paid employee in each department`)
- the second or third in a ranking (`gaji tertinggi kedua`), and ranges such as "rows 11 to 20"
- words for sales figures without a number to sort by (`produk terlaris`, `best selling products`)
- percentages, differences, `UNION`, window functions, joining a table to itself, and joins without a foreign key
- calculating over a query that has a limit
- grouping by week

These are refused with a message. An AI mode can handle most of them.

## Options

`MySQLPromptAssistant launch [options] [-- arguments for mysql]`

| Option | Default |
|---|---|
| `--mode MODE` | `nlp` |
| `--mysql-path PATH` | `mysql.exe`, then `mariadb.exe`, from `PATH`, then from the usual folders |
| `--db-host`, `--db-port` | `127.0.0.1`, `3306` |
| `--db-user`, `--db-name` | your Windows user name; none |
| `--tls-mode MODE` | `Preferred`. Also `Disabled`, `Required`, `VerifyCA`, `VerifyFull`. Used for both connections. With the client of MariaDB, write its own TLS options after `--` |
| `--tls-ca PATH` | none |
| `--shortcut KEY` | `ctrl-g`. Every letter except c, d, h, i, j, m and z |
| `--prompt-pattern REGEX` | none; for a changed `mysql` prompt, may be repeated |

Everything after `--` goes to the client unchanged and **replaces** the connection arguments the assistant would build, so a login path or an
option file works:

```powershell
.\MySQLPromptAssistant.exe launch --db-user ani --db-name toko -- --login-path=kerja --default-character-set=utf8mb4 toko
```

- Without `--default-character-set=utf8mb4` the client uses the character set of the console, and characters outside it silently become `?`.
- Windows PowerShell splits an unquoted argument such as `-h127.0.0.1` at the first dot. Write it with quotes: `'-h127.0.0.1'`.
- Passwords on the command line are refused.

## Configuration file

Optional, read-only for the application: `%APPDATA%\mysql-prompt-assistant\config.json`.

```json
{
  "mysqlPath": "C:/Program Files/MySQL/MySQL Server 8.0/bin/mysql.exe",
  "user": "myuser",
  "database": "toko",
  "language": "id",
  "mode": "ollama",
  "models": { "ollama": "qwen2.5-coder:3b", "gemini": "gemini-flash-latest" },
  "customUrl": "https://openrouter.ai/api/v1",
  "shortcut": "ctrl-t",
  "promptPatterns": ["\\w+@\\w+> "],
  "synonyms": { "barang": "produk" }
}
```

`language` is `id` or `en`. Other names: `host`, `port`, `tlsMode`, `tlsCa`. Write `/` or `\\` in a path. Any unknown name is an error, so a password
or an API key cannot be stored here by accident.

## Privacy

| Mode | What is sent | To |
|---|---|---|
| `nlp` | nothing | nobody |
| `ollama` | request, structure, last SQL | Ollama on your computer, or ollama.com for a `cloud` model |
| `openai`, `gemini`, `claude`, `custom` | request, structure, last SQL | the provider you chose |

The structure is the name of the database, its tables, columns, types, keys and foreign keys, including the values of `ENUM` columns.
**Rows, results and passwords are never sent.** Values that you write in a request are part of the request, and so are those in the last SQL.

Passwords and keys are kept in memory only. Requests, queries and errors are never written to a file by the assistant.
The only queries it runs are `SELECT`s on `INFORMATION_SCHEMA`. It never reads table rows.

The lines you typed at the `mysql>` prompt, which the arrow keys bring back, are in the memory of the console. They start empty each time and are gone
when the program ends.

If a program crashes, Windows can store a report with its environment variables, and so with a key that is kept in one. This program switches
these reports off for itself, except for one kind of crash that Windows always reports. For `mysql.exe` they stay as Windows has them.
A key that you type into the question of the program is not in the environment.
