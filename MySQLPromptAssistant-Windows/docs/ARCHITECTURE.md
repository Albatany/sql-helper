# Architecture

```text
 terminal window  <->  MySQLPromptAssistant.exe  <-- pseudoconsole (ConPTY) -->  the client's own console
                        |  prompt detection, assistant,                          |  helper: the same .exe
                        |  language engine, SQL guard                            |  mysql.exe, its child
                        |  <---------- questions and answers, two pipes -------->
                        +--> separate metadata connection (SELECTs on INFORMATION_SCHEMA)
                        +--> an AI service or Ollama, only in a mode that the user has chosen
```

| Project | Contents |
|---|---|
| `Core`, `Ai`, `Database`, `PromptUi` | The engine, the AI client, the schema reader and the assistant. They are used from `../MySQLPromptAssistant-Linux/src` by project reference; there is no copy. |
| `WindowsTerminal` | The terminal host: console modes, pseudoconsole, helper, keys, output, prompt detection. |
| `WindowsCli` | Options, configuration, finding the client. Builds `MySQLPromptAssistant.exe`. |

The language engine, the AI modes, `SqlGuard` and the list of threats are described in the
[Linux document](../../MySQLPromptAssistant-Linux/docs/ARCHITECTURE.md). This one is about what differs on Windows: the terminal.

## Measurements that shaped the design

Made before writing the host, with small throwaway programs and the real `mysql.exe`: Windows 11 Pro 26H2, build 26300.10253, x64, standard
user, MySQL 8.0.46 client and server. "Old" is the console host inside this Windows (`conhost.exe` 10.0.26100.10248). "New" is the one inside Windows
Terminal 1.25 (`OpenConsole.exe` 1.25.2611.9001), taken from the NuGet package of the same version and used only for measuring.

### How the console behaves

| Observation | Consequence |
|---|---|
| The console places the text of the input line with absolute positions, old and new alike | The host must not print its own lines on the main screen. |
| The two generations send very different bytes for the same action. The old one repaints rows, the new one passes text on | Screens are compared in tests, never bytes. |
| Without `PSEUDOCONSOLE_INHERIT_CURSOR` the pseudoconsole starts by clearing the screen. With it, it asks `ESC[6n` first and shows nothing until it gets an answer | The flag is used, and the host answers at once from the position of the real cursor. |
| It also asks for `?9001`, `?1004` and, in the new one, `ESC[c` and `ESC[1t` | These are requests to the host. They are answered or dropped, so the user's terminal never changes its state and has nothing to restore. |
| It sets the window title to the path of the first program | The title of the user's window is given to it as the start title. |
| `ClosePseudoConsole` returned in under 1 ms, and the output ended 18 to 34 ms later. "Bye" was complete in 24 of 24 quick exits | The output is read to its end before the program leaves. |
| Between the start and the first prompt: `mysql.exe` alone 78 ms, inside this program 230 to 243 ms. The very first start took 1.4 s, probably because of the virus scan | The helper can be the same program. |

### What a process inside the console can see

A question to the helper takes 0.3 to 3 ms.

| Situation | Input mode | Other signals |
|---|---|---|
| Empty prompt | `0x7` | no unread events, helper and client attached, cursor right behind `mysql> ` |
| Typed text, recalled history, cursor moved | `0x7` | visible in the row |
| Only spaces typed, then Home | `0x7` | nothing visible: only the host's record of the keys knows |
| Unfinished statement | `0x7` | the row shows `    -> ` or `    '> ` |
| Query running | `0x1F7` | keys typed meanwhile are unread events |
| Password question | `0x0` | |
| `\! cmd` | `0x1E7` | two more programs attached, even if their prompt is `mysql> ` |

### Keys, text and sizes

| Observation | Consequence |
|---|---|
| Esc clears the line. With the F7 list open, Esc only closes the list | Hints name Esc. After F2, F4, F7 or F9 one more Esc is needed before the line counts as empty. |
| F8 puts an old line behind the prompt and leaves the cursor in front of it | The text behind the cursor is checked too. |
| Ctrl+C at the prompt prints `^C` and a new prompt; during a query it stops the query | Passed on. |
| Two key records per key, press and release. AltGr, Alt+numpad, `中` and an emoji arrive whole through the chain | Key records are passed on as they are (win32-input-mode). |
| A pasted `SELECT 11;⏎SELECT 12;⏎` runs both, with and without this program | Pasting into the client is untouched. |
| `SELECT HEX('中')`: without an option the client's character set is `cp850`, and the character silently becomes `?` (`3F`). With `--default-character-set=utf8mb4` it is `E4B8AD` | The default arguments contain this option. Arguments after `--` stay as they are. |
| SQL of 4,000 characters in a window of 40 columns is typed whole | The limit of `SqlGuard` fits. |
| An error in a window of 30 columns arrives as `Unknown co`, a jump back to the last column, and `olumn 'salah'...` | Joining the pieces gives a wrong text. See "Error lines". |
| Classic console: the second screen has the size of the window, the main screen can be wider | The client's console gets the width of the main screen, and its size changes only while the main screen is shown. |

