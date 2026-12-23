# Claude Code Implementation Prompt — MySQL Prompt Assistant (Debian Linux)

> **Platform target:** Debian Linux x64, terminal-first.  
> **Implementation order:** Linux only. Do not implement Windows in this project.  
> **Product:** an offline, rule-based natural-language-to-SQL companion for the original MySQL/MariaDB CLI.

---

## 0. Role, working method, and non-negotiable constraints

Act as a senior Linux systems engineer, .NET engineer, database engineer, terminal/PTY engineer, and language-processing engineer.

Use these Claude Code skills as part of the workflow:

1. `/scientific-critical-thinking` — inspect assumptions, identify failure modes, evaluate trade-offs, and verify technical claims.
2. `/brainstorm` — explore viable architectures before selecting the simplest reliable design.
3. `/ponytail` — implement the agreed design, maintain project structure, and write production-quality code.

If a slash command is not installed or cannot be invoked in the current Claude Code environment, do not stop. Apply the corresponding working method explicitly and continue. Do not claim that a skill ran if it did not.

### Product goal

Build **MySQL Prompt Assistant**, a portable Debian application that lets a user describe a query in Indonesian or simple English. A deterministic, rule-based engine interprets the request, inspects the selected database schema, builds SQL, and inserts the generated SQL into the input buffer of the **real, unmodified MySQL or MariaDB command-line client**.

The product must:

- Work offline after build and dependency restoration.
- Require no Ollama, LLM, AI API, API key, cloud service, or internet at runtime.
- Use no trained model and no GPU.
- Keep the original `mysql`/`mariadb` client responsible for SQL execution and result display.
- Never modify, patch, replace, or inject code into MySQL/MariaDB binaries or server files.
- Never automatically execute generated SQL. The user must press Enter themselves.
- Be launchable from a USB drive on a compatible Debian x64 computer, subject to normal OS libraries and the presence of a MySQL/MariaDB CLI client.
- Produce a separate Linux source/release ZIP. Do not implement Windows here.

**Important UX clarification:** the assistant is a terminal host/launcher. It starts the genuine MySQL CLI as a child process inside a PTY. It does not attach itself to an already-running unrelated `mysql` process. The visible MySQL prompt and result output should remain as close as technically possible to the standard client experience.

### Safety and honesty

- Never claim a terminal feature works unless it has been tested on Debian.
- Do not fake PTY behavior with a pipe-only process launch.
- Do not use `xdotool` or desktop-global keyboard injection as the core mechanism. The application must work in a normal terminal and must not depend on X11 or Wayland.
- Do not overwrite a non-empty or uncertain MySQL input buffer.
- If prompt detection or input-buffer state is uncertain, refuse insertion and explain how to return to a clean primary prompt.
- Do not silently guess missing schema names, columns, relationships, or user intent.
- Do not put passwords in command-line arguments, logs, config files, crash reports, or ZIP packages.

---

## 1. Inspect the development environment first

Before creating or modifying files:

1. Inspect the current directory and report existing files. Do not overwrite unrelated work.
2. Identify Debian version, CPU architecture, libc/glibc version, available terminal environment, and whether the session is interactive.
3. Inspect installed .NET SDKs/runtimes and C/C compiler availability.
4. Check whether `mysql`, `mariadb`, or both clients are installed. Record their versions if available.
5. Check availability of `pkg-config`, `gcc`/`clang`, `make`, and required system headers.
6. Identify whether the user is running inside a terminal emulator, SSH, tmux, screen, or another multiplexed terminal. PTY and signal handling must account for this where possible.
7. State any environment limitation before relying on it.

Prefer **.NET 10 LTS** for the managed application if a suitable SDK can be installed or is already available. Check the current official .NET support policy rather than choosing an unsupported framework. If .NET 10 is unavailable, explain the blocker and choose a currently supported LTS version only after checking its support status. Do not target an end-of-support framework merely because it is already installed.

Reference: <https://dotnet.microsoft.com/en-us/platform/support/policy>

