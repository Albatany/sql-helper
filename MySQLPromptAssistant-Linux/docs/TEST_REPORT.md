# Test report: 0.2.0-alpha.1

Run on 23 December 2026 with `./scripts/test-linux.sh` and `./scripts/package-linux.sh`.

| | |
|---|---|
| System | Debian GNU/Linux 13.8 (trixie), x86_64, kernel 6.12, glibc 2.41 |
| .NET | SDK 10.0.405, runtime 10.0.16 |
| Compiler for the helper | gcc 14.2.0: `-Wall -Wextra -Wpedantic -Wshadow -Wconversion -Wformat=2 -Werror` |
| Client and server | MySQL Community 8.4.13 |

## Result

`dotnet build -c Release`: 0 warnings, 0 errors. `dotnet test -c Release`: **2,032 passed, 0 failed, 0 skipped**.

| Suite | Tests | What it checks |
|---|---|---|
| Core | 1,814 | 1,536 sentences: 1,380 with the exact SQL, 156 that must be refused. 215 statements for the SQL guard: 83 accepted, 132 refused. 1,088 sentences with 272 names in one test. Random input: 20,000 requests and 200,000 pieces of SQL without a crash |
| Ai | 67 | The three HTTP formats, errors, cancelling, redirects, keys. **The server is a fake one** |
| Database | 31 | A private, real MySQL server accepts the SQL of every sentence, thousands of random requests, and every statement that the guard lets through. Some tests also check the rows of the result |
| Terminal | 120 | 37 with the real `mysql` client, 5 with a stand-in client, 12 for the AI modes, 66 for the parts without a client |

Core, Ai, Database, and the terminal tests with the real client and the AI modes were also run on a system without any network except its own
address. They passed, so neither the tests nor the `nlp` mode need the internet.

### Terminal tests with the real mysql client

The whole application runs on an outer PTY. "Not executed" is checked in the **server's general query log**, with the same check proving that it
does see a real execution.

- Until Ctrl+G, the terminal receives the same bytes as from the client alone, apart from times and counters.
- Output and ANSI colours pass through; keys and a new window size reach the client.
- SQL appears at the prompt and is not executed until Enter. Also with pasted line breaks and a double Enter.
- 4,000-character SQL arrives unchanged, and long SQL also on a narrow terminal.
- Refused: text on the line, cursor keys, recalled history, `->`, inside a string, during a query, text typed ahead, at the password prompt.
  The line stays intact and usable, including on the bottom row.
- Nothing typed after the assistant's password question is shown, not even in the instant when the question appears.
- Escape leaves the line empty. Assistant commands never reach the server. `USE` in the client triggers the schema reminder.
- Ctrl+C, Ctrl+D, Ctrl+L, Ctrl+Z with `fg`; `less` receives Ctrl+G itself.
- `stty` modes are identical before and after: normal exit, SIGTERM, SIGHUP, SIGKILL of the application, of the helper, and of the client.
  No process is left behind.

### Terminal tests of the AI modes

A program on this computer answers in the documented formats of the services. **These are not tests of a real model.**

- SQL from the model is typed and runs only after Enter. Keys pressed while waiting never run it, and Escape ends the wait.
- SQL that the guard refuses leaves the input line empty. A rejected key is asked for again and never shown.
- Choosing modes and models, a service that is not there, and a client that ends while a model is asked.

### Terminal tests with a stand-in client

Five tests use a bash script with GNU readline and a `MariaDB [db]>` prompt. **They are not tests of a real MariaDB client.**

### Also checked by hand

- The terminal tests against the published single-file program: 54 of 54 passed.
- The source ZIP unpacked in an empty folder: restores, builds and passes all tests.
- The published program with a made-up key at the real addresses of OpenAI, Gemini and Claude, over HTTPS: all three refused the key, and the
  assistant recognised each refusal. Nothing but the names in a test schema was sent.
- 1,822 more SQL statements from random requests, given to the server with `EXPLAIN`: none was rejected.
- With version 0.1, unchanged since then: TCP login with `Preferred`, `Required`, `Disabled`, and `VerifyFull` (correctly refused without a
  CA), for both connections; the helper built with clang and `gcc -fanalyzer`.

## The nlp mode on unseen sentences

A sentence that was used to improve the engine says nothing about new ones. So three sets of Indonesian and English sentences were written down
with their expected SQL **before** the engine saw them. The first run is the result. Afterwards the failures were used to improve the engine, and
the next set was written.

| First run | Sentences | Understood | Refused | Wrong SQL without a warning |
|---|---|---|---|---|
| Set 1, engine of version 0.1 | 61 | 8 | not kept | not kept |
| Set 1 | 61 | 59 | 1 | 1 |
| Set 2 | 71 | 52 | 14 | 5 |
| Set 3 | 74 | 61 | 13 | 0 |

- "Understood" means the expected SQL, or other SQL that returns the same rows or is an equally good reading. The second case was judged by hand:
  3 sentences in set 2 and 4 in set 3.
- 22 more sentences had to be refused, such as requests to change data. All of them were.
- After the improvements the engine understands 61 of 61, 66 of 71, and 69 of 74. These numbers are not a measurement of new sentences.

How much this proves:

- The author of the engine wrote the sentences and knew what it can do. Sentences from other people will probably do worse.
- No silent error in 74 sentences does not mean that there are none. With a set of this size, a rate of up to about 4% would still be compatible.
- The sets use the schemas of the tests, with clear names and declared foreign keys. Real databases are less tidy.

**Names.** A person's or city's name must reach the SQL as it was typed, also when it is an ordinary word: Bagus, Max, Baru. The first run with 514
such sentences got 472 right, refused 23, and changed the meaning of 19 without a warning. After the correction, all 1,088 sentences of the test are right.
Five words are still not read as names without quotes: `semua`, `all`, `any`, `adalah` (refused) and `null` (read as an empty value).

## Not tested

- **Real answers from any AI model**, hosted or local. No key was available, and Ollama was not installed. How good the SQL of a model is,
  and how long it takes, is therefore unknown.
- A real MariaDB client or server. None was installed.
- Debian 12 or any system other than the one above. Compatibility is inferred from the glibc symbols used (2.34 at most).
- SSH, tmux, GNU screen, and the display of individual terminal emulators. The tests use their own screen model.
- A real USB drive.
- MySQL clients other than 8.4.13.

## Known limitations

- The grammar of the `nlp` mode is fixed. Sentences outside it are refused, sometimes with a general message. Examples: the latest order of each
  customer, the second highest salary, percentages, grouping by week.
- Two names that read the same in one schema always need the full name.
- The SQL guard checks that a statement from a model is a harmless `SELECT` on known tables. It cannot check whether it answers the question.
- Valid but unusual SQL from a model can be refused, because the guard only accepts what it can read completely.
- A password typed before its question appears is shown by the terminal, as with `mysql -p` itself. Wait for both questions.
- Wide characters (CJK, emoji) can misplace the cursor in the assistant's own input line.
- A pager that does not use the alternate screen (`less -X`, `more`) leaves the line "unknown" until Enter or Ctrl+C.
- If the application and the helper are both killed with SIGKILL at once, the terminal stays in raw mode; `reset` fixes it.