### The chain compared with plain `mysql.exe`

Before the host was written, the same keys were sent to `mysql.exe` alone and to `mysql.exe` inside a prototype of this design. The rows and the cursor were read
from the console and compared.

| Case | Old console outside and inside | Classic window, or new console outside | New console inside |
|---|---|---|---|
| Start, query, result | identical | identical | identical |
| SQL that wraps, mid window and on the last row | identical | not measured | identical |
| 4,000 characters, 40 columns | identical | not measured | identical |
| Window narrower, wider, taller or shorter while the assistant is open | identical | not measured | identical |
| Paste with line breaks, AltGr, `é`, `中` | identical | not measured | identical |

With the F7 list open, the cursor stands at another place than without this program. The list itself is the same.

The automated tests repeat this comparison with the finished program, in the classic window as well. The tests with the real client were also run with the new console
outside, which is what Windows Terminal uses, and those with a stand-in client with the new one on both sides. See the [test report](TEST_REPORT.md).

## Decisions

### The assistant has the second screen

The whole conversation is drawn on the alternate screen (`ESC[?1049h`). When it closes, the main screen, its scrollback and the cursor are what the client's
console believes they are. That is what makes the comparison above come out equal. Lines on the main screen, as on Linux, were not tried: the first candidate passed.

What follows from it:

- The conversation is kept in memory and shown again the next time. Page Up, Page Down and the arrow keys scroll it. Typed passwords and keys are never part of it.
- A note of the language engine or a comment of a model would vanish with the screen. So if an answer has one, the SQL waits: Enter types it, Esc goes back. An answer without a note is typed at once.
- If the client changed meanwhile, the SQL is shown on this screen, where it can be copied.

### A helper inside the client's console

A process can be attached to one console only, so the host starts a second copy of itself in the pseudoconsole. The helper starts the client as its child, answers
questions about the console, and ends with the client's exit code.