Do not install packages or change system-wide configuration without explaining why and obtaining confirmation where elevated privileges or system modification would be required. Prefer user-space development dependencies.

---

## 2. Architecture and repository structure

Create a clean, independently buildable Linux project. Keep database, NLP, SQL AST, terminal host, and CLI responsibilities separate.

Suggested structure (adjust only when there is a documented technical reason):

```text
MySQLPromptAssistant-Linux/
├── src/
│   ├── MySQLPromptAssistant.Core/
│   │   ├── Normalization/
│   │   ├── Tokenization/
│   │   ├── Vocabulary/
│   │   ├── IntentRecognition/
│   │   ├── EntityRecognition/
│   │   ├── Grammar/
│   │   ├── SqlAst/
│   │   ├── SqlBuilder/
│   │   ├── QueryContext/
│   │   └── Validation/
│   ├── MySQLPromptAssistant.Database/
│   │   ├── Connection/
│   │   ├── Metadata/
│   │   ├── SchemaModels/
│   │   └── RelationshipResolver/
│   ├── MySQLPromptAssistant.LinuxTerminal/
│   │   ├── PtyHost/
│   │   ├── TerminalInput/
│   │   ├── TerminalOutput/
│   │   ├── PromptDetection/
│   │   └── TerminalState/
│   └── MySQLPromptAssistant.Cli/
│       ├── Commands/
│       ├── Configuration/
│       ├── PromptUi/
│       └── Program.cs
├── native/
│   └── pty-host/
├── tests/
│   ├── Core.Tests/
│   ├── Database.Tests/
│   └── Terminal.Integration.Tests/
├── fixtures/
│   ├── schemas/
│   └── natural-language-cases.json
├── scripts/
│   ├── test-linux.sh
│   ├── build-linux.sh
│   └── package-linux.sh
├── docs/
│   ├── ARCHITECTURE.md
│   ├── INSTALL_LINUX.md
│   ├── USER_GUIDE.md
│   ├── TROUBLESHOOTING.md
│   └── TEST_REPORT.md
├── artifacts/
├── README.md
└── MySQLPromptAssistant.sln
```

The Linux project must not contain an unimplemented Windows platform adapter. Keep interfaces clean enough that a separate Windows project can later implement equivalent behavior, but do not create speculative Windows code here.

---

## 3. Runtime and dependency choices

Use:

- C# / .NET 10 LTS (or a currently supported LTS after environment verification).
- `MySqlConnector` for a separate metadata connection to MySQL/MariaDB.
- xUnit for unit and integration tests.
- A deterministic tokenizer, grammar, and SQL AST implemented in project code.
- Linux PTY facilities for the terminal host.

Do not use:

- LLMs, machine-learning models, Ollama, Python, Node.js, Electron, browser UI, or cloud APIs at runtime.
- A database migration or ORM that modifies the user's schema.
- `xdotool` as the primary terminal integration.
- A pipe-only `ProcessStartInfo` solution pretending to be a terminal.

NuGet restore may require internet during development, but after dependencies are restored the build/test workflow and published application must not make network calls other than the explicitly requested local database connection. Do not add telemetry or update checks.

Official references:

- .NET single-file deployment: <https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/>
- MySqlConnector: <https://mysqlconnector.net/>
- MySQL INFORMATION_SCHEMA: <https://dev.mysql.com/doc/refman/8.0/en/information-schema.html>
- Linux PTY overview: <https://man7.org/linux/man-pages/man7/pty.7.html>
- `openpty` / `forkpty`: <https://man7.org/linux/man-pages/man3/openpty.3.html>

---

## 4. Deterministic Indonesian natural-language-to-SQL engine

This is the core feature. Implement a structured parsing pipeline, not a pile of unrelated regular-expression substitutions.

Required pipeline:

