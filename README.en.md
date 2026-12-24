<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/logo-dark.svg">
  <img src="assets/logo-light.svg" alt="MySQL Prompt Assistant" width="640">
</picture>

Ask for data in everyday words inside the `mysql` client, and the SQL is typed on the `mysql>` line for you to check. You are still the one who presses Enter.

<img src="assets/demo.svg" alt="Terminal recording: Ctrl+G opens the assistant inside the mysql client, a request in Indonesian becomes a SELECT on the mysql line, and the user presses Enter to run it." width="780">

This is a recording of a real session with the `mysql` 8.4.13 client in `nlp` mode, without internet. [Baca halaman ini dalam bahasa Indonesia.](README.md)

## `~>` what is this?

MySQL Prompt Assistant starts the `mysql` client that is already on your computer and waits for **Ctrl+G**. Until you press it, all you see is plain `mysql`, with the same colours, prompt and command history. One of the tests checks this by comparing the screen output, byte for byte, with the client started on its own. Numbers that differ every time, such as query times and connection ids, are left out. On Windows, the text, the colours and the position of the cursor are compared instead.

Ctrl+G opens a line that starts with `nlp ~>` below the prompt. You write a request in English or Indonesian, and the assistant types one `SELECT` on the `mysql>` line **without pressing Enter**. You can still change that SQL, and it runs only when you press Enter.

The assistant can only write `SELECT`, so it refuses a request like `delete products with no stock`.

## `~>` how do I install it?

### Linux

You need Debian 12 or later (x64) and the `mysql` client. The portable ZIP already contains .NET.

