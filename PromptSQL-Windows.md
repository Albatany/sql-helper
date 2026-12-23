# Claude Code Implementation Prompt — MySQL Prompt Assistant (Windows)

> **Platform target:** Windows 10/11 x64, terminal-first.  
> **Scope:** Windows only. The Linux version is finished and stays in its own folder.  
> **Product:** a hidden assistant inside the original MySQL/MariaDB CLI. It turns Indonesian or English into SQL with a built-in language engine, with a hosted AI model, or with a local model in Ollama.  
> **How to use this file:** clone the repository on the Windows computer, start Claude Code in its root folder, and type: `Baca @PromptSQL-Windows.md sampai habis, lalu kerjakan.`

---

## 0. Role, working method, and non-negotiable constraints

Act as a senior Windows systems engineer, .NET engineer, database engineer, and ConPTY/terminal engineer.

You work on the user's own Windows computer, so you can measure what the author of this document could not. **This document was written on Debian. Nothing it says about Windows has been run on Windows.** A statement with a link comes from official documentation or from source code. A statement marked **[measure]** is an expectation. When a measurement contradicts this document, trust the measurement, write both down, and go on.

### Skills

Use these Claude Code skills as part of the workflow:

1. `/scientific-critical-thinking:scientific-critical-thinking` to inspect assumptions, identify failure modes, and verify technical claims.
2. `/superpowers:brainstorming` to compare designs for the terminal part (section 7). The rest is already decided.
3. `/ponytail:ponytail` to implement the smallest design that meets the contract below.
4. `/superpowers:test-driven-development` for every rule that protects the user's input line.

If a skill is not installed or cannot be invoked, do not stop. Apply the working method and continue. Do not claim that a skill ran if it did not.

A skill may tell you to wait for the approval of a design. The user gives that approval with this document: present a short plan, then implement, test, build, and package. Do not stop after planning.

### Start from what exists

`MySQLPromptAssistant-Linux/` holds a finished and tested version, 0.2.0-alpha.1. Read these files before you plan:

1. `README.en.md`: what the product is.
2. `MySQLPromptAssistant-Linux/docs/USER_GUIDE.md`: the behavior users expect.
3. `MySQLPromptAssistant-Linux/docs/ARCHITECTURE.md`: the decisions, and the measurements behind them.
4. `MySQLPromptAssistant-Linux/src/MySQLPromptAssistant.PromptUi/`: the assistant itself, with its commands, modes, keys, and messages.
5. `TerminalHost.cs` and `PromptDetection/PromptDetector.cs` in `MySQLPromptAssistant-Linux/src/MySQLPromptAssistant.LinuxTerminal/`: the order of the safety checks.

If that folder is missing, you are not in the repository. Ask the user where the clone is. Do not rebuild the engine from this text.

### The contract: fixed

1. The genuine, unmodified `mysql.exe` or `mariadb.exe` runs, executes SQL, and shows results. Nothing is patched, replaced, or injected.
2. SQL is typed into the client's own input line **without Enter**. Only the user presses Enter.
3. SQL is typed only at an empty primary prompt. Check this when the assistant opens and again right before typing. In any doubt, refuse with one short line and change nothing.
4. Until the shortcut is pressed, the session looks and behaves like plain `mysql.exe`: no banner, no color, no changed prompt, no lost key. The commands exist only inside the assistant, so they never disturb anyone.
5. There are three kinds of modes: `nlp` (built in, offline, the default), hosted AI with an API key (`openai`, `gemini`, `claude`, `custom`), and local AI (`ollama`). An AI model is asked only after the user has chosen it. The program never changes the mode or the model by itself.
6. SQL written by an AI model passes `SqlGuard`, and only the text that the guard rebuilds is typed.
7. Passwords and API keys never appear in arguments, logs, config files, temporary files, crash reports, test reports, or ZIP packages. They are typed masked and stay in memory.
8. Engine, commands, messages, and config fields are the same as on Linux, except where this document names a difference.
9. Tests never connect to, stop, or change a database server that you did not start for the test.
10. No commit, push, upload, or release. No administrator rights, no system-wide settings, and no protection switched off.

### Yours to decide

Everything else, in particular: how the assistant is drawn, how the state of the input line is found, whether a helper process is used, the ConPTY that ships with Windows or the NuGet package, the native declarations, projects and names inside the new folder, the test harness, where clients are searched, and the order of work. If you find a better way than this document describes, take it as long as the contract holds, and record the reason in `docs/ARCHITECTURE.md`.

### Working with the user