1. Normalize whitespace, punctuation, casing, and common spelling variants without damaging quoted values or identifiers.
2. Tokenize words, numbers, quoted literals, comparison phrases, and punctuation.
3. Match synonyms from an editable vocabulary file or strongly typed dictionary.
4. Detect intent (SELECT, aggregation, filter, sort, grouping, join, limit, query continuation, clarification request).
5. Resolve table and column entities against the currently loaded schema.
6. Parse phrases into a typed intermediate representation / SQL AST.
7. Validate the AST against the schema and supported grammar.
8. Serialize consistently formatted SQL.
9. Return a confidence/diagnostic result. Do not silently generate SQL if required information is ambiguous.

### 4.1 Indonesian vocabulary examples

Support a configurable synonym dictionary. Start with (and expand through tests):

| Natural wording | Meaning |
|---|---|
| tampilkan, lihat, perlihatkan, cari, ambil, tunjukkan | SELECT intent |
| semua data, seluruh data | `*` |
| lebih dari, di atas, melebihi | `>` |
| kurang dari, di bawah | `<` |
| minimal, paling sedikit, setidaknya | `>=` |
| maksimal, paling banyak, paling tinggi sampai | interpret by context; `<=` only when clearly a bound |
| sama dengan, bernilai | `=` |
| tidak sama dengan, bukan | `!=` where unambiguous |
| rata-rata | `AVG()` |
| jumlah total, total nilai | `SUM()` |
| banyak data, jumlah pegawai, hitung jumlah | `COUNT()`; distinguish count intent from SUM |
| nilai tertinggi, paling besar | `MAX()` or descending sort depending on sentence |
| nilai terendah, paling kecil | `MIN()` or ascending sort depending on sentence |
| berdasarkan, per kelompok, kelompokkan | `GROUP BY` intent |
| urutkan, susun | `ORDER BY` intent |
| terbesar ke terkecil, tertinggi ke terendah | `DESC` |
| terkecil ke terbesar, terendah ke tertinggi | `ASC` |
| mengandung, berisi teks | `LIKE` intent |
| diawali dengan | `LIKE 'value%'` |
| diakhiri dengan | `LIKE '%value'` |
| antara X dan Y | `BETWEEN` |
| tidak kosong, memiliki nilai | `IS NOT NULL` |
| kosong, belum diisi | `IS NULL` only when context clearly means SQL NULL |
| batasi, tampilkan sebanyak | `LIMIT` |

Support common English SQL phrases as a convenience, but Indonesian is the primary language.

Do not map a word mechanically when it is ambiguous. For example, “jumlah pegawai” may mean `COUNT(*)`, while “jumlah seluruh gaji” means `SUM(gaji)`. Use grammar and referenced schema to distinguish them.

### 4.2 Version-one SQL coverage

Implement and test:

- `SELECT`, `SELECT *`, multiple columns, aliases, `DISTINCT`.
- `WHERE` with `=`, `!=`, `<>`, `>`, `>=`, `<`, `<=`.
- Conditions with `AND` / `OR` and explicit grouping parentheses.
- `LIKE`, `BETWEEN`, `IN`, `IS NULL`, `IS NOT NULL`.
- `COUNT`, `SUM`, `AVG`, `MIN`, `MAX`.
- `GROUP BY`, `HAVING`.
- `ORDER BY`, `ASC`, `DESC`.
- `LIMIT`.
- `INNER JOIN`, `LEFT JOIN`, `RIGHT JOIN` when a real relationship can be resolved.

Treat subqueries, UNION, window functions, stored procedures, DDL, UPDATE, DELETE, DROP, ALTER, TRUNCATE, and transactions as unsupported in version one. Explain the limitation instead of hallucinating a query.

### 4.3 SQL AST and serialization

Represent query parts as typed nodes, for example:

- SelectQuery
- SelectItem
- TableReference
- JoinClause
- ComparisonExpression
- LogicalExpression
- LikeExpression
- BetweenExpression
- InExpression
- NullCheckExpression
- AggregateExpression
- GroupByClause
- HavingClause
- OrderByItem
- LimitClause