- It reads: input mode, number of unread events, attached programs, and the row of the cursor. The console functions for this are called
  [legacy](https://learn.microsoft.com/en-us/windows/console/readconsoleoutputcharacter) by Microsoft: supported, but not recommended for new products. There is no other way to see
  the input line, and a failed call only leads to a refusal.
- It never writes to the client's console and never changes a mode. Before the client starts, it sets the console's code pages to those of the user's window, as they would be without this program.
- It ignores Ctrl+C with a handler. `SetConsoleCtrlHandler(NULL, TRUE)` would be inherited by the client, and Ctrl+C would no longer stop a query.
- It holds the job object that ends the client. A program started with `\!` that has its own window survives, as it does without this program.

When the client ends normally, the host tells the helper to leave. A pipe that ends without this message means that the host was killed. Then the helper also repairs the
user's console: it leaves the console of the client, attaches to the user's through another program there, usually the shell, goes back from the second screen, and restores
both console modes. Four properties of Windows decide how this has to be done. Each of them caused an error that a test found:

- The shell goes on as soon as the last memory of the killed host is free, about 9 ms after the kill. The pipe ends after 4 to 5 ms. The helper has to be done in between, so it
  starts at the end of the pipe, and it ends the client only afterwards: while a client is closing, Windows does not get to the helper.
- When the second screen goes away while `cmd.exe` already reads a line on it, the old console crashes at the next key, and the window is gone. So if the shell was quicker, which shows
  in the console mode that it has set, the second screen stays. The prompt of the shell is on it and works.
- When the client's console closes, Windows starts a thread in the helper for this event. While it runs, `FreeConsole` and `AttachConsole` wait on every other thread. So if the
  event comes first, that thread does the work.
- Attaching to another console makes Windows forget the list of handlers of the process. The handler must then report the event as handled. Otherwise Windows goes on to the
  next entry of the old list, the helper crashes, and the error reporting of Windows holds it for up to 5 seconds.

`ESC[?1049l` is sent only if the second screen is shown, because on the main screen it moves the cursor to the top left corner. The host tells the helper about each change.

Measured with `cmd.exe` and Windows PowerShell 5.1 as the shell: of 40 kills with the assistant open, the main screen came back in all 40. With 12 busy programs on the
12 processors it was 18 of 20. The shell could be used after every one of these kills, and nothing crashed.

### When the assistant opens

`PromptDetector.Check` needs all of these, otherwise it refuses:

1. The host waits 40 ms, so that the client can finish with earlier keys, and then asks the helper. The answer comes within 500 ms.
2. No other program uses the console.
3. The client reads a line. For MySQL the input mode must be exactly `0x7`, for MariaDB it must contain these three bits.
4. No unread input.
5. The cursor has left the row on which Enter was last pressed.
6. The text before the cursor is exactly a known prompt, and there is nothing behind it.
7. Since the last Enter or Esc only text was typed, and all of it was deleted again. An arrow key, Tab, a function key or anything else makes the line unknown.

The check is repeated right before the SQL is typed. If another program uses the console, it gets the shortcut key, as every other key.

### Typing the SQL

The SQL goes in as text, on one line, and control characters are refused. After that:

- Enter does nothing until the client has shown the SQL, and for 300 ms after that. After an answer that took a wait it is 1 second. Somebody who keeps pressing it
  waits longer.
- Enter does nothing while the Enter key that asked for the SQL is still held down. A terminal that sends plain text, such as the one of VS Code, does not report the release
  of a key, so there only the two times above protect.
- The rest of a pasted text is dropped until the keyboard pauses for 50 ms.

### Input

Keys are read with `ReadConsoleInputW`. The input mode of the user's console stays as it is, except that size events are switched on and VT input off, so Ctrl+V in the
classic console still works. Ctrl+C and Ctrl+Break arrive as signals and are passed on as keys. A key that is typed in the same millisecond can overtake Ctrl+C, and
Ctrl+Break makes Windows discard keys that nobody has read yet. If the program was started by one that ignores Ctrl+C, it clears that inherited setting, because the client
would inherit it as well.

A console that does not ask for win32-input-mode gets the usual terminal sequences instead. Windows 10 probably needs this. The way is tested with the real client on
Windows 11; nothing has been tested on Windows 10.

Keys that nobody has read when the program ends stay in the console for the shell.

Focus and mouse events are not passed on. The client does not use them; a full-screen program started with `\!` gets no mouse.

### Error lines

`ClientLines` follows the output on a small model of the client's screen: positions, wrapping, scrolling. A line is reported when it leaves the screen or when the assistant
opens, joined where the console wrapped it. After a new window size the console may paint everything again, so lines that were already reported are not reported twice.

### The status line

A refusal is written into the row below the cursor, or above it on the last row, with the console's cell functions. The cells that were there are put back at the next key. A line break, as on
Linux, would scroll the window without the client's console knowing.

### Starting the client

- Only an `.exe` is accepted. Windows would give a script to `cmd.exe`, which reads the arguments in its own way. The arguments are passed on as a list and quoted the way
  the C runtime of the client splits them.
- Entries of `PATH` that are not absolute are skipped, so nothing from the current folder is started by accident. With several clients outside `PATH` the user has to choose.
- A password after `--` is refused in the spellings that the clients accept: `p` inside a group of short options such as `-tpx`, prefixes such as `--loose-password=x`, and
  for MariaDB shortened names in any letter case, such as `--Pass=x`. 274 spellings were compared with `mysql.exe` 8.0.46, without a server. What MariaDB accepts was read in its
  source code.

### Secrets and crash reports

If a program crashes, Windows can write a part of its memory to a file. Drivers and other programs switch this on for the whole computer; here it was on. In a test with
six kinds of crash, each file contained the environment variables, and so an API key that is kept in one. A text that was only in the memory of the program, as a typed
password or key is, was in none of the six.

So the program tells Windows not to report its crashes (`SEM_NOGPFAULTERRORBOX`). With this, none of the six kinds left a file. The client is started with the default setting
and reports its crashes as usual. One kind is outside the control of a program: if Windows itself stops it with a "fast fail", there is a report all the same. This is one more reason
to type a key into the masked question instead of keeping it in a variable.

### One file without compression

`MySQLPromptAssistant.exe` contains .NET and is 75 MB. With compression it would be 38 MB, but a start takes 110 ms then instead of 70 ms, and the program starts twice, once as
the helper. In the ZIP the difference is gone: 32.7 against 32.8 MB. It unpacks nothing into a temporary folder.

## Where the specification was different

This version was written from a specification that is not part of the repository.

| Specification | Measured or decided |
|---|---|
| MySQL 8.4 | 8.0.46 is installed here. 8.4 and MariaDB were not tested. |
| PowerShell may keep a line with `GEMINI_API_KEY` in its history | Windows PowerShell 5.1 with PSReadLine 2.0.0 does not: it left out all five test lines that contained `KEY`. The documentation describes a narrower filter for newer versions; PowerShell 7 is not installed here. The masked question stays the recommendation. |
| `FakeAiServer` may need extra rights | It does not. |
| `GetUserDefaultUILanguage` gives 0x0421 for Indonesian | Here it gives 0x0809 (English, UK), which is right for this computer. 0x0421 was not seen. |
| The tests need a screen model of their own | The tests with a client read the real console buffer of an outer pseudoconsole. It follows positions, wrapping and the second screen the way Windows does. The unit tests of the assistant's screen use the model of the Linux tests. |
| Plain `mysql.exe` and the program should show the same | When a running query is stopped, two threads of `mysql.exe` write at once and their lines are sometimes mixed: in 55 of 200 stops with Ctrl+C without this program, in 64 of 200 with it. With Ctrl+Break it was 64 and 92. The result and the prompt after them were complete in all 800, so the test compares from there on. |
| A job object that ends the client and the helper when the host dies | The helper must live a moment longer to repair the user's console, so it holds the job and ends itself. |
| 67 tests in `Ai.Tests` | 70. Three cases for finding `ollama.exe` in `PATH` were added. |
| While another program uses the console, pass every key through; refuse the shortcut there | Both: the assistant does not open, and the program gets the key. |
| LF line endings through `.gitattributes` | The repository no longer has this file, and Git for Windows can check out CR LF. Two Core tests compared with text from files and failed then. They no longer depend on the line endings. |
