# Test report: 0.1.0-alpha.1

Run on 20 December 2026 with `./scripts/test-linux.sh` and `./scripts/package-linux.sh`.

| | |
|---|---|
| System | Debian GNU/Linux 13.8 (trixie), x86_64, kernel 6.12, glibc 2.41 |
| .NET | SDK 10.0.405, runtime 10.0.16 |
| Compiler | gcc 14.2.0: `-Wall -Wextra -Wpedantic -Wshadow -Wconversion -Wformat=2 -Werror`; also clean with clang and `gcc -fanalyzer` |
| Client and server | MySQL Community 8.4.13 |

## Result

`dotnet build -c Release`: 0 warnings, 0 errors. `dotnet test -c Release`: **312 passed, 0 failed, 0 skipped**.

| Suite | Tests | What it uses |
|---|---|---|
| Core | 198 | 156 language fixtures (145 on Indonesian schemas, 11 on an English one), each checked for AST, SQL and notes, or for the diagnostic; escaping; validator; session; 20,000 random requests |
| Database | 11 | A private real MySQL server. Every fixture query for its schema is run by the server; four are also checked for their result rows |
| Terminal | 103 | See below |

### Terminal tests with the real mysql client

The whole application runs on an outer PTY. "Not executed" is checked in the **server's general query log**, with the same check proving that it does see a real execution.

- Client is on a TTY; output and ANSI colours pass through; keys reach it; resize reaches it.
- SQL appears at the prompt and is not executed until Enter. Also with pasted line breaks and a double Enter.
- 1,000-character SQL on a 60-column terminal arrives unchanged.
- Refused: text on the line, cursor keys, recalled history, `->`, inside a string, during a query, text typed ahead, at the password prompt. The line stays intact and usable, including on the bottom row.
- Escape leaves the line empty. Assistant commands never reach the server. `USE` in the client triggers the schema reminder.
- Ctrl+C, Ctrl+D, Ctrl+L, Ctrl+Z with `fg`; `less` receives Ctrl+G itself.
- `stty` modes are identical before and after: normal exit, SIGTERM, SIGHUP, SIGKILL of the application, of the helper, and of the client. No process is left behind.

### Terminal tests with a stand-in client

Five tests use a bash script with GNU readline and a `MariaDB [db]>` prompt. **They are not tests of a real MariaDB client.**

### Also checked by hand

- The same terminal suite against the application unpacked from the portable ZIP: 103 of 103 passed.
- The source ZIP unpacked in an empty folder: restores, builds and passes all tests.
- Build and core tests in a network namespace without any interface.
- TCP login with `Preferred`, `Required`, `Disabled`, and `VerifyFull` (correctly refused without a CA), for both connections.

## Not tested

- A real MariaDB client or server. None was installed.
- Debian 12 or any system other than the one above. Compatibility is inferred from the glibc symbols used (2.34 at most).
- SSH, tmux, GNU screen, and the display of individual terminal emulators. The tests use their own screen model.
- A real USB drive.
- MySQL clients other than 8.4.13.

## Known limitations

- The grammar is fixed. Sentences outside it are refused, sometimes with a general message.
- Two names that read the same in one schema always need the full name.
- Wide characters (CJK, emoji) can misplace the cursor in the assistant's own input line.
- A pager that does not use the alternate screen (`less -X`, `more`) leaves the line "unknown" until Enter or Ctrl+C.
- If the application and the helper are both killed with SIGKILL at once, the terminal stays in raw mode; `reset` fixes it.
