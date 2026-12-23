# Architecture

```text
 user's terminal  <->  mysql-assistant (.NET)  <-- frames on stdin/stdout -->  mysql-pty-host (C)  <-- PTY -->  mysql
                        |  prompt detection, assistant, language engine, SQL guard
                        +--> separate metadata connection (SELECTs on INFORMATION_SCHEMA)
                        +--> an AI service or Ollama, only in a mode that the user has chosen
```

| Project | Contents |
|---|---|
| `Core` | Tokenizer, vocabulary, schema matching, parser, AST, validator, serializer, session, and `SqlGuard` for foreign SQL. No I/O, no dependencies. |
| `Ai` | `AiClient`: three HTTP formats (OpenAI, Anthropic, Ollama). `AiTranslator`: instructions, answer, one repair. |
| `Database` | `SchemaLoader`: reads the structure with MySqlConnector. |
| `PromptUi` | The assistant behind the shortcut: commands, modes, keys, messages, and its one-line editor. |
| `LinuxTerminal` | Terminal modes, PTY process, output tracking, prompt detection, host loop. |
| `Cli` | Options, configuration, finding the client. |
| `native/pty-host` | 250 lines of C: starts the client on a PTY and relays it. |

Only `LinuxTerminal`, `Cli` and `native/pty-host` are bound to Linux. The other projects build and run on any system with .NET, so a
Windows version can use them as they are.

Deviation from the suggested layout: the schema models and the relationship resolver are in `Core`, not `Database`. The parser needs
them, and this way it does not depend on a database driver.

## Why a native helper

| Option | Decision |
|---|---|
| `forkpty()` called from .NET | No. It forks a multithreaded runtime, and nothing restores the terminal if .NET is killed. |
| `script(1)` | No. Input cannot be intercepted, and the line editor's state cannot be read. |
| Redirected pipes | No. The client would not see a terminal. |
| PTY package from NuGet | No. One more dependency, without the state query below. |
| Everything in C, .NET as a side process | No. The safety rules would be in the part that is hardest to test. |
| **Small C helper, all decisions in .NET** | **Chosen.** |

The helper receives program and arguments as a vector; no shell is involved. The frame format is documented at the top of
`pty-host.c`. It saves the terminal modes at startup and restores them if the .NET process disappears.

## Measurements that shaped the design

Made with the real `mysql` 8.4.13 client (libedit) on a PTY, before writing the host:

| Observation | Consequence |
|---|---|
| At a prompt the PTY is in character mode (`ICANON` off); during queries and password input it is not | The kernel says whether the line editor is active. The screen alone is never trusted. |
| A line break submits the line. Quoted with Ctrl+V it shows as `^M` | SQL is inserted on one line. The readable multi-line form is shown as a preview. |
| Tab starts completion | Inserted text must not contain control characters; the host checks this again before typing. |
| Text typed during a query appears at the next prompt | Keys are counted from the last Enter, not from the last prompt. |
| Ctrl+C clears the line and prints a new prompt | Accepted as "empty" for MySQL 8 and later only. |
| Ctrl+Z makes the client quit, because its terminal has no shell | The host suspends itself instead, and resumes with `fg`. |
| SQL of 5,500 characters arrives complete | The `nlp` mode needs no limit. AI SQL is limited to 4,000 characters, the longest line that the tests type. |

## When the assistant opens

`PromptDetector.Check` requires all of these, otherwise it refuses:

1. The client's line editor is active, and the PTY input queue is empty (asked from the kernel, after 40 ms without activity).
2. The current line is exactly a known primary prompt.
3. Since the last Enter (or Ctrl+C, see above) only printable characters were typed and all of them were deleted again. Arrow keys, Tab, or any other key makes the line unknown.
4. A line has finished since that Enter, so the prompt is new.
5. No full-screen program is running.

The check is repeated before the SQL is typed, because the client can change while an AI model is thinking. If it did, the SQL is shown but not typed.
Any remaining input from the request is discarded, and so is Enter within 300 ms, so a pasted line break or a double tap cannot run the SQL.
After an answer that the user had to wait for, the time is 1 second: people press Enter out of impatience just when the answer arrives.

## Language engine (the nlp mode)

`text → normalize → tokens → lexemes (vocabulary + schema names) → intent → recursive-descent parser → AST → validator → SQL`

- Every word must be used or be a listed filler word. Anything else is an error, so a request is never half understood.
- The parser works on schema objects, never on SQL text. User text can reach the SQL only as a quoted literal.
- Follow-ups change the AST, then the whole query is validated and written again.
- The validator does not trust the parser: it checks tables, columns, types, grouping and that each join is a declared foreign key.
- Indonesian and English share one grammar. The vocabulary, `src/MySQLPromptAssistant.Core/Vocabulary/vocabulary.json`, gives the words of both for
  each concept, and `WordForms` reduces affixes and plurals (`gajinya`, `mengandung`, `cities`). The languages may be mixed in one request.
- A phrase listed under two concepts is a startup error.
- Periods become half-open ranges (`>= '2026-12-01' AND < '2027-01-01'`), which are right for DATE and DATETIME columns and can use an index.
- Rows are never read. `pelanggan di Jakarta` therefore asks for the column instead of searching for the city.