- Talk to the user in Indonesian, in short sentences. Code, comments, and the documents in the Windows folder are in English, like the Linux version. The root `README.md` is Indonesian and `README.en.md` is English.
- Ask before installing anything, and give the exact command, for example `winget install Microsoft.DotNet.SDK.10`.
- The user pushes to GitHub personally.
- Never claim that a terminal feature works unless it has been tested on Windows. Never label a test with a fake client or a fake AI server as a test of the real one.

---

## 1. Inspect the Windows development environment first

Before creating or modifying files:

1. Make sure that you run on Windows itself. Inside WSL you would build and test for Linux: stop, and ask the user to start Claude Code on Windows. Then run `git status` and list the files that exist. Do not overwrite unrelated work. If the folder is synchronized by OneDrive, tell the user: builds there can fail on locked files.
2. Identify Windows edition, version, build number, architecture, and the terminals that are available (Windows Terminal, classic Console Host, VS Code terminal).
3. Check the installed .NET SDKs. The Linux version targets .NET 10 LTS.
4. Find `mysql.exe`, `mariadb.exe`, `mysqld.exe`, and `mariadbd.exe`, with their versions. Usual places besides `PATH`: `C:\Program Files\MySQL\`, `C:\Program Files\MariaDB *\`, `C:\xampp\mysql\bin\`, `C:\laragon\bin\mysql\`, `C:\wamp64\bin\mysql\`.
5. Check whether a server listens on port 3306. It belongs to the user: never use it for tests.
6. Check whether Ollama is installed (`ollama --version`) and whether `OPENAI_API_KEY`, `GEMINI_API_KEY`, `ANTHROPIC_API_KEY`, `MPA_API_KEY`, or `OLLAMA_HOST` are set. Report only whether they are set. Never print a value.
7. Check Smart App Control, Defender, execution policy, and standard-user restrictions. Smart App Control treats an unsigned program as untrusted, and there is no exception for a single program ([Microsoft](https://support.microsoft.com/en-us/topic/what-is-smart-app-control-285ea03d-fa88-4d56-882e-6698afdb7003)). If it is on, tell the user before you build. Do not switch it off.

What the documentation said on 2026-12-23, to be checked again:

- .NET 10 supports Windows 11 24H2, 25H2, and 26H1 (23H2 only as Enterprise and Education), and Windows 10 only in its Enterprise and LTSC editions: <https://learn.microsoft.com/en-us/dotnet/core/install/windows>
- ConPTY exists from Windows 10 1809, build 17763: <https://learn.microsoft.com/en-us/windows/console/createpseudoconsole>

Clearly distinguish "may run" from "supported and tested". Do not disable Defender, bypass SmartScreen, change the execution policy globally, or request administrator privileges merely to make the application run. Report restrictions instead.

---

## 2. Architecture and repository structure

There is one engine for both systems. Reference it; do not copy it.

| In `MySQLPromptAssistant-Linux/` | On Windows |
|---|---|
| `src/`: `Core`, `Database`, `Ai`, `PromptUi` | Use by project reference. They contain nothing that is bound to Linux. |
| `fixtures/` | Use as they are. |
| `tests/Core.Tests`, `tests/Ai.Tests` | Run them on Windows as they are. They show that both versions understand the same sentences. |
| `tests/Shared/FakeAiServer.cs` | Link the file. |
| `tests/Terminal.Integration.Tests` | The list of behavior to prove. Write Windows counterparts. |
| `src/MySQLPromptAssistant.Cli` | Write a Windows counterpart with the same option names, config fields, and rules. |
| `src/MySQLPromptAssistant.LinuxTerminal`, `native/pty-host` | Read them for the rules. Do not port them line by line; section 7.1 says why. |

Suggested structure (adjust it when there is a reason, and document the reason):

```text
MySQLPromptAssistant-Windows/
├── src/
│   ├── MySQLPromptAssistant.WindowsTerminal/
│   │   ├── ConPtyHost/
│   │   ├── NativeMethods/
│   │   ├── TerminalInput/
│   │   ├── TerminalOutput/
│   │   ├── PromptDetection/
│   │   └── TerminalState/
│   └── MySQLPromptAssistant.WindowsCli/
│       ├── Commands/
│       ├── Configuration/
│       └── Program.cs
├── tests/
│   ├── Database.Tests/
│   └── Terminal.Integration.Tests/
├── scripts/
│   ├── test-windows.ps1
│   ├── build-windows.ps1
│   └── package-windows.ps1
├── docs/
│   ├── ARCHITECTURE.md
│   ├── INSTALL_WINDOWS.md
│   ├── USER_GUIDE.md
│   ├── TROUBLESHOOTING.md
│   └── TEST_REPORT.md
├── artifacts/                  (ignored by Git)
├── Directory.Build.props
├── global.json
├── README.md
└── MySQLPromptAssistant-Windows.sln
```

Known traps:

- Do not build the Linux solution on Windows. Its `Cli` project compiles a C program with `make`. Add the shared projects and the two shared test projects to the Windows solution instead.
- `dotnet test` needs the runner setting in `global.json`, and it only finds that file from inside the folder. Copy the setting into the new folder.
- Warnings are errors in the shared projects.
- `.gitattributes` keeps LF line endings on Windows too. The tests compare texts from the sources, so do not change this.
- Write PowerShell scripts in plain ASCII. Windows PowerShell 5.1 reads a file without a byte order mark in the local code page.

If the shared code needs a change, make it with a test, keep it free of Windows-only code paths where possible, and run `Core.Tests` and `Ai.Tests` again. You cannot run the Linux terminal tests on Windows, so list every changed shared file in the report and tell the user to run the tests on Debian. One change is already known: `AiClient.Unreachable` in the `Ai` project looks for a file named `ollama` in `PATH`; on Windows it is `ollama.exe`.

Suggested order of work:

1. Build the shared projects and run `Core.Tests` (1,814 tests) and `Ai.Tests` (67 tests) on Windows.
2. Measure the questions in section 7 with small throwaway programs.
3. Decide the terminal design, and write it down with the measurements.
4. Build the terminal host test-first, then the launcher, the packages, and the documents.

---

## 3. Runtime and dependency choices

Use:

- C# / .NET 10 LTS.
- `MySqlConnector` for the separate metadata connection (already in `Database`).
- xUnit for unit and integration tests, in the version that the Linux tests use.
- The native Windows ConPTY APIs for terminal hosting. `Microsoft.Windows.Console.ConPTY` from NuGet is an option if the version inside Windows proves insufficient (section 7.2).

Do not use:

- An SDK of an AI provider. `Ai` speaks HTTP to all of them, with tests.
- Python, Node.js, Electron, or a browser UI at runtime.
- A database migration or ORM that modifies the user's schema.
- `SendInput`, a global keyboard hook, or code injection. Besides the technical reasons, security software treats such programs as keyloggers.
- A pipe-only `ProcessStartInfo` solution pretending to be a terminal.

NuGet restore may require internet during development. At runtime the program connects only to the database server that the user names and, in an AI mode that the user has chosen, to that service. Do not add telemetry or update checks.

Official references:

- .NET single-file deployment: <https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/>
- MySqlConnector: <https://mysqlconnector.net/>
- MySQL INFORMATION_SCHEMA: <https://dev.mysql.com/doc/refman/8.4/en/information-schema.html>
- Windows ConPTY: <https://learn.microsoft.com/en-us/windows/console/pseudoconsoles>
- Creating a pseudoconsole session: <https://learn.microsoft.com/en-us/windows/console/creating-a-pseudoconsole-session>

---

## 4. The three kinds of modes

All of this exists in `Core`, `Ai`, and `PromptUi`. The work on Windows is to host it, and to prove that it behaves the same.

### 4.1 `nlp`: the built-in language engine

A deterministic pipeline (normalize, tokenize, recognize intent and schema names, parse into a typed AST, validate, serialize) for Indonesian and English with equal rank. It works offline, uses no trained model, adds a note when it had to interpret something, and refuses instead of guessing. It covers `SELECT` with conditions, aggregation, grouping, sorting, limits, `DISTINCT`, and joins along real foreign keys, plus follow-up requests such as "urutkan dari gaji tertinggi" or "only the ones in Jakarta".

`fixtures/natural-language-cases.json` holds 1,536 sentences: 1,380 with the exact SQL that must come out and 156 that must be refused. If a sentence fails on Windows, look for a difference in the platform first (culture, line endings, file encoding, date). Never adapt an expected result to make a test pass.

### 4.2 Hosted AI with an API key

| Mode | Key variable | Default model |
|---|---|---|
| `openai` | `OPENAI_API_KEY` | `gpt-6.3-astra` |
| `gemini` | `GEMINI_API_KEY` | `gemini-flash-latest` |
| `claude` | `ANTHROPIC_API_KEY` | `claude-opus-5-6` |
| `custom` | `MPA_API_KEY` | none; any service in the OpenAI format, set with `customUrl` |

- The model receives the request, the names and types of tables and columns, and the last SQL. It never receives table rows or passwords. The assistant says this when the mode is switched on.
- A missing key is asked for with masked input and kept in memory. The program never writes it anywhere.
- PowerShell keeps typed commands in a history file. Its filter for secrets looks for `password`, `asplaintext`, `token`, `apikey`, and `secret` ([about_PSReadLine](https://learn.microsoft.com/en-us/powershell/module/psreadline/about/about_psreadline)), so a line that sets `GEMINI_API_KEY` can stay in that file **[measure]**. Recommend the masked question of the program in the Windows documents, and explain a safe way to set the variable. Do not recommend `setx`, which stores the key in the registry.

### 4.3 Local AI with Ollama

- Ollama must be installed. It runs without administrator rights, is added to the user's `PATH`, and serves `http://localhost:11434` ([Ollama on Windows](https://docs.ollama.com/windows)). The mode respects `OLLAMA_HOST`.
- If Ollama is missing, not running, or has no model, the assistant says what to do and the mode stays as it was. The program never installs Ollama and never downloads a model.
- Ollama also offers models that run on its servers. For those the assistant says that the request leaves the computer. Keep that text.

