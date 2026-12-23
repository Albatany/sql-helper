using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlBuilder;
using MySQLPromptAssistant.Core.Tokenization;

namespace MySQLPromptAssistant.Core.Validation;

/// <param name="SingleLine">For the client's input line, where a line break means Enter.</param>
/// <param name="Multiline">One clause per line, for display.</param>
public sealed record CheckedSql(string SingleLine, string Multiline);

/// <summary>
/// Checks SQL written by an AI model before it may be typed into the client. The grammar here knows one SELECT and nothing else,
/// so whatever it cannot read is refused. Tables, columns and functions must be known too. The result is put together
/// from the parts that were read: text that was skipped or misread never reaches the client.
/// </summary>
/// <remarks>shortcut: it checks what the SQL may do and which names it uses, not whether it answers the request; the user reads it before pressing Enter.</remarks>
public sealed class SqlGuard
{
    /// <summary>In characters of <see cref="CheckedSql.SingleLine"/>. The longest line that the tests type into a real client.</summary>
    public const int MaxLength = 4000;
    private const int MaxNesting = 40;

    /// <summary>Built-in functions that only calculate. No SLEEP, BENCHMARK, LOAD_FILE or locks, and none defined by the user.</summary>
    public static readonly IReadOnlySet<string> Functions = """
        COUNT SUM AVG MIN MAX GROUP_CONCAT STD STDDEV STDDEV_POP STDDEV_SAMP VARIANCE VAR_POP VAR_SAMP ANY_VALUE JSON_ARRAYAGG JSON_OBJECTAGG
        ROW_NUMBER RANK DENSE_RANK PERCENT_RANK CUME_DIST NTILE LAG LEAD FIRST_VALUE LAST_VALUE NTH_VALUE
        IF IFNULL NULLIF COALESCE GREATEST LEAST ISNULL CAST CONVERT DATABASE VERSION
        ABS CEIL CEILING FLOOR ROUND TRUNCATE MOD POW POWER SQRT EXP LN LOG LOG2 LOG10 SIGN PI RAND SIN COS TAN ASIN ACOS ATAN ATAN2 RADIANS DEGREES
        CONCAT CONCAT_WS LOWER LCASE UPPER UCASE LENGTH CHAR_LENGTH CHARACTER_LENGTH SUBSTRING SUBSTR MID LEFT RIGHT TRIM LTRIM RTRIM REPLACE REVERSE
        LPAD RPAD INSTR LOCATE SUBSTRING_INDEX FIELD FIND_IN_SET ELT FORMAT REPEAT SPACE ASCII STRCMP REGEXP_LIKE REGEXP_REPLACE REGEXP_SUBSTR REGEXP_INSTR
        NOW CURDATE CURRENT_DATE CURTIME CURRENT_TIME CURRENT_TIMESTAMP LOCALTIME LOCALTIMESTAMP SYSDATE UTC_DATE UTC_TIME UTC_TIMESTAMP
        DATE TIME TIMESTAMP YEAR QUARTER MONTH MONTHNAME WEEK WEEKOFYEAR YEARWEEK WEEKDAY DAY DAYOFMONTH DAYNAME DAYOFWEEK DAYOFYEAR HOUR MINUTE SECOND MICROSECOND
        LAST_DAY DATE_ADD DATE_SUB ADDDATE SUBDATE ADDTIME SUBTIME DATEDIFF TIMEDIFF TIMESTAMPDIFF TIMESTAMPADD DATE_FORMAT TIME_FORMAT STR_TO_DATE EXTRACT
        MAKEDATE MAKETIME FROM_UNIXTIME UNIX_TIMESTAMP SEC_TO_TIME TIME_TO_SEC TO_DAYS FROM_DAYS PERIOD_ADD PERIOD_DIFF CONVERT_TZ
        JSON_EXTRACT JSON_UNQUOTE JSON_VALUE JSON_CONTAINS JSON_CONTAINS_PATH JSON_LENGTH JSON_KEYS JSON_SEARCH JSON_TYPE JSON_VALID JSON_ARRAY JSON_OBJECT
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Units = Words("MICROSECOND SECOND MINUTE HOUR DAY WEEK MONTH QUARTER YEAR YEAR_MONTH");
    private static readonly HashSet<string> CastTypes = Words("SIGNED UNSIGNED CHAR DATE DATETIME TIME DECIMAL YEAR FLOAT DOUBLE JSON");
    private static readonly HashSet<string> Clocks = Words("CURRENT_DATE CURRENT_TIME CURRENT_TIMESTAMP LOCALTIME LOCALTIMESTAMP UTC_DATE UTC_TIME UTC_TIMESTAMP");
    private static readonly HashSet<string> TakesDistinct = Words("COUNT SUM AVG MIN MAX GROUP_CONCAT");

    private static HashSet<string> Words(string list) => new(list.Split(' '), StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a name may mean an alias of the select list. GROUP BY is special: a column with the same name wins there.</summary>
    private enum Aliases { Hidden, Visible, GroupKey }

    /// <param name="Before">What separates it from the part before: nothing, a space, or a line break in the preview.</param>
    private sealed class Part(string before, string text)
    {
        public string Before { get; } = before;
        public string Text { get; set; } = text;
    }

    /// <summary>A table, a subquery in FROM or a CTE, under the name the query gives it.</summary>
    private sealed record Source(string Name, List<string> Columns)
    {
        public bool Has(string column) => Columns.Contains(column, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>What names mean inside one SELECT.</summary>
    private sealed class Scope(Scope? outer)
    {
        public Scope? Outer { get; } = outer;
        public List<Source> Sources { get; } = [];
        public HashSet<string> Aliases { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Columns that USING merged, so they are not ambiguous.</summary>
        public HashSet<string> Merged { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Source? Find(string name) => Sources.Find(s => s.Name == name) ?? Sources.Find(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private sealed record Reference(Scope Scope, string? Table, Part? TablePart, string Column, Aliases Aliases);

    private readonly DatabaseSchema _schema;
    private readonly List<SqlToken> _tokens;
    private readonly List<Part> _parts = [];
    private readonly List<Reference> _references = [];
    private readonly List<Source> _ctes = [];

    /// <summary>Names of columns, tables and aliases. A reserved word is only a name if it is one of these.</summary>
    private readonly HashSet<string> _names;
    private int _pos;
    private int _nesting;
    private bool _tight = true;
    private bool _limited;
    private Scope _scope = new(null);
    private Aliases _aliases;

    private SqlGuard(string sql, DatabaseSchema schema)
    {
        _schema = schema;
        _tokens = SqlLexer.Read(sql);
        _names = new(schema.Tables.SelectMany(t => t.Columns.Select(c => c.Name).Append(t.Name)), StringComparer.OrdinalIgnoreCase);
    }

    /// <exception cref="RequestException">The SQL is refused; the message says why.</exception>
    public static CheckedSql Check(string sql, DatabaseSchema schema)
    {
        if (sql.Length > 4 * MaxLength) // much indentation is fine, because it is not typed
            throw TooLong();
        var guard = new SqlGuard(sql, schema);
        if (!guard.AtQuery())
            throw Refuse("Hanya satu perintah SELECT yang diizinkan.", "Only one SELECT statement is allowed.");
        guard.ParseQuery(null);
        if (guard.IsSymbol(";"))
            guard._pos++;
        if (guard.Current.Kind != SqlTokenKind.End)
        {
            throw guard._tokens[Math.Max(0, guard._pos - 1)].Value == ";"
                ? Refuse("Hanya satu perintah SELECT yang diizinkan, bukan beberapa sekaligus.", "Only one SELECT statement is allowed, not several.") : guard.Unexpected();
        }
        guard._references.ForEach(Resolve);
        string Text(bool lines) => string.Concat(guard._parts.Select(p => (p.Before == "\n" && !lines ? " " : p.Before) + p.Text)) + ";";
        return Text(false) is { Length: <= MaxLength } line ? new(line, Text(true)) : throw TooLong();
    }

    private static RequestException TooLong() => Refuse($"SQL itu terlalu panjang; batasnya {MaxLength} karakter.", $"The SQL is too long; the limit is {MaxLength} characters.");

    // ---- queries ----

    private bool AtQuery()
    {
        int i = _pos;
        while (_tokens[i] is { Kind: SqlTokenKind.Symbol, Value: "(" })
            i++;
        return _tokens[i].Kind == SqlTokenKind.Word && _tokens[i].Value.ToUpperInvariant() is "SELECT" or "WITH";
    }

    /// <returns>The names of its columns; "" for one without a name.</returns>
    private List<string> ParseQuery(Scope? outer)
    {
        var (scope, aliases, ctes) = (_scope, _aliases, _ctes.Count);
        if (Clause("WITH"))
        {
            bool recursive = Keyword("RECURSIVE");
            do
                ParseCte(recursive, outer);
            while (Comma());
        }
        var columns = ParseTerm(outer);
        bool combined = false;
        while (Clause("UNION") || Clause("EXCEPT") || Clause("INTERSECT"))
        {
            if (!Keyword("ALL"))
                Keyword("DISTINCT");
            ParseTerm(outer);
            combined = true;
        }
        if (combined)
            _scope = Output(columns);
        if (Clause("ORDER", "BY"))
            ParseOrder(Aliases.Visible);
        _limited = Clause("LIMIT");
        if (_limited)
        {
            ParseCount();
            if (Comma() || Keyword("OFFSET"))
                ParseCount();
        }
        (_scope, _aliases) = (scope, aliases);
        _ctes.RemoveRange(ctes, _ctes.Count - ctes);
        return columns;
    }

    /// <summary>After UNION or a query in parentheses, only the names of the result are left.</summary>
    private static Scope Output(List<string> columns)
    {
        var scope = new Scope(null);
        scope.Aliases.UnionWith(columns);
        return scope;
    }

    private void ParseCte(bool recursive, Scope? outer)
    {
        var name = Define();
        var cte = new Source(name, []);
        bool listed = IsSymbol("(");
        if (listed)
            cte.Columns.AddRange(ParseNames());
        Require("AS");
        // A recursive CTE sees itself. Names are looked up at the very end, so its columns may still be unknown here.
        if (recursive)
            _ctes.Add(cte);
        Open();
        var columns = ParseQuery(outer);
        Close();
        if (!listed)
            cte.Columns.AddRange(columns);
        if (!recursive)
            _ctes.Add(cte);
    }

    private List<string> ParseTerm(Scope? outer)
    {
        if (IsSymbol("("))
        {
            Open(_nesting == 0 ? "\n" : " ");
            var inner = ParseQuery(outer);
            Close();
            _scope = Output(inner);
            return inner;
        }
        if (!Clause("SELECT"))
            throw Unexpected();
        if (!Keyword("DISTINCT"))
            Keyword("ALL");
        var scope = _scope = new Scope(outer);
        _aliases = Aliases.Hidden;
        var items = new List<(string? Table, string Column)>();
        do
            items.Add(ParseItem());
        while (Comma());
        if (Clause("FROM"))
        {
            do
                ParseTables();
            while (Comma());
        }
        if (Clause("WHERE"))
            ParseExpression();
        _aliases = Aliases.Visible;
        if (Clause("GROUP", "BY"))
        {
            do
            {
                if (ParseSortKey() is { } key)
                    _references[^1] = key with { Aliases = Aliases.GroupKey };
            }
            while (Comma());
            Keyword("WITH", "ROLLUP");
        }
        if (Clause("HAVING"))
            ParseExpression();
        return [.. items.SelectMany(i => i.Column != "*" ? [i.Column] : scope.Sources.Where(s => i.Table is null || s == scope.Find(i.Table)).SelectMany(s => s.Columns))];
    }

    private (string? Table, string Column) ParseItem()
    {
        if (IsSymbol("*"))
        {
            _pos++;
            Put("*");
            return (null, "*");
        }
        if (_tokens[_pos].Kind is SqlTokenKind.Word or SqlTokenKind.Name && _tokens[_pos + 1].Value == "." && _tokens[_pos + 2] is { Kind: SqlTokenKind.Symbol, Value: "*" })
        {
            var table = TakeName();
            _references.Add(new(_scope, table, Put(SqlSerializer.Identifier(table)), "*", _aliases));
            Dot();
            _pos++;
            Put("*");
            return (table, "*");
        }
        var plain = ParseNameOrExpression();
        if (ParseAlias(text: true) is not { } alias)
            return (null, plain?.Column ?? "");
        // "city AS city" adds nothing new
        if (!alias.Equals(plain?.Column, StringComparison.OrdinalIgnoreCase))
            _scope.Aliases.Add(alias);
        return (null, alias);
    }

    /// <summary>One table with everything joined to it.</summary>
    private void ParseTables()
    {
        ParseSource();
        while (true)
        {
            bool outer = Clause("LEFT") || Clause("RIGHT");
            if (outer)
                Keyword("OUTER");
            bool cross = !outer && Clause("CROSS");
            bool named = outer || cross || Clause("INNER");
            if (!(named ? Keyword("JOIN") : Clause("JOIN")))
            {
                if (named)
                    throw Unexpected();
                return;
            }
            ParseSource();
            if (Keyword("ON"))
                ParseExpression();
            else if (Keyword("USING"))
                _scope.Merged.UnionWith(ParseNames());
            else if (!cross)
                throw Refuse("Ada JOIN tanpa syarat ON.", "A JOIN has no ON condition.");
        }
    }

    private void ParseSource()
    {
        Source source;
        if (IsSymbol("("))
        {
            Open();
            if (!AtQuery())
                throw Unexpected();
            var columns = ParseQuery(_scope.Outer);
            Close();
            var name = ParseAlias() ?? throw Refuse("Subquery di FROM harus diberi nama.", "A subquery in FROM needs a name.");
            source = new(name, IsSymbol("(") ? ParseNames() : columns);
        }
        else
        {
            var name = TakeName();
            bool qualified = IsSymbol(".");
            if (qualified)
            {
                if (!name.Equals(_schema.Name, StringComparison.OrdinalIgnoreCase))
                    throw Refuse($"Database '{name}' di luar skema yang dimuat.", $"The database '{name}' is not the one that is loaded.");
                Put(SqlSerializer.Identifier(_schema.Name));
                Dot();
                name = TakeName();
            }
            source = !qualified && _ctes.FindLast(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } cte ? cte
                : _schema.Find(name) is { } table ? new(table.Name, [.. table.Columns.Select(c => c.Name)])
                : throw new RequestException(DiagnosticCode.UnknownTable, $"Tabel '{name}' tidak ada di skema.", $"There is no table '{name}' in the schema.");
            Put(SqlSerializer.Identifier(source.Name));
            if (ParseAlias() is { } alias)
                source = source with { Name = alias };
        }
        if (_scope.Sources.Any(s => s.Name.Equals(source.Name, StringComparison.OrdinalIgnoreCase)))
            throw Refuse($"Nama '{source.Name}' dipakai dua kali di FROM.", $"The name '{source.Name}' is used twice in FROM.");
        _scope.Sources.Add(source);
    }

    private void ParseOrder(Aliases aliases)
    {
        _aliases = aliases;
        do
        {
            ParseSortKey();
            if (!Keyword("ASC"))
                Keyword("DESC");
        }
        while (Comma());
    }

    private Reference? ParseSortKey()
    {
        // ORDER BY 'total' is valid, and sorts by a text that is the same for every row
        if (Current.Kind == SqlTokenKind.Text)
            throw Refuse("Nama kolom untuk pengurutan atau pengelompokan tertulis sebagai teks.", "ORDER BY or GROUP BY uses a quoted text instead of a column name.");
        return ParseNameOrExpression();
    }

    private void ParseCount()
    {
        if (Current.Kind != SqlTokenKind.Number || !Current.Value.All(char.IsAsciiDigit))
            throw Unexpected();
        Put(_tokens[_pos++].Value);
    }

    // ---- expressions ----

    /// <returns>The name, if there is nothing but a name.</returns>
    private Reference? ParseNameOrExpression()
    {
        var (start, known) = (_pos, _references.Count);
        ParseExpression();
        return _references.Count == known + 1 && (_pos - start == 1 || _pos - start == 3 && _tokens[start + 1].Value == ".") ? _references[^1] : null;
    }

    private void ParseExpression()
    {
        do
        {
            while (Keyword("NOT"))
            {
            }
            ParsePredicate();
        }
        while (Keyword("AND") || Keyword("OR") || Keyword("XOR") || Symbol("&&", "AND"));
    }

    private void ParsePredicate()
    {
        ParseValue();
        while (true)
        {
            if (Symbol("=") || Symbol("!=") || Symbol("<>") || Symbol("<=") || Symbol(">=") || Symbol("<") || Symbol(">") || Symbol("<=>"))
            {
                if (Is("NULL") && _tokens[_pos - 1].Value != "<=>")
                    throw Refuse("Perbandingan dengan NULL tidak pernah benar; harusnya IS NULL.", "A comparison with NULL is never true; use IS NULL or IS NOT NULL.");
                if (Keyword("ALL") || Keyword("ANY") || Keyword("SOME"))
                    ParseMembers();
                else
                    ParseValue();
            }
            else if (Keyword("IS"))
            {
                Keyword("NOT");
                if (!Keyword("NULL") && !Keyword("TRUE") && !Keyword("FALSE") && !Keyword("UNKNOWN"))
                    throw Unexpected();
            }
            else
            {
                bool not = Keyword("NOT");
                if (Keyword("IN"))
                {
                    ParseMembers();
                }
                else if (Keyword("BETWEEN"))
                {
                    ParseValue();
                    Require("AND");
                    ParseValue();
                }
                else if (Keyword("LIKE"))
                {
                    ParseValue();
                    if (Keyword("ESCAPE"))
                        ParseText();
                }
                else if (Keyword("REGEXP") || Keyword("RLIKE"))
                {
                    ParseValue();
                }
                else if (not)
                {
                    throw Unexpected();
                }
                else
                {
                    return;
                }
            }
        }
    }

    /// <summary>What follows IN, ANY or ALL.</summary>
    private void ParseMembers()
    {
        if (ParseParentheses() && _limited)
            throw Refuse("MySQL tidak mendukung LIMIT di subquery seperti itu.", "MySQL does not support LIMIT in a subquery of IN, ANY or ALL. Join with a subquery in FROM instead.");
    }

    /// <summary>A subquery, or one or more values.</summary>
    /// <returns>True for a subquery.</returns>
    private bool ParseParentheses()
    {
        Open();
        bool query = AtQuery();
        if (query)
        {
            ParseQuery(_scope);
        }
        else
        {
            do
                ParseExpression();
            while (Comma());
        }
        Close();
        return query;
    }

    /// <summary>Everything that binds tighter than a comparison.</summary>
    private void ParseValue()
    {
        do
        {
            if (Symbol("-"))
            {
                _tight = true;
                if (IsSymbol("-"))
                    throw Unexpected(); // two of them could become a comment
            }
            ParsePrimary();
            while (IsSymbol("->") || IsSymbol("->>"))
            {
                Put(_tokens[_pos++].Value, "");
                _tight = true;
                ParseText();
            }
            // 'a' + 'b' is 0 in MySQL
            if (IsSymbol("+") && (_tokens[_pos + 1].Kind == SqlTokenKind.Text || _tokens[_pos - 1].Kind == SqlTokenKind.Text && !_tokens[_pos + 1].Value.Equals("INTERVAL", StringComparison.OrdinalIgnoreCase)))
                throw Refuse("Teks digabung dengan '+', padahal di MySQL harus dengan CONCAT.", "Text is joined with '+'; in MySQL that needs CONCAT.");
        }
        while (Symbol("+") || Symbol("-") || Symbol("*") || Symbol("/") || Symbol("%") || Keyword("DIV") || Keyword("MOD"));
    }

    private void ParsePrimary()
    {
        var next = _tokens[Math.Min(_pos + 1, _tokens.Count - 1)];
        bool call = Current.Kind == SqlTokenKind.Word && next is { Kind: SqlTokenKind.Symbol, Value: "(" };
        if (Current.Kind == SqlTokenKind.Number)
        {
            Put(_tokens[_pos++].Value);
        }
        else if (Current.Kind == SqlTokenKind.Text)
        {
            ParseText();
        }
        else if (IsSymbol("("))
        {
            ParseParentheses();
        }
        else if (Keyword("EXISTS"))
        {
            Open();
            ParseQuery(_scope);
            Close();
        }
        else if (Keyword("CASE"))
        {
            Nest();
            if (!Is("WHEN"))
                ParseExpression();
            do
            {
                Require("WHEN");
                ParseExpression();
                Require("THEN");
                ParseExpression();
            }
            while (Is("WHEN"));
            if (Keyword("ELSE"))
                ParseExpression();
            Require("END");
            _nesting--;
        }
        else if (Keyword("INTERVAL"))
        {
            Nest();
            ParseValue();
            RequireOneOf(Units);
            _nesting--;
        }
        else if (call)
        {
            ParseFunction();
        }
        else if (next.Kind == SqlTokenKind.Text && (Keyword("DATE") || Keyword("TIME") || Keyword("TIMESTAMP")))
        {
            ParseText();
        }
        else if (Current.Kind == SqlTokenKind.Word && Clocks.Contains(Current.Value))
        {
            RequireOneOf(Clocks);
        }
        else if (!Keyword("NULL") && !Keyword("TRUE") && !Keyword("FALSE"))
        {
            ParseName();
        }
    }

    private void ParseText()
    {
        if (Current.Kind != SqlTokenKind.Text)
            throw Unexpected();
        // SELECT "name" shows the word name in every row
        if (Current.DoubleQuoted && _names.Contains(Current.Value))
            throw Refuse($"\"{Current.Value}\" ditulis sebagai teks, padahal itu nama kolom atau tabel.", $"\"{Current.Value}\" is a text in MySQL. Write a name without quotes or with backquotes, and a text with single quotes.");
        Put(SqlSerializer.Quote(_tokens[_pos++].Value));
    }

    private void ParseName()
    {
        var name = TakeName();
        Part? table = null;
        if (IsSymbol("."))
        {
            table = Put(SqlSerializer.Identifier(name));
            Dot();
        }
        var column = table is null ? name : TakeName();
        Put(SqlSerializer.Identifier(column));
        _references.Add(new(_scope, table is null ? null : name, table, column, _aliases));
    }

    private void ParseFunction()
    {
        var name = _tokens[_pos++].Value.ToUpperInvariant();
        if (!Functions.Contains(name))
            throw Refuse($"Fungsi {name} tidak ada di daftar yang diizinkan.", $"The function {name} is not on the list of allowed functions.");
        Put(name);
        Open("");
        if (name is "CAST" or "CONVERT")
        {
            ParseExpression();
            if (name == "CAST")
                Require("AS");
            else if (!Comma())
                throw Unexpected();
            RequireOneOf(CastTypes);
            if (IsSymbol("("))
            {
                Open("");
                do
                    ParseCount();
                while (Comma());
                Close();
            }
        }
        else if (name == "EXTRACT")
        {
            RequireOneOf(Units);
            Require("FROM");
            ParseExpression();
        }
        else if (name == "COUNT" && IsSymbol("*"))
        {
            _pos++;
            Put("*");
        }
        else if (!IsSymbol(")"))
        {
            if (name is "TIMESTAMPDIFF" or "TIMESTAMPADD")
            {
                RequireOneOf(Units);
                if (!Comma())
                    throw Unexpected();
            }
            if (TakesDistinct.Contains(name))
                Keyword("DISTINCT");
            if (name == "TRIM" && !Keyword("BOTH") && !Keyword("LEADING"))
                Keyword("TRAILING");
            if (!Is("FROM"))
            {
                do
                    ParseExpression();
                while (Comma());
            }
            if (name == "TRIM" && Keyword("FROM"))
                ParseExpression();
            if (name == "GROUP_CONCAT")
            {
                var aliases = _aliases;
                if (Keyword("ORDER", "BY"))
                    ParseOrder(aliases);
                if (Keyword("SEPARATOR"))
                    ParseText();
            }
        }
        Close();
        if (Keyword("OVER"))
            ParseWindow();
    }

    private void ParseWindow()
    {
        var aliases = _aliases;
        Open();
        if (Keyword("PARTITION", "BY"))
        {
            do
                ParseSortKey();
            while (Comma());
        }
        if (Keyword("ORDER", "BY"))
            ParseOrder(aliases);
        if (Keyword("ROWS") || Keyword("RANGE"))
        {
            bool between = Keyword("BETWEEN");
            ParseBound();
            if (between)
            {
                Require("AND");
                ParseBound();
            }
        }
        Close();
    }

    private void ParseBound()
    {
        if (Keyword("CURRENT", "ROW"))
            return;
        if (!Keyword("UNBOUNDED"))
            ParsePrimary();
        if (!Keyword("PRECEDING"))
            Require("FOLLOWING");
    }

    // ---- names ----

    /// <summary>[AS] name. Without AS, a reserved word starts the next clause instead.</summary>
    private string? ParseAlias(bool text = false)
    {
        bool announced = Keyword("AS");
        return announced && text && Current is { Kind: SqlTokenKind.Text, Value.Length: > 0 } || announced && Current.Kind == SqlTokenKind.Word
            || Current.Kind == SqlTokenKind.Name || Current.Kind == SqlTokenKind.Word && !ReservedWords.All.Contains(Current.Value) ? Define()
            : announced ? throw Unexpected() : null;
    }

    /// <summary>Takes a name that the query itself introduces.</summary>
    private string Define()
    {
        var name = _tokens[_pos].Value;
        // Quoted, these would be harmless, but the line would look like something else than it is.
        if (Current.Kind is SqlTokenKind.Symbol or SqlTokenKind.Number or SqlTokenKind.End || name.Length == 0 || name.IndexOfAny([';', '\\', '`']) >= 0)
            throw Unexpected();
        _pos++;
        _names.Add(name);
        Put(SqlSerializer.Identifier(name));
        return name;
    }

    /// <summary>(name, name)</summary>
    private List<string> ParseNames()
    {
        var names = new List<string>();
        Open();
        do
            names.Add(Define());
        while (Comma());
        Close();
        return names;
    }

    private string TakeName() =>
        Current is { Kind: SqlTokenKind.Name, Value.Length: > 0 } || Current.Kind == SqlTokenKind.Word && (!ReservedWords.All.Contains(Current.Value) || _names.Contains(Current.Value))
            ? _tokens[_pos++].Value : throw Unexpected();

    private static void Resolve(Reference r)
    {
        for (var scope = r.Scope; scope is not null; scope = scope.Outer)
        {
            if (r.Table is not null)
            {
                if (scope.Find(r.Table) is not { } source)
                    continue;
                if (r.Column != "*" && !source.Has(r.Column))
                    throw UnknownColumn($"{r.Table}.{r.Column}", source.Name);
                r.TablePart!.Text = SqlSerializer.Identifier(source.Name); // table aliases are case-sensitive on Linux
                return;
            }
            bool alias = scope == r.Scope && r.Aliases != Aliases.Hidden && scope.Aliases.Contains(r.Column);
            int count = scope.Merged.Contains(r.Column) ? 1 : scope.Sources.Count(s => s.Has(r.Column));
            if (alias && r.Aliases == Aliases.GroupKey && count > 0)
            {
                throw Refuse($"'{r.Column}' adalah nama kolom dan juga alias, sehingga GROUP BY memakai kolomnya, bukan aliasnya.",
                    $"'{r.Column}' is a column and also an alias, and GROUP BY uses the column. Give the alias another name.");
            }
            if (alias || count == 1)
                return;
            if (count > 1)
            {
                throw new RequestException(DiagnosticCode.AmbiguousColumn, $"Kolom '{r.Column}' ada di beberapa tabel yang dipakai.",
                    $"The column '{r.Column}' is in more than one of the tables used. Write the table name with it.");
            }
        }
        if (r.Table is not null)
            throw new RequestException(DiagnosticCode.UnknownTable, $"'{r.Table}' tidak ada di FROM query itu.", $"'{r.Table}' is not in the FROM clause of that query.");
        throw UnknownColumn(r.Column, string.Join(", ", r.Scope.Sources.Select(s => s.Name)));
    }

    private static RequestException UnknownColumn(string column, string tables) => new(DiagnosticCode.UnknownColumn,
        $"Kolom '{column}' tidak ada" + (tables == "" ? "." : $" di {tables}."), $"There is no column '{column}'" + (tables == "" ? "." : $" in {tables}."));

    // ---- reading and writing ----

    private SqlToken Current => _tokens[_pos];
    private bool IsSymbol(string symbol) => Current.Kind == SqlTokenKind.Symbol && Current.Value == symbol;
    private bool Is(string word) => Current.Kind == SqlTokenKind.Word && Current.Value.Equals(word, StringComparison.OrdinalIgnoreCase);

    private Part Put(string text, string before = " ")
    {
        var part = new Part(_tight ? "" : before, text);
        _tight = false;
        _parts.Add(part);
        return part;
    }

    /// <summary>Takes these words if they come next.</summary>
    private bool Keyword(params string[] words) => Take(words, " ");

    /// <summary>The same for words that start a line in the preview, if they belong to the outermost query.</summary>
    private bool Clause(params string[] words) => Take(words, _nesting == 0 ? "\n" : " ");

    private bool Take(string[] words, string before)
    {
        for (int i = 0; i < words.Length; i++)
        {
            if (_tokens[Math.Min(_pos + i, _tokens.Count - 1)] is not { Kind: SqlTokenKind.Word } t || !t.Value.Equals(words[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }
        _pos += words.Length;
        Put(string.Join(' ', words), before);
        return true;
    }

    private bool Symbol(string symbol, string? written = null)
    {
        if (!IsSymbol(symbol))
            return false;
        _pos++;
        Put(written ?? symbol);
        return true;
    }

    private bool Comma()
    {
        if (!IsSymbol(","))
            return false;
        _pos++;
        Put(",", "");
        return true;
    }

    private void Dot()
    {
        _pos++;
        Put(".", "");
        _tight = true;
    }

    private void Open(string before = " ")
    {
        if (!IsSymbol("("))
            throw Unexpected();
        Nest();
        _pos++;
        Put("(", before);
        _tight = true;
    }

    private void Nest()
    {
        if (++_nesting > MaxNesting)
            throw Refuse("SQL itu terlalu bertingkat.", "The SQL is nested too deeply.");
    }

    private void Close()
    {
        if (!IsSymbol(")"))
            throw Unexpected();
        _pos++;
        _nesting--;
        _tight = false;
        Put(")", "");
    }

    private void Require(string word)
    {
        if (!Keyword(word))
            throw Unexpected();
    }

    private void RequireOneOf(HashSet<string> words)
    {
        if (Current.Kind != SqlTokenKind.Word || !words.Contains(Current.Value))
            throw Unexpected();
        Put(_tokens[_pos++].Value.ToUpperInvariant());
    }

    private RequestException Unexpected()
    {
        var near = Current.Value.Length > 40 ? Current.Value[..40] + "…" : Current.Value;
        return Current.Kind == SqlTokenKind.End ? Refuse("SQL itu terpotong di tengah.", "The SQL ends too early.")
            : Refuse($"Bagian '{near}' di dalam SQL itu tidak diizinkan atau tidak dikenali.", $"'{near}' is not allowed or not recognised at that place in the SQL. Use one plain MySQL SELECT.");
    }

    private static RequestException Refuse(string id, string en) => new(DiagnosticCode.UnsafeSql, id, en);
}