**Spelling.** A word is corrected only after the request has failed on it, and a note says so. It is never corrected to a word that would then be
skipped, because that would drop what the user wrote. If the request still fails, the error is about the word that was typed.

### What unseen sentences showed

The engine of version 0.1 was tested with sentences that resembled its own examples. All of them passed, and yet it understood only 8 of 61 new ones.
Since then, new sentences are written down with their expected SQL before the engine sees them, and the first run is the result.
The numbers are in the [test report](TEST_REPORT.md#the-nlp-mode-on-unseen-sentences). What they changed:

| Seen in a first run | Consequence |
|---|---|
| Wrong SQL is worse than a refusal, because nothing warns the user | The two are counted apart. A reading that is not certain adds a note or asks. |
| `solo` became `sold`, `bayu` became `baru`: correcting the spelling changed names without a word | The rules above, and a test with 272 names of people and cities, in both languages and with or without a capital. |
| `pegawai bernama gede` searched for 'besar', `employees named Max` for the last name of the alphabet, `employees named Ada` for everybody with a name | Where a name stands, a word of the vocabulary is a name as well. 150 of the 272 names in the test are also ordinary words. Without a capital, `yang namanya max` is refused with the advice to use quotes. |
| `total sold` listed the column `total` of the orders | A verb of buying alone does not name what is to be counted, so it is refused. |
| "orders shipped in 2025" used the date of the order | A verb that names a date column (`shipped_at`) selects that column. |

## AI modes

A model is asked only after the user has chosen a mode for it. The language engine stays the default, and a failure in one mode never leads to another
one by itself: the user decided who may receive the table structure.

**The answer is untrusted text.** `SqlGuard` contains a grammar for one `SELECT`. What it cannot read is refused, so new or unusual syntax fails on
the safe side. Tables, columns and functions must be known. The statement that is typed is put together again from the parts that were read, with
its texts and names quoted by our own serializer; comments and anything skipped cannot get through. It does not judge whether the SQL answers the request.

| Threat | Answer |
|---|---|
| The model writes something other than a SELECT, or two statements | Not in the grammar. |
| `INTO OUTFILE`, `LOAD_FILE`, `SLEEP`, `FOR UPDATE`, `@x := 1`, stored functions, `/*! ... */` | Not in the grammar, or not in the list of functions. |
| Line breaks, control characters or client commands (`\!`, `delimiter`) in the answer | The result has one line. The host refuses control characters before typing. |
| A table or column name that contains instructions for the model | The model has no tools and sees no rows. The worst result is a harmless `SELECT` that the user reads. |
| Escape sequences in the model's comment | Removed, and the comment is cut at 500 characters. |
| A redirect that would carry the key elsewhere | Redirects are not followed. The key is a header for one fixed address. `custom` needs `https://`, except on this computer. |
| The key in a file, a log, the process list or on the screen | Asked for with masked input or read from the environment, and kept in memory. Unknown names in the configuration are an error. |

**No provider SDKs.** Each format needs one POST and one GET. Three SDKs would be three more dependencies in the release, and a `custom` address would still need its own code.

**The whole structure is sent with every request.** Choosing tables first would need a second kind of guessing. The cost grows with the schema, and
a schema that is too large for a local model is refused before it is sent, because Ollama would otherwise cut it off without saying so.

**One repair.** When the guard refuses an answer, the model gets the reason and one more try. Every try costs time, and with an API key also money. Whether a second one would help has not been measured with real models.

**Ollama is not always local.** Its list can contain models that run on the servers of ollama.com. They are recognised by the `remote_host` field or
the ending `cloud`, and the message about privacy names the real receiver.

## Requirements audit

Points where the specification is in tension with itself or with what clients do, and how each was settled:

| Point | Decision |
|---|---|
| Multi-line SQL, but never send Enter | One line at the prompt, multi-line preview above it. |
| Detect an empty input line that cannot be read | Four independent signals; any doubt is a refusal. |
| Hidden from the user, but discoverable | `mysql` shows nothing until Ctrl+G. The assistant's first line names `:help`, which lists the commands. |
| "Smarter" is not measurable | Unseen sentences with a written answer, first run only, wrong SQL counted apart from refusals. |
| API keys must be convenient but not stored | Environment variable or masked question, in memory only. No keyring in this version. |
| "jumlah" means COUNT or SUM | Table: `COUNT(*)`. Numeric column that is not a key: `SUM`. Other column: `COUNT`. The last two add a note. |
| "kosong" may be NULL or `''` | `IS NULL`, with a note for text columns. |
| "gaji tertinggi" is a value or a ranking | Alone: `MAX`. "pegawai dengan gaji tertinggi": `ORDER BY ... LIMIT 1`, with a note about ties. |
| "Local AI" may still send data | See "Ollama is not always local". |
| Mixing `dan` and `atau` | Standard precedence with a note. `'A' atau 'B'` after one column always stays together. |
| `COUNT(*)` with an outer join counts the "no match" row | The primary key is counted instead. |
| `USE` in the client versus the loaded schema | Never followed silently; "Database changed" triggers a reminder. |
| Single-file publishing | The helper is a separate file, so the release is a bundle of two programs. |