The serializer must:

- Use stable, readable multiline formatting.
- Quote identifiers with backticks when required.
- Preserve string literals as values and escape them safely.
- Avoid interpolating untrusted prompt text as raw SQL fragments.
- Emit a semicolon if useful for normal MySQL CLI editing, but do not send Enter afterward.

Do not attempt to parse arbitrary manually typed SQL into a full AST in version one. The continuation feature may modify ASTs created by the assistant. If the user manually edits the inserted SQL, mark the saved context as potentially stale and require a reset/rebuild rather than silently modifying an outdated AST.

---

## 5. Schema inspection and database connection

Use `INFORMATION_SCHEMA` with a separate, read-only metadata connection. Inspect only metadata; never download table rows to “teach” the parser.

Load:

- schema/database name;
- base table and view names;
- column names and data types;
- nullability;
- primary key columns;
- foreign-key relationships and referenced columns;
- relevant uniqueness/constraint metadata when available.

Use read-only SELECT statements against metadata views. Do not issue DDL or DML. If the account cannot inspect metadata, explain which permission or information is missing; do not escalate privileges.

### Connection handling

- Support host, port, username, database/schema, socket where applicable, and TLS options where supported by MySqlConnector.
- Ask for the metadata password interactively using a masked input; do not place it in process arguments.
- Do not save plaintext credentials. Do not write them to JSON, logs, temp files, ZIPs, or crash dumps.
- Prefer prompting separately for the MySQL CLI password rather than passing a password in command arguments. If the user has a supported local login path or option file, allow it without reading secrets into diagnostic logs.
- Distinguish the metadata connection from the user's real MySQL CLI session. The application cannot magically read credentials or session state from a separately running `mysql` process.
- Require explicit schema selection at launch or through an assistant command. If the user executes `USE another_db` inside MySQL, do not assume the metadata schema changed. Provide a safe `:schema <name>` / refresh action, or detect a successful `USE` only when this can be done reliably.
- Cache schema metadata in memory for the current session. Provide an explicit refresh command.

Example metadata model:

```text
Database: perusahaan

Table: pegawai
  id_pegawai     INT PRIMARY KEY
  nama_pegawai   VARCHAR(120)
  kode_bagian    INT FOREIGN KEY -> bagian.kode_bagian
  gaji           DECIMAL(12,2)

Table: bagian
  kode_bagian    INT PRIMARY KEY
  nama_bagian    VARCHAR(100)
```

A request such as “tampilkan nama pegawai beserta nama bagiannya” may generate a JOIN only when the schema supplies a valid relationship. Never invent the join condition.

---

## 6. Query continuation and session context

Store the last assistant-generated query AST and a bounded in-memory history for the current process only.

Support follow-ups such as:

- “Tambahkan kondisi kode bagian lebih dari 2.”
- “Urutkan berdasarkan gaji tertinggi.”
- “Batasi menjadi 10 data.”
- “Tambahkan nama bagian.”
- “Hapus pengurutan tadi.”
- “Ganti kondisi menjadi gaji minimal 5 juta.”
- “Kembali ke query sebelumnya.”

Example progression:

```sql
SELECT *
FROM pegawai;
```

After “Tambahkan kondisi kode bagian lebih dari 2”:

```sql
SELECT *
FROM pegawai
WHERE kode_bagian > 2;
```

After “Urutkan berdasarkan gaji terbesar”:

```sql
SELECT *
FROM pegawai
WHERE kode_bagian > 2
ORDER BY gaji DESC;
```

After “Batasi 10 data”:

```sql
SELECT *
FROM pegawai
WHERE kode_bagian > 2
ORDER BY gaji DESC
LIMIT 10;
```

Do not append follow-up words as fragments. Parse them into AST mutations, then re-serialize the complete query. Ask for clarification when a follow-up could have multiple meanings.

Provide assistant-only commands such as:

- `:help`
- `:schema`
- `:schema refresh`
- `:schema <database_name>`
- `:explain`
- `:history`
- `:undo`
- `:reset`
- `:quit-assistant` (where appropriate)

Do not send these assistant commands to MySQL.

---

## 7. Linux terminal integration — mandatory PTY implementation

The application must host the original MySQL/MariaDB CLI in a real pseudo-terminal.

### 7.1 Do not use a fake terminal

A normal redirected `stdin`/`stdout` process is not sufficient. Interactive clients use terminal capabilities, line editing, terminal dimensions, signals, and TTY detection. A pipe-only launch is not acceptable.

Investigate an implementation that is safe with a multithreaded managed .NET process. Do not casually call `fork()` / `forkpty()` from a multithreaded .NET process and then run managed code in the child. A small native C PTY helper process is an acceptable design if it is safer and demonstrably works. Another proven PTY-host library is acceptable after inspecting its maintenance, licensing, and compatibility.

If using a native helper:

- Keep its source in `native/pty-host/`.
- Compile it for the target Debian architecture.
- Keep its IPC protocol narrow and documented.
- Handle stdin/stdout/stderr forwarding, resize events, process exit, and signals.
- Avoid shell-string concatenation; pass executable and arguments as an argument vector.
- Do not embed credentials in the helper command line.
- Package the helper and its license/notices with the Linux release ZIP.

Do not assume `script` from util-linux is sufficient until you prove that it supports the required bidirectional input interception and multiline insertion behavior. If used as a fallback, document its exact limitations and dependency.

### 7.2 Terminal behavior

- Run the genuine client executable (`mysql` or `mariadb`) as the PTY child.
- Preserve ANSI color and escape sequences.
- Preserve terminal size and respond to `SIGWINCH`.
- Forward ordinary keyboard input unchanged.
- Preserve Ctrl+C, Ctrl+D, Ctrl+L, arrow keys, backspace, and normal MySQL editing as far as possible.
- Restore terminal modes on normal exit, exception, signal, and child termination.
- Handle EOF and child exit without leaving the user's terminal in raw mode.
- Work in common Debian terminal emulators and document unsupported terminals.
- Do not depend on X11 or Wayland.
- Do not add an unrelated GUI window.

### 7.3 Assistant shortcut and safe activation

Default shortcut: `Ctrl+G`. Make it configurable if practical.

The shortcut must be intercepted by the terminal host, not sent to MySQL when activation is safe.

**Critical limitation:** a PTY wrapper cannot reliably inspect MySQL's internal readline buffer. Therefore implement conservative state tracking:

- Detect a recognized primary prompt (at minimum common `mysql> ` and `MariaDB [db]> ` variants; design the detector to be configurable).
- Track user keystrokes after the primary prompt.
- Only activate when the detector believes the client is at an empty primary prompt and the input line is known to be empty.
- If arrow/history editing, unknown escape sequences, multiline continuation (`->`), an unfinished statement, or any uncertain state is detected, refuse activation and display a short safe message. Do not clear or overwrite the client input.
- Do not change the original prompt merely to make detection easier.
- Do not assume every client uses its default prompt; allow a documented manual override or an explicit safe activation mode that still refuses uncertain input.

When invoked safely:

1. Temporarily take keyboard input for a small assistant prompt in the same terminal.
2. Keep the MySQL child alive.
3. Display a minimal prompt without clearing the user's entire terminal unnecessarily.
4. On Escape, cancel and return without sending anything to MySQL.
5. On successful generation, restore normal forwarding and insert the SQL bytes into the child PTY input.
6. Do not send a final newline/Enter. Do not execute.
7. Display a concise status only if it can be done without corrupting the MySQL prompt. The user should see the generated SQL in the actual MySQL input area.

If the host cannot safely distinguish an empty input buffer, prefer a conservative refusal or require the user to return to a clean prompt. Never sacrifice safety for a flashy interaction.

### 7.4 Launch UX

Provide a documented launch command similar to:

