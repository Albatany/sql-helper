# Architecture

```text
 user's terminal  <->  mysql-assistant (.NET)  <-- frames on stdin/stdout -->  mysql-pty-host (C)  <-- PTY -->  mysql
                        |  prompt detection, assistant, language engine
                        +--> separate metadata connection (4 SELECTs on INFORMATION_SCHEMA)
```

| Project | Contents |
|---|---|
| `Core` | Tokenizer, vocabulary, schema matching, parser, AST, validator, serializer, session. No I/O, no dependencies. |
| `Database` | `SchemaLoader`: reads the structure with MySqlConnector. |
| `LinuxTerminal` | Terminal modes, PTY process, output tracking, prompt detection, host loop. |
| `Cli` | Options, configuration, finding the client, assistant commands. |
| `native/pty-host` | 250 lines of C: starts the client on a PTY and relays it. |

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
| SQL of 5,500 characters arrives complete | No length limit is needed for generated queries. |

## When the assistant opens

`PromptDetector.Check` requires all of these, otherwise it refuses:

1. The client's line editor is active, and the PTY input queue is empty (asked from the kernel, after 40 ms without activity).
2. The current line is exactly a known primary prompt.
3. Since the last Enter (or Ctrl+C, see above) only printable characters were typed and all of them were deleted again. Arrow keys, Tab, or any other key makes the line unknown.
4. A line has finished since that Enter, so the prompt is new.
5. No full-screen program is running.

The check is repeated before the SQL is typed. Any remaining input from the request, and Enter within 300 ms, is discarded, so a pasted
line break cannot run the SQL.

## Language engine

`text → normalize → tokens → lexemes (vocabulary + schema names) → intent → recursive-descent parser → AST → validator → SQL`

- Every word must be used or be a listed filler word. Anything else is an error, so a request is never half understood.
- The parser works on schema objects, never on SQL text. User text can reach the SQL only as a quoted literal.
- Follow-ups change the AST, then the whole query is validated and written again.
- The validator does not trust the parser: it checks tables, columns, types, grouping and that each join is a declared foreign key.
- The vocabulary is `src/MySQLPromptAssistant.Core/Vocabulary/vocabulary.json`. A phrase listed twice is a startup error.

## Requirements audit

Points where the specification is in tension with itself or with what clients do, and how each was settled:

| Point | Decision |
|---|---|
| Multi-line SQL, but never send Enter | One line at the prompt, multi-line preview above it. |
| Detect an empty input line that cannot be read | Four independent signals; any doubt is a refusal. |
| "jumlah" means COUNT or SUM | Table: `COUNT(*)`. Numeric column that is not a key: `SUM`. Other column: `COUNT`. The last two add a note. |
| "kosong" may be NULL or `''` | `IS NULL`, with a note for text columns. |
| "gaji tertinggi" is a value or a ranking | Alone: `MAX`. "pegawai dengan gaji tertinggi": `ORDER BY ... LIMIT 1`, with a note about ties. |
| Mixing `dan` and `atau` | Standard precedence with a note. `'A' atau 'B'` after one column always stays together. |
| `COUNT(*)` with an outer join counts the "no match" row | The primary key is counted instead. |
| `USE` in the client versus the loaded schema | Never followed silently; "Database changed" triggers a reminder. |
| Single-file publishing | The helper is a separate file, so the release is a bundle of two programs. |
