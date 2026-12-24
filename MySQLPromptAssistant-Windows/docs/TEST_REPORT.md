# Test report: 0.2.0-alpha.1 for Windows

Run on 24 December 2026 with the scripts in `scripts\`.

| | |
|---|---|
| System | Windows 11 Pro 26H2, build 26300.10253, x64, standard user, 12 logical processors |
| Console | `conhost.exe` 10.0.26100.10248, which is part of this Windows. Some tests were repeated in `OpenConsole.exe` 1.25.2611.9001, the console of Windows Terminal 1.25 |
| .NET | SDK 10.0.404, runtime 10.0.15 |
| Client and server | MySQL Community 8.0.46 |

## Result

`dotnet build -c Release`: 0 warnings, 0 errors. `dotnet test -c Release`: **2,295 passed, 0 failed, 0 skipped**, in a minute and a half.

| Suite | Tests | What it checks |
|---|---|---|
| Core | 1,814 | The language engine and the SQL guard. The same tests as on Linux |
| Ai | 70 | The three HTTP formats, errors, cancelling, redirects, keys. **The server is a fake one** |
| Database | 31 | A private, real MySQL server accepts the SQL of every sentence, thousands of random requests, and every statement that the guard lets through |
| Terminal | 380 | 64 with the real `mysql.exe`, 13 for the AI modes, 110 with a stand-in client, 193 for single parts |

The Linux report has 67 tests for Ai. Three were added with this version, and they run on Linux too: an installed Ollama is found in `PATH` under the
name it has on each system.

The database servers of the tests are private: a new data directory in `%TEMP%` and a free port. The MySQL service that was running on this computer
was not used.

### Terminal tests with the real mysql.exe

A test plays the user's window. It starts the program there, presses keys, and reads the text, the colours and the cursor from the console. "Not executed" is
checked in the **server's general query log**, with the same check proving that it does see a real execution.

There are three kinds of window: one that receives whole key events, as Windows Terminal does; one that receives plain text, as other terminals do; and a
classic console, whose window stays hidden.

- Until Ctrl+G, the window shows the same text, colours, cursor and title as with `mysql.exe` alone, and `quit` gives the same exit code. The comparison
  covers queries, an error, a statement on several lines, `help`, `USE`, wide results and a new window size.
- SQL appears at the prompt and is not executed until Enter. Also with pasted line breaks and a quick second Enter.
- Long SQL arrives whole in a narrow window.
- Refused: typed text, only spaces, a moved cursor, a line recalled with the arrow key, F3 or F8, the list of F7, `->`, an open quote, a running query, a result
  that looks like a prompt, text typed during a query, and the password question. The typed line stays as it was and can be used.
- Focus changes and key releases are not taken for typing. A program started with `\!` receives the shortcut itself.
- Esc leaves the line empty. Assistant commands never reach the server. `USE` in the client and error messages from it are noticed. SQL that was
  edited by hand is not used for a follow-up.
- Ctrl+C and Ctrl+Break stop a query.
- `--tls-mode` and `--tls-ca` apply to both connections. A certificate for another name is refused by both.
- The console modes are the same before and after: `quit`, a killed client, a killed program. No process is left behind, also when the window is closed.

### Terminal tests of the AI modes

The client is the real one, but a program on this computer answers in place of the services. **These are not tests of a real model.**

- SQL from the model is typed and runs only after Enter. 4,000 characters, the longest that the guard allows, arrive whole in a window of 40 columns.
- Keys pressed while waiting never run it. Esc and Ctrl+C end the wait.
- SQL that the guard refuses leaves the input line empty. A rejected key is asked for again and never shown.
- Choosing modes and models, a service that is not there, and a client that ends while a model is asked.

### Terminal tests with a stand-in client

A small program takes the place of the client for what the real one does not do on demand: other prompts, output at a chosen moment, SQL that appears late, a
sudden end. Three of these tests imitate the prompt and the input mode of MariaDB's client. **They are not tests of a real MariaDB client.**

### Also checked by hand

The first three checks were made with the final files. The others were made before the last change, which concerns only passwords on the command line and
added eight tests.

- The `MySQLPromptAssistant.exe` of the portable ZIP passed the 96 tests that start the program: those with the real client, for the AI modes and of the
  launcher.
- `source.zip` was unpacked in an empty folder, then built and tested there: 2,295 passed.
- 274 spellings of client arguments were given to `mysql.exe` and to the program. Every one that hands the client a password is refused, and the message does
  not repeat it.
- With twelve other programs keeping all processors busy, 371 of the 372 terminal tests passed. The last one skipped itself, because it had pressed a key
  too late to test anything.
- With `OpenConsole.exe`, the console of Windows Terminal, all 187 tests that start a client passed. In 96 of them it was the user's window, in the others
  also the console of the client.
- The program was killed 80 times under `cmd.exe` and PowerShell. Each time the window came back and the shell could be used. With all processors busy the
  window came back 38 times out of 40; in the other two the text of the assistant stayed, with a working shell below it.
- 400 running queries were stopped through the program and 400 in `mysql.exe` alone, half with Ctrl+C and half with Ctrl+Break. The result and the prompt after
  them were complete every time. `mysql.exe` can mix two lines when it is stopped: it did so 156 times through the program and 119 times alone.
- The `.exe` has no signature. With the mark that Windows gives to a downloaded file it started from PowerShell and `cmd.exe` without a question, and a scan
  with Microsoft Defender found nothing.

## Not tested

- **Real answers from any AI model**, hosted or local. No key was available, and Ollama is not installed. The addresses of the providers were not
  contacted from Windows.
- A real MariaDB client, which is also the client of XAMPP.
- MySQL clients other than 8.0.46.
- Windows 10, Windows Server, ARM64, and other builds of Windows 11.
- A window on the screen. Windows Terminal, the classic console and the terminal of VS Code were not looked at.
- SSH, Git Bash and other terminals. Screen readers.
- A computer where Smart App Control or a rule of a company is active.

## Known limitations

The limits of the `nlp` mode and of the SQL guard are the same as on Linux. The [Linux report](../../MySQLPromptAssistant-Linux/docs/TEST_REPORT.md) lists
them, with the measurements on unseen sentences. These are only about Windows:

- The history of the prompt starts empty each time, because Windows keeps it in the console.
- Mouse and focus events do not reach a program started with `\!`. A program that `\! start /b` leaves running ends together with the client.
- Keys typed in the instant after `quit` can be lost. A key pressed in the same millisecond as Ctrl+C can arrive after it.
- Terminals that send plain text do not report when a key is released. There, only the waiting time after the SQL appears protects from an Enter key that is
  held down: 0.3 seconds, or 1 second in an AI mode.
- An emoji on the assistant's input line is shown as a replacement character. The request itself is right.
- The console option "Use legacy console" is not supported.
- If the program and its helper are killed at the same moment, for example with `taskkill /T /F`, nobody restores the window. Close it and open a new one.
- If only the program is killed on a very busy computer, the text of the assistant can stay in the window. The shell works there.