```bash
./mysql-assistant launch \
  --mysql-path /usr/bin/mysql \
  --db-host 127.0.0.1 \
  --db-port 3306 \
  --db-user myuser \
  --db-name perusahaan \
  --
```

Everything after `--` is passed as separate arguments to the real MySQL client. Implement argument parsing safely; do not concatenate a shell command string.

If no `--` arguments are supplied, build a safe default argument set from non-secret connection settings. Let the genuine MySQL client prompt for its own password. The metadata connection may prompt separately for its password. Do not pass passwords as command-line flags.

Support explicit `--mysql-path` / auto-discovery of `mysql` or `mariadb`. Print which client was selected before launch, but do not change its binary.

---

## 8. Validation and query safety

Before typing SQL:

1. Validate all table references against the selected schema.
2. Validate all column references and aliases.
3. Validate JOIN relationships.
4. Validate expression types and supported grammar.
5. Validate aggregation and grouping combinations.
6. Validate limit and numeric values.
7. Reject unsupported or ambiguous constructs.
8. Format the SQL deterministically.

Version one is SELECT-oriented. Do not generate `UPDATE`, `DELETE`, `DROP`, `ALTER`, `TRUNCATE`, or other destructive statements.

Do not run `EXPLAIN`, `SELECT`, `SHOW`, or other hidden SQL just to “test” a generated query. The only database queries automatically issued by the assistant should be documented, read-only metadata inspection queries against `INFORMATION_SCHEMA`.

**Never press Enter after insertion.** The user explicitly decides whether to execute.

---

## 9. Error assistance

Implement deterministic explanations for common errors, including:

- Unknown column.
- Table does not exist.
- Unknown database.
- Syntax error.
- Ambiguous column.
- Invalid alias.
- Incorrect grouping/aggregation.
- No database selected.
- Permission denied while reading metadata.

The error assistant may use the previous assistant-generated AST as context and suggest a corrected complete query. It must not silently replace the failed query or automatically execute a correction.

---

## 10. Configuration, privacy, and portability

- Store only non-secret preferences in a user configuration file.
- Resolve configuration paths using standard Linux user directories; do not assume the current working directory is writable.
- Do not save database passwords.
- Do not log prompts containing sensitive values unless explicit opt-in is added (default off).
- Do not include local config, database dumps, test credentials, temporary files, or logs in release archives.
- Do not require root for normal operation.
- Do not modify shell startup files or global environment variables.
- Do not install a system service.
- Do not change the user's MySQL installation.
- Do not require a running internet connection at application runtime.

Self-contained .NET single-file publishing is desirable for the managed executable. If the chosen PTY architecture requires a native helper, include that helper in the portable release ZIP and explain that the Linux distribution is a small bundle, not falsely described as one fully static binary. Document glibc and Debian compatibility requirements.

---

## 11. Tests and acceptance criteria

Create automated tests before declaring features complete.

### 11.1 NLP and SQL tests

Create at least 50 natural-language fixtures in Indonesian, plus a smaller English set. Test:

- simple `SELECT`;
- all columns;
- selecting multiple columns;
- table/column synonyms;
- equality and inequality;
- greater/less comparisons;
- AND / OR precedence;
- parentheses;
- LIKE, starts-with, ends-with;
- BETWEEN;
- IN;
- NULL checks;
- COUNT / SUM / AVG / MIN / MAX;
- GROUP BY and HAVING;
- ORDER BY ASC / DESC;
- LIMIT;
- INNER / LEFT / RIGHT JOIN from known foreign keys;
- query continuation and undo;
- ambiguity and unknown identifiers;
- invalid grammar and unsupported instructions;
- pluralization and punctuation variations;
- numeric values such as `5 juta` only if the conversion rules are explicit and tested.

Every fixture should assert both the expected AST/diagnostic and the serialized SQL. Do not accept tests that merely check that output contains `SELECT`.

### 11.2 Database tests