Download `MySQLPromptAssistant-Linux-Debian-portable.zip` from the [Releases](https://github.com/Albatany/sql-helper/releases) page, then:

```bash
unzip MySQLPromptAssistant-Linux-Debian-portable.zip
cd mysql-prompt-assistant
./mysql-assistant launch --db-user USER_NAME --db-name DATABASE_NAME
```

You can also build it from source with the .NET 10 SDK, `gcc` and `make`:

```bash
git clone https://github.com/Albatany/sql-helper.git
cd sql-helper/MySQLPromptAssistant-Linux
./scripts/build-linux.sh
./artifacts/publish/mysql-assistant launch --db-user USER_NAME --db-name DATABASE_NAME
```

This connects to `127.0.0.1`, port 3306. For another server, add `--db-host` and `--db-port`. The [installation guide](MySQLPromptAssistant-Linux/docs/INSTALL_LINUX.md) lists all requirements.

### Windows

You need Windows 11 (x64) and `mysql.exe`, which comes with MySQL Server. The portable ZIP already contains .NET, and administrator rights are not needed.

Download `MySQLPromptAssistant-Windows-portable.zip` from the [Releases](https://github.com/Albatany/sql-helper/releases) page, then open PowerShell in the download folder:

```powershell
Expand-Archive MySQLPromptAssistant-Windows-portable.zip .
cd mysql-prompt-assistant
.\MySQLPromptAssistant.exe launch --db-user USER_NAME --db-name DATABASE_NAME
```

To build it from source, all you need is the .NET 10 SDK:

```powershell
git clone https://github.com/Albatany/sql-helper.git
cd sql-helper\MySQLPromptAssistant-Windows
.\scripts\build-windows.ps1
.\artifacts\publish\MySQLPromptAssistant.exe launch --db-user USER_NAME --db-name DATABASE_NAME
```

The program has no digital signature, so Windows may show a warning. The [installation guide for Windows](MySQLPromptAssistant-Windows/docs/INSTALL_WINDOWS.md) tells you how to check the files and lists all requirements.

## `~>` how do I use it?

1. Run `mysql-assistant launch` as shown above. You are asked for the database password twice: by the assistant, which reads the table structure, and then by `mysql` itself.
2. At an empty `mysql>` prompt, press **Ctrl+G**.
3. Write your request and press Enter. The SQL appears on the `mysql>` line.
4. Read the SQL. If it is what you want, press Enter again to run it.

The next request can build on the last one. After `the 3 most expensive products`, for example, you can write `with stock below 20` or `only the name and price`.

| Key | Where | What happens |
|---|---|---|
| Ctrl+G | an empty `mysql>` prompt | the assistant opens |
| Enter | the `~>` line | the request is read and the SQL is typed |
| Enter | the `mysql>` line | `mysql` runs the SQL |
| Ctrl+C | the `mysql>` line | SQL that has not run is thrown away |
| Esc | the `~>` line | the assistant closes |

A double tap on Enter does not run the SQL. The key is ignored for 0.3 seconds after the SQL appears, or for 1 second if an AI model wrote it.

### What is different on Windows

- The program is called `MySQLPromptAssistant.exe`, and the assistant opens on a screen of its own. When it closes, the `mysql` screen is exactly as it was.
- If a line that starts with `Note:` follows the SQL, the assistant waits for one more Enter before it types the SQL, so that you can read the note.
- Esc throws away SQL that has not run.
- The terminal of VS Code uses Ctrl+G itself, so press Ctrl+Alt+G there.

## `~>` all commands

You type every command on the `~>` line, so none of them ever reaches `mysql`.

| Command | What it does |
|---|---|
| `:mode` | shows all modes and the one in use |
| `:mode NAME` | switches to `nlp`, `openai`, `gemini`, `claude`, `custom` or `ollama` |
| `:mode NAME MODEL` | switches the mode and picks a model, such as `:mode ollama llama3.2` |
| `:model` | shows the model in use and the others that are available |
| `:model NAME` | changes the model and keeps the mode |
| `:schema` | shows the tables and columns the assistant knows |
| `:schema refresh` | reads the table structure again, after an `ALTER TABLE` for example |
| `:schema DATABASE` | uses the structure of another database and leaves the one in `mysql` alone |
| `:explain` | explains the last SQL in words |
| `:history` | lists the SQL of this session, up to 20 entries |
| `:undo` | goes back to the SQL before |
| `:reset` | forgets all SQL of this session for a fresh start |
| `:error` | explains the last error from `mysql` |
| `:help` | lists the commands |
| `:quit-assistant` | closes the assistant, the same as Esc |

You can choose the first mode at the start, for example with `--mode ollama`. If your terminal or `tmux` already uses Ctrl+G, pick another key with `--shortcut ctrl-t`. The [user guide](MySQLPromptAssistant-Linux/docs/USER_GUIDE.md) covers the other options and the configuration file, and there is a [separate one for Windows](MySQLPromptAssistant-Windows/docs/USER_GUIDE.md).

## `~>` choose a mode

| Mode | Who writes the SQL | What it needs |
|---|---|---|
| `nlp` (default) | a grammar inside the program, so the same sentence always gives the same SQL | nothing |
| `openai`, `gemini`, `claude` | an AI model of that provider | an API key and internet |
| `custom` | another service that uses the OpenAI format, such as OpenRouter | its address in `config.json`, and a key if it wants one |
| `ollama` | an AI model on your computer | [Ollama](https://ollama.com/download) and one model |

### With an API key

Set the variable below before you start the program. If it is empty, you are asked for the key when you choose the mode, and your typing shows as asterisks. The key is only kept in memory and is gone when the program ends.

| Mode | Variable | Default model |
|---|---|---|
| `openai` | `OPENAI_API_KEY` | `gpt-6.3-astra` |
| `gemini` | `GEMINI_API_KEY` | `gemini-flash-latest` |
| `claude` | `ANTHROPIC_API_KEY` | `claude-opus-5-6` |
| `custom` | `MPA_API_KEY` | your choice |

On Windows it is better to leave the variable empty and type the key when you are asked for it, because the report that Windows writes when a program crashes can contain the variables.

The provider bills you for the use of its API. Every request carries the whole database structure, so a database with hundreds of tables costs more.

### With Ollama

Install Ollama, download a model, then type `:mode ollama` on the `~>` line.

```bash
ollama pull qwen2.5-coder:3b
```

### How SQL from an AI model is checked

SQL from an AI model is typed only after it passes a check. It must be a single `SELECT` that uses existing tables and columns and functions from a safe list. The check cannot tell whether the model understood you, so read the SQL before you press Enter.

## `~>` show me some requests

These examples use a database with the tables `produk` (products), `pelanggan` (customers) and `pesanan` (orders). In `nlp` mode, both sentences in a row give the same SQL.

| Request | The SQL that is typed |
|---|---|
| the 3 most expensive products with stock below 20<br>*3 produk termahal yang stoknya di bawah 20* | `SELECT * FROM produk WHERE stok < 20 ORDER BY harga DESC LIMIT 3;` |
| how many orders this month<br>*berapa jumlah pesanan bulan ini* | `SELECT COUNT(*) FROM pesanan WHERE tanggal >= '2026-12-01' AND tanggal < '2027-01-01';` |
| total orders per month<br>*total pesanan per bulan* | `SELECT DATE_FORMAT(tanggal, '%Y-%m') AS month, SUM(total) FROM pesanan GROUP BY DATE_FORMAT(tanggal, '%Y-%m');` |
| products whose stock is below the minimum stock<br>*produk yang stoknya di bawah stok minimum* | `SELECT * FROM produk WHERE stok < stok_minimum;` |
| products priced above average<br>*produk yang harganya di atas rata-rata* | `SELECT * FROM produk WHERE harga > (SELECT AVG(harga) FROM produk);` |
| cities with more than 1 customer<br>*kota yang pelanggannya lebih dari 1* | `SELECT kota, COUNT(*) FROM pelanggan GROUP BY kota HAVING COUNT(*) > 1;` |
| customers who never ordered<br>*pelanggan yang belum pernah pesan* | `SELECT * FROM pelanggan WHERE NOT EXISTS (SELECT 1 FROM pesanan WHERE pesanan.id_pelanggan = pelanggan.id_pelanggan);` |

If a word is unknown or can mean more than one thing, `nlp` mode asks or refuses. Sometimes a line that starts with `Note:` follows the SQL and tells you how a word was read. For example, `total orders` is read as the sum of the column `total`.

## `~>` what leaves my computer?

| Mode | What is sent | Who receives it |
|---|---|---|
| `nlp` | nothing | nobody |
| `ollama` | the request, the database structure and the last SQL | Ollama on your computer |
| `openai`, `gemini`, `claude`, `custom` | the request, the database structure and the last SQL | the provider you chose |

The database structure is the names of the database, its tables and columns, their types and relations, and the values that an `ENUM` column allows. The assistant never sends table rows, query results or passwords. Values that you write in a request yourself, such as a person's name, are sent with it.

Ollama models with names that end in `cloud` run on the servers of ollama.com. If you choose one, the assistant tells you before it sends the first request.

## `~>` what can it not do yet?

- The Windows version was only tested on Windows 11 Pro 26H2 with the MySQL 8.0.46 client and server. The MariaDB client, which is also the one in XAMPP, was never tried, and neither were Windows 10 and the terminal of VS Code.
- On Windows, the command history of `mysql` is empty each time the program starts.
- The Linux version was only tested on Debian 13 with the MySQL 8.4.13 client and server. A real MariaDB was never tried.
- Real answers from OpenAI, Gemini, Claude and Ollama were never tested, because the tests use a fake server. The real addresses of the first three were contacted with a fake key, and their refusals were read correctly.
- `nlp` mode has a fixed grammar and cannot read every sentence. Examples are `latest order of each customer`, `second highest salary` and `best selling products`.

## `~>` how well is it tested?

The Linux version passes 2,032 automated tests, and the Windows version passes 2,295. About 1,900 of these are the same, because both use one language engine and one SQL check. Some of them run the real `mysql` client in a pseudo-terminal and read the server's log to make sure that no SQL ran before Enter was pressed.

`nlp` mode was measured three times with Indonesian and English sentences that were written before the engine saw them. Only the first try counts. After that, the sentences that failed were used to improve the engine.

| Set of sentences | Understood | Refused | Wrong meaning, no warning |
|---|---|---|---|
| first, 61 sentences | 59 | 1 | 1 |
| second, 71 sentences | 52 | 14 | 5 |
| third, 74 sentences | 61 | 13 | 0 |

For comparison, version 0.1 understood only 8 sentences of the first set. The developer wrote all of these sentences, so results in real use can differ. Six sentences got the wrong meaning without a warning, so do read the SQL before you press Enter. The [test report](MySQLPromptAssistant-Linux/docs/TEST_REPORT.md) has the details, and there is [another one for Windows](MySQLPromptAssistant-Windows/docs/TEST_REPORT.md).

## `~>` what is in this repository?

| File | Contents |
|---|---|
| [MySQLPromptAssistant-Linux](MySQLPromptAssistant-Linux) | source code, tests, scripts and documentation of the Linux version |
| [MySQLPromptAssistant-Windows](MySQLPromptAssistant-Windows) | the terminal part for Windows, with its tests, scripts and documentation. It takes the language engine from the Linux folder |
| [ARCHITECTURE.md](MySQLPromptAssistant-Linux/docs/ARCHITECTURE.md) | the design, with the reasons and measurements behind it |
| [TROUBLESHOOTING.md](MySQLPromptAssistant-Linux/docs/TROUBLESHOOTING.md) | what each message means and what to do about it |

## `~>` may I use it?

Yes, under the [MIT license](LICENSE). Third-party components keep their own licenses, listed in [THIRD-PARTY-NOTICES.txt](MySQLPromptAssistant-Linux/THIRD-PARTY-NOTICES.txt).

MySQL is a trademark of Oracle. This project is not affiliated with Oracle, OpenAI, Google, Anthropic or Ollama.