### 4.4 What SQL can be typed

- `nlp` builds only the statements of its own AST.
- An AI model may use more: subqueries, `WITH`, `UNION`, and window functions. `Core/Validation/SqlGuard.cs` accepts one read-only `SELECT` or `WITH`, up to 4,000 characters, with known tables and columns and a list of allowed functions. It refuses everything else and rebuilds the text that is typed. `fixtures/sql-guard-cases.json` holds 83 accepted and 132 refused statements.
- No mode ever types `INSERT`, `UPDATE`, `DELETE`, `DROP`, `ALTER`, `TRUNCATE`, or another statement that changes data.

---

## 5. Schema inspection and database connection

`Database/Metadata/SchemaLoader` reads tables, views, columns, types, keys, and relationships from `INFORMATION_SCHEMA` through its own connection, with read-only `SELECT` statements. It never reads table rows. Keep it that way.

On Windows:

- TCP is enough for this version: `--db-host`, `--db-port`, `--db-user`, `--db-name`, `--tls-mode`, `--tls-ca`. Leave out `--db-socket`. MySqlConnector can use a named pipe with `ConnectionProtocol=Pipe`, but not shared memory ([options](https://mysqlconnector.net/connection-options/)); add named pipes only if the user asks for them.
- Ask for the metadata password with masked input. The real client asks for its own password. The two connections stay separate.
- Do not save credentials. If the user passes an option file or a login path to the client after `--`, never read it.
- If the user runs `USE another_db` in the client, the assistant keeps its schema and says so when it opens. `:schema <name>` changes it.
- If the account cannot read metadata, explain which permission is missing. Do not escalate privileges.

---

## 6. Query continuation and assistant commands

The session, the history of at most 20 queries, and all commands are implemented in `Core` and `PromptUi`. They live in memory and end with the program. All of these must work inside the assistant, and none of them may ever reach MySQL:

| Command | Effect |
|---|---|
| `:mode`, `:mode NAME [MODEL]` | show or change the mode |
| `:model [NAME]` | show or change the AI model |
| `:schema`, `:schema refresh`, `:schema DATABASE` | show, reload, or change the schema |
| `:explain` | explain the last query |
| `:history`, `:undo`, `:reset` | the queries of this session |
| `:error` | explain the last error from MySQL |
| `:help`, `:quit-assistant` | help; back to MySQL |

If the user edits SQL that the assistant typed, tell the assistant with `InsertedSqlEdited()`. It then stops building on a query that no longer matches.

---

## 7. Windows terminal integration: ConPTY

The program is a launcher: it starts the genuine client as a child process in a Windows pseudoconsole. It does not attach itself to a `mysql.exe` that is already running, and a redirected `stdin`/`stdout` process is not a substitute. This is the part where Windows differs from Linux and where most of the work is.

### 7.1 Why the Linux code cannot be ported line by line

| On Linux | On Windows | Consequence |
|---|---|---|
| The client moves the cursor relative to where it is, so the host can print its own lines in between. | A pseudoconsole is a console with its own screen buffer. It places the text of the input line with absolute cursor positions ([`readDataCooked.cpp`](https://github.com/microsoft/terminal/blob/main/src/host/readDataCooked.cpp), `_appendCUP`). | If the host prints lines on the main screen, the pseudoconsole does not know. The typed SQL can then appear on the wrong row. See 7.3. |
| The client edits its line itself. | `mysql.exe` calls `ReadConsoleW` in line mode; the **console** edits the line and keeps the history ([`my_conio.cc`](https://github.com/mysql/mysql-server/blob/8.4/mysys/my_conio.cc)). MariaDB does the same. | The input line can be read from the console itself. See 7.4. |
| Ctrl+C clears the input line. | MySQL 8.4 drops the line and prints a new prompt. MariaDB's client **quits** (`Ctrl-C -- exit!` in [`client/mysql.cc`](https://github.com/MariaDB/server/blob/10.11/client/mysql.cc)). Esc clears the line in the console's editor, for both. | Hints for the user must say Esc. Never recommend Ctrl+C for MariaDB. |
| Ctrl+G is the byte 0x07. | A pseudoconsole asks the terminal for [win32-input-mode](https://github.com/microsoft/terminal/blob/main/doc/specs/%234999%20-%20Improved%20keyboard%20handling%20in%20Conpty.md). Keys then arrive as `ESC [ Vk ; Sc ; Uc ; Kd ; Cs ; Rc _`, on press and on release. Ctrl+G is `ESC[71;34;7;1;8;1_`, or `Cs` 40 with NumLock. | Decode these sequences, or read `INPUT_RECORD`s with `ReadConsoleInputW`. |
| `SIGWINCH` reports a new window size. | There is no signal. `WINDOW_BUFFER_SIZE_EVENT` comes only through `ReadConsoleInput`. | Read events, or compare the size at intervals. |
| Pagers and editors take over the screen. | `pager` and `edit` work only on Unix ([manual](https://dev.mysql.com/doc/refman/8.4/en/mysql-commands.html)). `\!` can still start another program. | While another program uses the console, pass every key through. |

### 7.2 Facts about ConPTY to design for

- **Start.** Without flags, a pseudoconsole first clears the screen and moves the cursor to the top ([`VtIo.cpp`](https://github.com/microsoft/terminal/blob/main/src/host/VtIo.cpp)). Plain `mysql.exe` does not do that. `PSEUDOCONSOLE_INHERIT_CURSOR` avoids it, but then the host must answer the cursor query `ESC[6n` from another thread, or the program can hang ([documentation](https://learn.microsoft.com/en-us/windows/console/createpseudoconsole)).
- **Replies are not typing.** The pseudoconsole also sends `ESC[c`, `ESC[?1004h` (focus events), and `ESC[?9001h` (win32-input-mode). The replies of the terminal, focus events, and key releases come back through the keyboard input. Pass them on, but do not count them as text on the input line. Otherwise the assistant would never open.
- **End.** Switch `?1004` and `?9001` off and restore both console modes on every way out, including a crash and a closed window.
- **Redirected parent.** If the host's own output is redirected, as under any test runner, the client can write past the pseudoconsole. Set `STARTF_USESTDHANDLES` and leave the three handles null ([confirmed by a maintainer](https://github.com/microsoft/terminal/issues/11276)).
- **Threads.** Both channels need synchronous handles and a thread each, or they can deadlock. Close the client's ends of the pipes after `CreateProcess`.
- **Closing.** Before Windows 11 24H2, `ClosePseudoConsole` waits until the output has been read ([documentation](https://learn.microsoft.com/en-us/windows/console/closepseudoconsole)). Never call it on the thread that reads. Wait for the process handle to learn that the client has ended, then drain the output.
- **No survivors.** Put the client and any helper in a job object that ends them when the host dies.
- **Versions differ.** Windows Terminal 1.22 [rewrote ConPTY](https://devblogs.microsoft.com/commandline/windows-terminal-preview-1-22-release), while the ConPTY inside Windows changes only with Windows. The same action can give other bytes on another computer, so compare rendered screens, never bytes. If you ship the NuGet package, `conpty.dll` and `OpenConsole.exe` must come from the same package.
- **Limits.** One console line holds 24,530 characters in MySQL 8.4 and 65,534 in MariaDB 10.11. The limit of 4,000 characters in `SqlGuard` is below both.
- **Text.** The channels are UTF-8. For Unicode input the MySQL manual asks for `--default-character-set=utf8mb4` ([manual](https://dev.mysql.com/doc/refman/8.4/en/mysql-tips.html)). Test a literal with `é` and one with Chinese characters before you decide whether to pass this option **[measure]**.

### 7.3 Where the assistant is drawn

Decide after a measurement. Start with the first candidate:

1. **The alternate screen** (`ESC[?1049h` … `ESC[?1049l`) for the whole conversation. The main screen, its scrollback, and the cursor come back as the pseudoconsole left them. Hold back client output that arrives in the meantime and write it afterwards. Notes and the comment of a model disappear with this screen, so decide how the user reads them before the SQL is typed.
2. **Lines on the main screen**, as on Linux, with a repaint or translated positions. This must survive wrapped lines, the last row of the window, and a resize.

The test for both: after the SQL has been typed, the rendered screen equals the screen of a plain `mysql.exe` into which the same SQL was typed by hand. Run it in the middle of the window, on the last row, with SQL that wraps, and after a resize while the assistant is open.

### 7.4 Knowing that the input line is empty

This is the safety core. Because the console edits the line, a process attached to the same console should be able to see it **[measure]**:

| Question | Source |
|---|---|
| Does the cursor's row hold exactly the prompt, with the cursor right behind it and nothing after it? | `GetConsoleScreenBufferInfo`, `ReadConsoleOutputCharacterW` |
| Is the client reading a line now? | `GetConsoleMode` on `CONIN$`. MySQL 8.4 sets exactly `ENABLE_LINE_INPUT`, `ENABLE_PROCESSED_INPUT`, and `ENABLE_ECHO_INPUT` before it reads and restores the old mode afterwards. MariaDB sets its mode once, so there this says nothing. |
| Are keys waiting that the client has not read? | `GetNumberOfConsoleInputEvents` |
| Does another program use the console, for example after `\!`? | `GetConsoleProcessList` |
| Has the user typed something since the last Enter? | the host's own record of the keys |

A process can be attached to only [one console](https://learn.microsoft.com/en-us/windows/console/attachconsole), so the host cannot ask this itself. Candidate: a small helper inside the pseudoconsole, the counterpart of `mysql-pty-host` on Linux. It can be the same `.exe` with an internal verb, started in the pseudoconsole. It starts the client as its child and answers questions through a pipe. The helper must ignore Ctrl+C, never write to the console, never change a mode, and leave together with the client with the client's exit code.

Microsoft calls these console functions legacy: supported, but [not recommended](https://learn.microsoft.com/en-us/windows/console/readconsoleoutputcharacter) for new products. Here they only read, and a failure leads to a refusal. Say so in `ARCHITECTURE.md`. If the helper does not work out, track output and keys in the host as on Linux and refuse more often.

All signals that are available must agree. A failed call, a timeout, or a contradiction means refusal. Recognize `mysql> ` and `MariaDB [db]> `, and patterns from `--prompt-pattern` or the config. Never change the client's prompt to make detection easier, and never accept a prompt-like text inside a query result.

### 7.5 What the assistant does

1. The shortcut is `Ctrl+G`, and `--shortcut` changes it. The key never reaches MySQL when the assistant opens. VS Code uses Ctrl+G in its own terminal and passes it on as Ctrl+Alt+G ([VS Code](https://code.visualstudio.com/docs/terminal/shell-integration)); mention this in the documents.
2. If the prompt is not clean, show one short line below the cursor and remove it at the next key. Nothing is sent to MySQL. Use the texts of `TerminalHost.ShowStatus`, with Esc as the way to clear the line, and `\c` plus Enter for an unfinished statement.
3. In the assistant, Esc, Ctrl+C, and Ctrl+G go back without touching the input line.
4. `LineEditor` in `PromptUi` expects UTF-8 bytes as a Linux terminal sends them (0x7F for Backspace, 0x15 for Ctrl+U, 0x1B for Esc). Translate key events into these.
5. While an AI model works, show the elapsed seconds after 0.3 s and let Esc cancel. MySQL output, a resize, and the end of the client are still handled. Other keys are dropped.
6. Right before typing, check the prompt again. If anything changed, do not type; show the SQL so the user can copy it.
7. Type `AssistantAction.Insert`, which is one line. Refuse text with control characters. Never send a line break.
8. Ignore Enter for 0.3 s after typing, and for 1 s if the answer took a wait. On Linux, a second impatient Enter would otherwise have run the SQL. Drop the rest of a pasted text.
9. An API key is shown as asterisks and never appears in the output, the scrollback, or the console history.

### 7.6 Terminal behavior

- Preserve the client's output, colors, prompt, errors, result formatting, and exit code.
- Forward ordinary input: arrows, history, F7, Backspace, Ctrl+C during a query, paste, and characters from any keyboard layout, including AltGr.
- Report a new window size with `ResizePseudoConsole`.
- Release all handles, threads, and processes deterministically. Wrap native handles in `SafeHandle`.
- Do not open another window.
- Support Windows Terminal, the classic Console Host, and the VS Code terminal where tested. Document what does not work.

### 7.7 Launch

```powershell
.\MySQLPromptAssistant.exe launch `
  --mysql-path "C:\Program Files\MySQL\MySQL Server 8.4\bin\mysql.exe" `
  --db-host 127.0.0.1 `
  --db-port 3306 `
  --db-user myuser `
  --db-name perusahaan `
  --mode nlp
```

- Everything after `--` goes to the real client as an argument vector. Do not build a shell command string or start `cmd.exe` to parse arguments.
- Without arguments after `--`, build a safe default set from the connection options and let the client ask for its password. MariaDB's client has other TLS options; see `BuildClientArguments` in the Linux `LaunchOptions.cs`.
- Refuse a password or API key on the command line without repeating it.
- Find the client in `PATH` and in the usual places of section 1. If there are several, take the one in `PATH`, or list them and ask for `--mysql-path`. Print the chosen path and version before the start.

---

## 8. Validation and query safety

Every query passes a check before it is typed: the AST validator for `nlp`, `SqlGuard` for AI models. Both are shared code with tests. Do not weaken them, and do not add a way around them for Windows.

Do not run hidden SQL to test a generated query. The only queries the assistant sends by itself are the documented, read-only metadata queries.

**Never press Enter after insertion.** The user explicitly decides whether to execute.

---

## 9. Error assistance

`Core/ErrorAssistance` explains common errors such as an unknown column or table, a syntax error, an ambiguous column, wrong grouping, no selected database, and missing permissions. The host passes each line of client output to `ClientPrinted`, so that `:error` can use the last error. With ConPTY, one long line can arrive in pieces or wrapped by the console: make sure that error lines are recognized in a narrow window too **[measure]**.

The assistant never replaces a failed query silently and never runs a correction.

---

## 10. Configuration, privacy, and portability

- Read optional preferences from `%APPDATA%\mysql-prompt-assistant\config.json`, with the fields of the Linux `AppConfig` except `socket`. The program never writes this file. An unknown field is an error, so that a password cannot be left there unnoticed.
- The language before the first request comes from `language` in the config, otherwise from Windows. The shared build runs in invariant globalization mode, where `CultureInfo` does not know the user's language. `GetUserDefaultUILanguage` returns 0x0421 for Indonesian **[measure]**.
- Resolve application paths independently from the current working directory.
- Do not log prompts, SQL, passwords, or keys.
- Do not require administrator privileges, install a service, or change environment variables, the registry, the execution policy, or MySQL files.
- Never bypass AppLocker, WDAC, SmartScreen, Defender, or other restrictions. Report policy blocks accurately.

Publish a self-contained single-file `win-x64` executable that needs no installed .NET runtime and runs from any folder, for example from a USB drive. The MySQL/MariaDB client stays a separate requirement. A single-file program without a signature may be blocked or reported by security software; test what happens on this computer and describe it in `TROUBLESHOOTING.md`.

Do not claim universal Windows 10 support. Name the exact edition and build that was tested.

---

## 11. Tests and acceptance criteria

Write the test first for every rule in the contract, and watch it fail.

### 11.1 Shared tests on Windows

Run `Core.Tests` and `Ai.Tests` completely. The numbers must match the Linux report in `MySQLPromptAssistant-Linux/docs/TEST_REPORT.md`. Explain any difference.

`FakeAiServer` uses `HttpListener` with a `127.0.0.1` address. On Windows this may need extra rights **[measure]**. If it does, change the test helper, for example to a small server on `TcpListener`. Never ask the user for administrator rights for it.

### 11.2 Database tests

Start a private server for the tests and remove it afterwards:

- a new data directory in the temporary folder, made with `mysqld --no-defaults --initialize-insecure`;
- `--no-defaults`, a free port that is not 3306, `--bind-address=127.0.0.1`, and `--mysqlx=OFF`;
- `--no-monitor`, because `mysqld` otherwise runs as two processes on Windows ([manual](https://dev.mysql.com/doc/refman/8.4/en/server-options.html)), and stopping one can leave the other.

These options are for MySQL. MariaDB makes a data directory with `mysql_install_db.exe` or `mariadb-install-db.exe` and does not know `--mysqlx` and `--no-monitor` **[measure]**.

Stop only the process that you started, by its id. With only XAMPP, Laragon, or WAMP installed, their binaries may be used with a new data directory, but never their own data. If there is no server program, mark the tests as skipped with the reason and ask the user whether to install one. Do not pretend they passed.

### 11.3 ConPTY integration tests

Test the whole chain: the test acts as the terminal in an outer pseudoconsole, starts the application in it, and the application starts the real client in its own. A screen model is needed that understands absolute positions and the alternate screen, and that answers `ESC[c` and `ESC[6n`. `Screen.cs` of the Linux tests is a starting point.

Prove each of these with the real client. The general log of the private server shows what was executed, and when.

- The session looks the same as plain `mysql.exe` on the rendered screen: start, prompt, a query, an error, exit.
- SQL is typed and runs only after Enter.
- Neither pasted line breaks nor a quick second Enter runs the SQL.
- The shortcut is refused with typed text, with only spaces typed, after history recall, after cursor movement, in a continuation line, during a query, at the password prompt, and while a program started with `\!` runs. A refusal leaves the typed text usable.
- Focus changes and key releases do not block the shortcut.
- Text in a query result that looks like a prompt is not taken for one.
- Esc in the assistant leaves the input line empty.
- SQL of 4,000 characters is typed whole in a window of 40 columns.
- The screen stays right on the last row and after a resize.
- Edited SQL blocks follow-up requests; unedited SQL continues.
- `USE` in the client and errors from the client are noticed.
- All commands of section 6 work and never reach MySQL.
- AI modes with a fake server: SQL is typed but not run, waiting can be cancelled, a rejected key is asked for again without showing it, refused SQL leaves the line empty, and the client may end while a model works.
- Console modes, `?1004`, and `?9001` are restored after `quit`, after the client is killed, and after the application is killed. No process is left behind.

Use a fake client for states that the real one does not produce on demand, such as a custom prompt or MariaDB's prompt. Test the real MariaDB client too if it is installed.

You cannot see the user's window. At the end, give the user a short list of manual checks in Indonesian for Windows Terminal, the classic console, and VS Code: open, ask, insert, press Enter, resize, quit. Report these as "not checked by me" until the user confirms them.

### 11.4 AI services

Real answers need the user's own key or an installed Ollama. Without them, test with the fake server and say that no real model was tested. If the user wants to try a real one, let them type the key into the program's masked question themselves. Never ask for a key in the chat.

### 11.5 PowerShell build scripts

Provide working scripts and record their actual results:

```powershell
.\scripts\test-windows.ps1
.\scripts\build-windows.ps1
.\scripts\package-windows.ps1
```

Run the terminal tests against the published `.exe` as well, not only against the debug build. The Linux tests use the variable `MPA_TEST_APP` for that.

---

## 12. ZIP packaging for manual GitHub upload

Use the same version as the Linux folder (0.2.0-alpha.1 at the time of writing) and mark it as pre-release. Produce:

```text
MySQLPromptAssistant-Windows/artifacts/
├── MySQLPromptAssistant-Windows-source.zip
├── MySQLPromptAssistant-Windows-portable.zip
└── SHA256SUMS.txt
```

- `source.zip` must build on its own. The Windows projects refer to the shared projects by relative path, so keep both folders next to each other in the archive and include the shared projects, their tests, the fixtures, and the notices. Unpack it in an empty folder and build it there.
- `portable.zip`: `MySQLPromptAssistant.exe`, a concise README, the user guide, third-party notices, checksums, and any file that is needed at runtime. Do not include MySQL.

Packaging rules:

- Exclude `.git`, `.vs`, `.idea`, `bin/`, `obj/`, caches, temporary files, test results, logs, personal settings, passwords, and local databases. Search both archives for the user name, the e-mail address, and the home folder of this computer.
- List archive contents and exact sizes in the final report.
- Do not upload, publish, push, commit, create a repository, or create a release. Leave the ZIP files for the user.
- Do not invent a license. If the repository has a `LICENSE` file, include it. If it has none, say in the README that no license has been chosen, and ask the user.

When everything has been tested, update the repository's front page too: `README.md` and `README.en.md` still say that there is no Windows version. Add the Windows installation and the known limits, in both languages, with the facts that you measured. Do not change what these pages say about Linux.

---

## 13. Completion report

Report to the user in Indonesian, factually:

1. What works, and what does not.
2. Windows edition, build number, architecture, and terminals tested.
3. .NET SDK version, and the MySQL/MariaDB client and server versions tested.
4. Exact results of the build, the shared tests, the database tests, and the terminal tests: passed, failed, skipped.
5. What was measured in section 7, what was decided, and where this document was wrong.
6. Which AI services were tested with real answers, and which only with a fake server.
7. Shared files that were changed, and the request to run the Linux tests on Debian.
8. Known limitations, and the manual checks that are left for the user.
9. The exact launch command and the shortcut.
10. Exact paths, sizes, and SHA-256 checksums of both ZIP archives.
11. Confirmation that nothing was committed, pushed, or uploaded.

Do not call the project complete if the genuine client does not run in ConPTY, if generated SQL can be executed without the user's Enter, or if the terminal is left broken after exit. Report partial completion honestly and continue fixing issues when feasible.

**Final priority:** a safe input line, the unchanged look of the original client, and honest reports. These matter more than the number of features.