Use a disposable local MySQL/MariaDB test database or a container only when available. Never use a real user's database for destructive tests. Verify metadata reads and foreign-key discovery. If no server is available, mark integration tests as skipped with a precise reason; do not pretend they passed.

### 11.3 PTY integration tests

Test with a real MySQL/MariaDB CLI when installed:

- child process attaches to a TTY;
- standard prompt and output are visible;
- colors/ANSI output are preserved;
- ordinary keystrokes reach the child;
- Ctrl+C and Ctrl+D behavior are reasonable;
- resize events propagate;
- Ctrl+G opens the assistant only at a detected clean primary prompt;
- Ctrl+G is refused at multiline/unknown/non-empty input;
- generated SQL appears in the client's input buffer;
- generated SQL is not executed automatically;
- cancellation does not alter the MySQL input buffer;
- terminal modes restore after clean exit and abnormal termination.

Use a fake terminal child for deterministic tests, but also perform at least one real-client manual/integration test if the client is available. Never label a fake-child test as a real MySQL test.

### 11.4 Commands and build scripts

Provide working scripts:

```bash
./scripts/test-linux.sh
./scripts/build-linux.sh
./scripts/package-linux.sh
```

Use `set -euo pipefail`, helpful error messages, and no destructive cleanup outside the project build directories.

Run and record actual results for:

```bash
dotnet restore
dotnet build -c Release
dotnet test -c Release
```

Compile the native PTY helper with warnings enabled. Treat relevant warnings as defects; document any justified suppressions.

Build the Linux x64 self-contained application. If the current device architecture is not x64, still document the actual tested architecture and do not claim x64 runtime testing without an x64 target or suitable test environment.

---

## 12. ZIP packaging for manual GitHub upload

Create a clean release bundle with a version such as `0.1.0-alpha.1` (clearly mark it as pre-release/experimental until fully validated).

Produce at least:

```text
artifacts/
├── MySQLPromptAssistant-Linux-Debian-source.zip
└── MySQLPromptAssistant-Linux-Debian-portable.zip
```

- `source.zip`: source code, tests, build scripts, documentation, native PTY helper source, dependency/license notices, and build instructions.
- `portable.zip`: the published Linux executable, required PTY helper/runtime files, concise README, notices, and checksums. Include no secrets or local database data.

If the source and portable files are identical in practice, still keep the archive names/documentation unambiguous; do not create duplicate archives that add no value.

Packaging rules:

- Exclude `.git`, `.vs`, `.idea`, `bin/`, `obj/`, caches, temporary files, test results, logs, personal settings, passwords, and local databases.
- Include a `SHA256SUMS.txt` for release files.
- List the archive contents and exact sizes in the final report.
- Verify both ZIP files can be opened and contain the expected files.
- Do not upload, publish, push, create a GitHub release, or perform any remote Git operation.
- Do not create a GitHub repository.
- Do not commit automatically.
- Leave the ZIP files ready for the user to upload manually.

Do not invent an open-source license. If no license has been selected, leave a clear note in README that the license is not yet specified and ask the user before adding a license file.

---

## 13. Completion report

At the end, provide a factual report with:

1. Implemented features.
2. Actual project tree.
3. Debian version and architecture tested.
4. .NET SDK/runtime version used.
5. MySQL/MariaDB client and version tested, if any.
6. Exact `dotnet build` and `dotnet test` results.
7. PTY integration tests that passed, failed, or were skipped.
8. Known limitations and remaining manual checks.
9. Exact launch command and keyboard shortcut.
10. Exact paths and SHA-256 checksums of both ZIP archives.
11. Explicit confirmation that no Git push, GitHub upload, or automatic commit was performed.

Do not mark the project complete if the genuine MySQL CLI is not hosted in a real PTY, if generated SQL can be automatically executed, or if the terminal is left in a broken mode after exit. Report partial completion honestly and continue fixing issues when feasible.

**Final priority:** reliability, input safety, offline operation, and preserving the original MySQL CLI experience. Correctness is more important than the number of natural-language patterns supported.
