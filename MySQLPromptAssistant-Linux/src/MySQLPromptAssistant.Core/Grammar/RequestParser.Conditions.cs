using System.Globalization;
using MySQLPromptAssistant.Core.EntityRecognition;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.Grammar;

/// <summary>
/// Conditions. Each kind has a method that recognises its beginning and returns how to build the rest, so the same code
/// answers "is there a condition here?" and reads it.
/// </summary>
internal sealed partial class RequestParser
{
    private enum Op { Equal, NotEqual, Greater, GreaterOrEqual, Less, LessOrEqual, Between, Range, In, Contains, StartsWith, EndsWith, Null, Present, Zero }

    /// <param name="Operand">The column or aggregate that is compared, when the request names it.</param>
    private sealed record Head(Func<Condition> Build, Expression? Operand = null);

    private Expression? _lastOperand;
    private bool _unbracketedAnd;

    /// <summary>The conditions being read describe rows of another table, so "bulan ini dan bulan lalu" may be about two of them.</summary>
    private bool _describing;

    private bool ParseWhere()
    {
        if (Peek() is not { } head)
            return false;
        // "tampilkan gaji di atas 5 juta", without "yang", asks to see gaji as well as to filter on it. "pesanan statusnya batal" does not.
        ColumnRef? totalled = null;
        if (_showing && _separated && !_wholeRows && !_countRows && !_followUp && !NamesRows(Current) && head.Operand is { } shown && !Is(Concept.Where, Concept.With, Concept.From, Concept.In, Concept.Has, Concept.Not)
            && !_draft.Items.Any(i => i.Expression == shown || i.Expression is Star s && s.Table == shown.Table()))
        {
            // "rata-rata gaji di atas 5 juta" without groups has one average, so this is about the salaries that go into it.
            var total = _lexemes.Any(l => l.Concept is Concept.GroupBy or Concept.By) ? null : shown as AggregateExpression;
            totalled = total?.Argument as ColumnRef;
            // "jumlah pesanan di atas 1 juta": nobody has a million orders
            if (total?.Argument is Star || shown is AggregateExpression { Argument: Star } && _lexemes.Skip(_pos).FirstOrDefault(l => l.Number is not null) is { Multiplier: > 1 })
                return false;
            _draft.Items.Add(new(shown));
            Notes.Add(totalled is null
                ? new($"'{Current.Text}' ditampilkan dan juga dipakai sebagai syarat.", $"'{Current.Text}' is shown and also used as a condition.")
                : new($"Syarat itu berlaku untuk {totalled.Column} tiap baris, bukan untuk hasil hitungannya.", $"The condition is about the {totalled.Column} of each row, not about the result."));
        }
        _draft.Add(ParseOr()!.Map(e => totalled is not null && e == head.Operand ? totalled : e));
        return true;
    }

    /// <summary>"pegawai gajinya ..." and "employees salary ..." speak of employees; "gaji pegawai" and "employee salary" of the salary.</summary>
    private bool NamesRows(Lexeme l)
    {
        var first = l.Text.Split(' ')[0].ToLowerInvariant();
        return l.Columns.Any(c => c.TableFirst) && (language == Language.Indonesian || l.Text.EndsWith("nya") || VocabularyData.Stem(first) != first);
    }

    private bool LooksLikeCondition() => Peek() is not null;

    private Head? Peek()
    {
        int start = _pos, notes = Notes.Count;
        var operand = _lastOperand;
        try
        {
            Skip(Concept.Where, Concept.With, Concept.ConditionNoun);
            while (IsSymbol("("))
                _pos++;
            return Recognise();
        }
        finally
        {
            _pos = start;
            Notes.RemoveRange(notes, Notes.Count - notes);
            _lastOperand = operand;
        }
    }

    private Condition? ParseOr()
    {
        bool outer = _unbracketedAnd;
        _unbracketedAnd = false;
        var first = ParseAnd();
        if (first is null)
            return null;
        var terms = new List<Condition> { first };
        while (Try(() => Accept(Concept.Or) ? ParseAnd() : null) is { } next)
            terms.Add(next);
        if (terms.Count > 1 && _unbracketedAnd)
        {
            Notes.Add(new("'dan' dikerjakan lebih dulu daripada 'atau'. Pakai tanda kurung jika maksudnya lain.",
                "'and' is applied before 'or'. Use parentheses if you mean something else."));
        }
        _unbracketedAnd = outer;
        return LogicalExpression.Combine(LogicalOperator.Or, terms);
    }

    private Condition? ParseAnd()
    {
        var first = ParseTerm();
        if (first is null)
            return null;
        var terms = new List<Condition> { first };
        while (Try(() => Accept(Concept.And) || IsSymbol(",") && ++_pos > 0 ? ParseTerm() : null) is { } next)
            terms.Add(next);
        _unbracketedAnd |= terms.Count > 1;
        return LogicalExpression.Combine(LogicalOperator.And, terms);
    }

    private Condition? ParseTerm()
    {
        Skip(Concept.Where, Concept.With, Concept.ConditionNoun);
        if (!IsSymbol("("))
            return Recognise()?.Build();
        _pos++;
        var inner = ParseOr() ?? throw Unexpected();
        if (!IsSymbol(")"))
            throw NotClosed();
        _pos++;
        return inner;
    }

    private static RequestException NotClosed() => new(DiagnosticCode.Grammar, "Tanda kurung belum ditutup.", "A parenthesis is not closed.");

    private Head? Recognise()
    {
        int start = _pos;
        Skip(Concept.Eq); // "orders that are paid"
        bool negated = Accept(Concept.Not); // "belum dibayar", "bukan dari bagian 'Keuangan'"
        if (negated)
            Skip(Concept.Eq);
        var head = HintedHead(negated) ?? InsideHead(negated) ?? TimesHead(negated) ?? RelationHead(negated) ?? ValueHead(negated) ?? BooleanHead(negated, start) ?? CountHead(negated)
            ?? PeriodHead(negated) ?? PlaceHead(negated) ?? LabelHead(negated) ?? StockHead(negated);
        if (head is not null)
            return head;
        _pos = start;
        head = ComparisonHead();
        if (head is null)
            _pos = start;
        return head;
    }

    /// <summary>
    /// What follows a noun describes it, so it belongs to the rows that are looked for or counted: "pegawai di kota 'Jakarta'",
    /// "orders this year", "pesanan yang belum dibayar". It is read as if those rows were listed, and kept when it only speaks of them.
    /// </summary>
    private Condition? ReadFilters(string table, Reading reading, params IEnumerable<Condition?> known)
    {
        var (outer, operand, describing) = (_draft, _lastOperand, _describing);
        var filters = known.OfType<Condition>().ToList();
        _describing = reading == Reading.Named;
        while (Next() is { } filter)
            filters.Add(filter);
        (_lastOperand, _describing) = (operand, describing);
        return filters.Count == 0 ? null : LogicalExpression.Combine(LogicalOperator.And, filters);

        Condition? Next()
        {
            int start = _pos, notes = Notes.Count;
            Condition? found = null;
            _draft = new Draft(schema, table, language);
            try
            {
                if (Introduced() && ParseTerm() is { } term && Own(term, _lexemes[start.._pos]))
                    found = term;
            }
            catch (RequestException e) when (!(e.Code == DiagnosticCode.AmbiguousColumn && _lexemes.Skip(start).SkipWhile(l => l.Concept is Concept.From or Concept.In or Concept.Noise).FirstOrDefault()?.Period is not null))
            {
                // It may still make sense about the rows that are listed. Only "customers with 3 orders this year" is not about when the customer was created.
            }
            finally
            {
                _draft = outer;
            }
            if (found is null)
            {
                _pos = start;
                Notes.RemoveRange(notes, Notes.Count - notes);
            }
            return found;
        }

        bool Introduced()
        {
            if (reading != Reading.Named)
                return reading == Reading.Compared || AtPeriod() || !AtComparison();
            if (Elsewhere())
                return false;
            bool more = Accept(Concept.And) || IsSymbol(",") && ++_pos > 0;
            return !more || !IsTable(Current) && !AtAdjective();
        }

        // "yang memesan bulan ini dan bulan lalu": no single pesanan is of both months, so this is about other rows.
        bool Elsewhere()
        {
            int start = _pos;
            bool other = filters.Any(f => f.Expressions().Any(e => KindOf(e) == ColumnKind.Temporal)) && Accept(Concept.And, Concept.Except) && (Accept(Concept.Not) || true) && AtPeriod(loose: true);
            _pos = start;
            return other;
        }

        bool AtPeriod(bool loose = false)
        {
            int start = _pos;
            bool period = PeriodHead(false, loose: loose) is not null;
            _pos = start;
            return period;
        }

        // "nilai di mapel 'Fisika'" is about the nilai, "orders in city 'Jakarta'" about the customer who is looked for.
        bool Own(Condition c, List<Lexeme> read) => c is LogicalExpression l ? l.Terms.All(t => Own(t, read))
            : c.Expressions().ToList() is { Count: > 0 } used && used.All(e => e is ColumnRef column && (column.Table == table
                || read.Any(r => r.Tables.Any(t => t.Name == column.Table)) && RelationshipResolver.Path(schema, [table], column.Table).All(s => s.Next != outer.From)));
    }

    /// <summary>Why the rows of another table are mentioned.</summary>
    private enum Reading
    {
        /// <summary>"yang punya pesanan ...": everything that follows may describe them.</summary>
        Named,

        /// <summary>"jumlah pesanan ...": they are counted or added up, so "lebih dari 3" is about that number.</summary>
        Counted,

        /// <summary>"lebih dari 3 pesanan ...": the number was compared already.</summary>
        Compared,
    }

    /// <summary>"yang lebih dari 3"</summary>
    private bool AtComparison()
    {
        int start = _pos;
        Skip(Concept.Where, Concept.With, Concept.Eq, Concept.Not);
        bool compares = ParseOperator() is not null || Current.Number is not null;
        _pos = start;
        return compares;
    }

    // ---- conditions without an operator ----

    /// <summary>"cheaper than 50", "lebih mahal dari rata-rata": the word itself says which column is compared.</summary>
    private Head? HintedHead(bool negated)
    {
        bool bound = BoundsAt(0);
        if (Current is not { ImpliedColumn: { } hint } word || !bound && word.Concept is not (Concept.Gt or Concept.Lt))
            return null;
        var column = ImpliedColumn(hint) ?? throw new RequestException(DiagnosticCode.MissingValue,
            $"Kolom untuk '{word.Text}' tidak jelas di tabel {_draft.From}. Sebutkan kolomnya.", $"It is not clear which column of {_draft.From} '{word.Text}' refers to. Name the column.");
        _pos++;
        var op = word.Concept switch { Concept.Gt => Op.Greater, Concept.Lt => Op.Less, Concept.High => Op.LessOrEqual, _ => Op.GreaterOrEqual };
        return new(() =>
        {
            if (bound)
                Notes.Add(new($"'{word.Text} {Current.Text}' dibaca sebagai batas untuk {column.Column}.", $"'{word.Text} {Current.Text}' is read as a bound for {column.Column}."));
            return Compare(column, op, negated);
        });
    }

    /// <summary>"with 'chair' in the name", "yang ada kata 'kursi' di namanya", "cari 'budi' di nama pegawai"</summary>
    private Head? InsideHead(bool negated)
    {
        int start = _pos;
        negated ^= Is(Concept.HasNo);
        Skip(Concept.Contains, Concept.Has, Concept.HasNo);
        int next = 1;
        while (At(next).Concept is Concept.From or Concept.In or Concept.Noise)
            next++;
        if (Current.Quoted is { } text && Enumerable.Range(1, next - 1).Any(i => At(i).Concept is not Concept.Noise) && At(next).Columns.Any(c => c.Column is { Kind: ColumnKind.Text, Values.Count: 0 }))
        {
            _pos += next;
            return new(() => WithoutNulls(new LikeExpression(ParseColumn()!, LikeKind.Contains, text, negated)));
        }
        _pos = start;
        return null;
    }

    /// <summary>"yang memesan lebih dari sekali", "who ordered at least 3 times", "yang hanya pesan sekali"</summary>
    private Head? TimesHead(bool negated)
    {
        int start = _pos;
        Skip(Concept.Limit);
        if (IsTable(Current) && OneTable(Current).Name is var table && table != _draft.From && Countable(table))
        {
            _pos++;
            var op = ParseOperator();
            while (Is(Concept.Noise) && Current.Text.ToLowerInvariant() != "sekali")
                _pos++; // "exactly 3 times"
            bool word = Current.Text.ToLowerInvariant() is "sekali" or "once" or "twice";
            if (op is null or { Op: <= Op.LessOrEqual } && (word || Current.Number is not null && At(1).Concept == Concept.Times))
            {
                var times = new NumberLiteral(Current.Number ?? 1);
                _pos += word ? 1 : 2;
                return new(() =>
                {
                    var count = Filtered(CountOf(table), compared: true);
                    _lastOperand = count;
                    var condition = Comparison(count, op?.Op ?? Op.Equal, times);
                    return negated ^ op?.Negated == true ? AstWalker.Negate(condition) : condition;
                });
            }
        }
        _pos = start;
        return null;
    }

    /// <summary>A value of an ENUM column: "pesanan yang dibayar", "cancelled orders".</summary>
    private Head? ValueHead(bool negated)
    {
        if (Current.Values.Count == 0)
            return null;
        // "orders shipped in May", "shipped per month": a shipped_at says that it happened, and when
        if (Moment(Current, _draft.From) is { } moment)
        {
            if (PeriodHead(negated) is { } during)
                return during;
            if (!negated && At(1).Concept == Concept.GroupBy && vocabulary.TimeUnits.ContainsKey(At(2).Text.ToLowerInvariant()))
            {
                return new(() =>
                {
                    _pos++;
                    return new NullCheckExpression(moment, Negated: true);
                });
            }
        }
        return new(() =>
        {
            var terms = new List<Condition> { Match(Current) };
            _pos++;
            // "not cancelled or shipped" excludes both
            while (negated && Is(Concept.Or, Concept.And) && At(1).Values.Count > 0)
            {
                terms.Add(Match(At(1)));
                _pos += 2;
            }
            var condition = LogicalExpression.Combine(LogicalOperator.Or, terms);
            return negated ? WithoutNulls(AstWalker.Negate(condition)) : condition;
        });

        Condition Match(Lexeme lexeme)
        {
            var own = lexeme.Values.Where(v => v.Table.Name == _draft.From).ToList();
            var options = own.Count > 0 ? own : [.. lexeme.Values];
            if (options.Count > 1)
                throw AmbiguousColumn(lexeme, options.Select(v => new ColumnMatch(v.Table, v.Column, 0)));
            var (holder, holds) = (options[0].Table, options[0].Column.Name);
            if (own.Count == 0 && !_lexemes.Any(l => l.Tables.Contains(holder)))
            {
                // "new customers", when only an order can be 'new'
                if (IsTable(At(1)))
                {
                    throw new RequestException(DiagnosticCode.UnknownWord, $"'{lexeme.Text}' adalah nilai {holder.Name}.{holds}, bukan sifat {At(1).Text}.",
                        $"'{lexeme.Text}' is a value of {holder.Name}.{holds}. It does not describe {At(1).Text}.");
                }
                Notes.Add(new($"'{lexeme.Text}' dibaca sebagai nilai {holder.Name}.{holds}.", $"'{lexeme.Text}' is read as a value of {holder.Name}.{holds}."));
            }
            var column = new ColumnRef(options[0].Table.Name, options[0].Column.Name);
            return options[0].Value is NumberLiteral { Value: var number }
                ? new ComparisonExpression(column, ComparisonOperator.Equal, new NumberLiteral(options[0].Negated ? 1 - number : number))
                : new ComparisonExpression(column, options[0].Negated ? ComparisonOperator.NotEqual : ComparisonOperator.Equal, options[0].Value);
        }
    }

    /// <summary>"produk yang aktif", "active products", but not the column in "tampilkan nama, aktif" or "aktif = 1".</summary>
    private Head? BooleanHead(bool negated, int clause)
    {
        if (!Current.Columns.Any(c => c.Column.IsBoolean))
            return null;
        bool introduced = negated || !_separated || IsTable(At(1)) || Picks()
            || clause > 0 && _lexemes[clause - 1].Concept is Concept.Where or Concept.With or Concept.ConditionNoun;
        if (!introduced)
            return null;
        int start = _pos, notes = Notes.Count;
        var lexeme = Current;
        _pos++;
        bool compared = ParseOperator() is not null || Current.Number is not null && !IsTable(At(1));
        _pos = start;
        Notes.RemoveRange(notes, Notes.Count - notes);
        if (compared)
            return null;
        return new(() =>
        {
            _pos++;
            var column = Resolve(lexeme, [.. lexeme.Columns.Where(c => c.Column.IsBoolean)]);
            return new ComparisonExpression(column, ComparisonOperator.Equal, new NumberLiteral(negated ? 0 : 1));
        });

        // "only active", "the active ones", "aktif saja". In "only active and name" it is a column to show.
        bool Picks()
        {
            var (before, after) = (_lexemes.Take(clause).LastOrDefault(l => l.Concept is not (Concept.Noise or Concept.All)), At(1).Text.ToLowerInvariant());
            if (after is "ones" or "one" || after is "saja" or "only" && before?.Concept != Concept.And && before?.Symbol != ",")
                return true;
            if (before is not { Concept: Concept.Limit } || !OnlyWords.Contains(before.Text.ToLowerInvariant()))
                return false;
            if (At(1).Concept != Concept.And && At(1).Symbol != ",")
                return true;
            _pos += 2;
            bool goesOn = Peek() is not null;
            _pos -= 2;
            return goesOn;
        }
    }

    /// <summary>"yang tidak punya email", "departments without employees", "yang memesan bulan ini", "customers with cancelled orders".</summary>
    private Head? RelationHead(bool negated)
    {
        int start = _pos;
        bool none = Is(Concept.HasNo) ^ negated;
        // "products with a discount" have one; "products with discount" may as well show it.
        bool article = _pos > 1 && _lexemes[_pos - 1].Text.ToLowerInvariant() is "a" or "an" && _lexemes[_pos - 2].Concept == Concept.With && Current.Columns.Count > 0;
        bool has = Accept(Concept.Has, Concept.HasNo) || article;
        SkipFiller();
        int noun = _pos;
        if (has && Current.Columns.Count > 0 && !AtAdjective())
        {
            var column = ParseColumn()!;
            Skip(Concept.Where);
            bool compared = ParseOperator() is not null || AtValue(column); // "have salaries above 5 million"
            _pos = compared ? start : noun;
            return compared ? null : new(() =>
            {
                ParseColumn();
                return Presence(column, !none);
            });
        }

        bool acts = Accept(Concept.Happened); // "who placed orders"
        Skip();
        noun = _pos;
        bool adjective = AtAdjective();
        if (adjective)
            _pos++;
        // "whose orders were cancelled", "yang pesanannya batal"
        bool state = IsTable(Current) && (At(1).Concept == Concept.Eq ? At(2) : At(1)).Values.Any(v => Current.Tables.Contains(v.Table));
        // "whose orders are all paid" is not the same as having a paid one.
        bool every = !has && _lexemes.Skip(start).Take(noun - start).Any(l => l.Concept == Concept.All);
        if (IsTable(Current) && !every && !IsValue(At(1)) && OneTable(Current) is var table && table.Name != _draft.From)
        {
            _pos++;
            // "departments with employees in city 'Jakarta'", "yang pegawainya di kota 'Jakarta'": only the employees have a city
            bool described = (Points(table.Name) || start > 0 && _lexemes[start - 1].Concept == Concept.Where) && ReadFilters(table.Name, Reading.Named) is not null;
            _pos = noun + 1;
            Skip(Concept.Where);
            bool dated = HasDates(table) && PeriodHead(false, table.Name) is not null;
            ParseOperator();
            bool compared = !dated && !state && Current.Number is not null;
            // "punya pesanan lebih dari 3" is about how many there are, "orders above 100" about their amount.
            bool amount = compared && vocabulary.IsAmount(_lexemes[_pos - 1].Text) && Amounts(table.Name).Count == 1 && Points(table.Name);
            _pos = noun;
            if (amount || !compared && (has || acts || adjective || state || dated || described || Current.Verb))
                return new(() => Relation(table, none, adjective));
        }
        _pos = start;
        return null;
    }

    private static bool HasDates(TableInfo table) => table.Columns.Any(c => c.Kind == ColumnKind.Temporal && c.BaseType != "time");

    private Condition Relation(TableInfo related, bool none, bool adjective)
    {
        Condition? before = null, after = null;
        if (adjective)
            before = Described(related, _lexemes[_pos++]); // "cancelled orders"
        if ((_countRows || _draft.Items.Any(i => i.Expression is AggregateExpression { Argument: Star })) && !Points(related.Name) && vocabulary.IsPurchase(Current.Text.ToLowerInvariant()))
            Notes.Add(new($"Yang dihitung adalah banyaknya {_draft.From}, bukan jumlah unit.", $"This counts {_draft.From}, not units.")); // "jumlah produk terjual"
        _pos++;
        Accept(Concept.Eq);
        if (Current.Values.Any(v => v.Table == related))
            after = Described(related, _lexemes[_pos++]); // "pesanan batal"
        var filter = ReadFilters(related.Name, Reading.Named, before, after);

        var (from, table) = (_draft.From, related.Name);
        var incoming = schema.Keys(table, from);
        var outgoing = schema.Keys(from, table);
        if (incoming.Count + outgoing.Count > 1)
            throw RelationshipResolver.Ambiguous(from, table, incoming.Concat(outgoing).Select(k => new[] { k }));
        if (incoming.Count == 1)
        {
            var exists = new List<Condition> { new ExistsExpression(incoming[0], none, filter) };
            // "yang memesan bulan ini tapi tidak bulan lalu", "who ordered in 2024 and 2025"
            while (filter is not null && Try(OtherPeriod) is { } more)
                exists.Add(more);
            return LogicalExpression.Combine(LogicalOperator.And, exists);

            Condition? OtherPeriod()
            {
                // "yang tidak memesan bulan ini dan bulan lalu" is neither, "..., tapi memesan bulan lalu" is one of the two
                bool but = Current.Text.ToLowerInvariant() is "tapi" or "tetapi" or "namun" or "but";
                bool not = Accept(Concept.Except);
                if (!not && !Accept(Concept.And))
                    return null;
                not |= Accept(Concept.Not);
                bool afresh = but || Current.Period is null && !IsYear(Current) && !Is(Concept.In, Concept.From, Concept.Noise);
                return PeriodHead(false, table, loose: true) is { } period ? new ExistsExpression(incoming[0], not || none && !afresh, period.Build()) : null;
            }
        }
        if (filter is not null)
        {
            // "produk yang dipesan bulan ini": each detail_pesanan links a produk to the pesanan that has the date.
            if (RelationshipResolver.Path(schema, [from], table)[0] is var (key, next) && key.Table == next)
                return new ExistsExpression(key, none, filter);
            if (!none)
                return filter;
            throw new RequestException(DiagnosticCode.Unsupported, $"'Tidak punya {table} yang ...' belum didukung untuk {from}. Tulis syaratnya langsung, misalnya '{from} yang bukan ...'.",
                $"'Without {table} that ...' is not supported for {from}. State the condition directly, for example '{from} that are not ...'.");
        }
        // The row itself holds the reference: an employee without a department has no department code.
        if (outgoing.Count == 1)
            return new NullCheckExpression(new ColumnRef(from, outgoing[0].Columns[0].Column), !none);
        // "produk yang belum pernah dipesan": the table between the two holds one row per product and order.
        if (Link(table) is { } link)
        {
            Notes.Add(LinkNote(table, link));
            return new ExistsExpression(schema.Keys(link, from)[0], none);
        }
        throw new RequestException(DiagnosticCode.NoRelationship, $"Tidak ada foreign key langsung antara tabel {from} dan {table}.",
            $"No foreign key links the tables {from} and {table} directly.");
    }

    /// <summary>"cancelled orders", "active products": a value or a yes/no column of the table, used as an adjective.</summary>
    private Condition Described(TableInfo table, Lexeme word)
    {
        if (word.Values.Where(v => v.Table == table).ToList() is [var value])
            return WithoutNulls(new ComparisonExpression(new ColumnRef(table.Name, value.Column.Name), value.Negated ? ComparisonOperator.NotEqual : ComparisonOperator.Equal, value.Value));
        if (word.Columns.Where(c => c.Table == table && c.Column.IsBoolean).ToList() is [var flag])
            return new ComparisonExpression(new ColumnRef(table.Name, flag.Column.Name), ComparisonOperator.Equal, new NumberLiteral(1));
        throw Unexpected();
    }

    /// <summary>"pelanggan yang punya lebih dari 3 pesanan", "customers who placed at least 5 orders", "cities with more than 2 employees".</summary>
    private Head? CountHead(bool negated)
    {
        int start = _pos;
        bool introduced = Accept(Concept.Has);
        Skip();
        introduced |= Accept(Concept.Happened);
        Skip();
        var op = ParseOperator();
        int after = 1;
        while (At(after).Concept is Concept.Noise)
            after++;
        var word = At(after);
        // "more than 2 cancelled orders"
        bool described = (word.Values.Count > 0 || word.Columns.Any(c => c.Column.IsBoolean)) && IsTable(At(after + 1)) && Points(OneTable(At(after + 1)).Name);
        if (described)
            after++;
        var noun = At(after);
        if (Current.Number is { } number && (op is { Op: <= Op.LessOrEqual } || op is null && introduced)
            && (IsTable(noun) && Countable(OneTable(noun).Name) || noun.Concept == Concept.Data && Countable(_draft.From)))
        {
            var table = IsTable(noun) ? OneTable(noun).Name : _draft.From;
            _pos += after + 1;
            return new(() =>
            {
                var count = Filtered(CountOf(table), described ? Described(OneTable(noun), word) : null, compared: true);
                _lastOperand = count;
                var condition = Comparison(count, op?.Op ?? Op.Equal, new NumberLiteral(number));
                return negated ^ op?.Negated == true ? AstWalker.Negate(condition) : condition;
            });
        }
        _pos = start;
        return null;
    }

    /// <summary>"di bagian 'Keuangan'", "in the Finance department", "orders of customer Ana", "di bagian 3".</summary>
    private Head? LabelHead(bool negated)
    {
        int start = _pos;
        bool located = Accept(Concept.From, Concept.In, Concept.Resides);
        SkipFiller();
        if (IsTable(Current) && ValueAfter(_pos, out bool differs) is var next && IsValue(At(next)))
        {
            var table = OneTable(Current);
            return new(() =>
            {
                _pos += next;
                return Labelled(table, negated ^ differs);
            });
        }
        if (LabelsTable(out int names))
        {
            var table = OneTable(At(names));
            return new(() =>
            {
                var condition = Labelled(table, negated);
                Skip();
                _pos++;
                return condition;
            });
        }
        // "Budi's salary", "gaji Budi": a number or a date cannot be a name, so the name says whose it is.
        if (Current.Possessive || IsValue(Current) && start > 0 && !_separated && _lexemes[start - 1].Columns.Count > 0 && _lexemes[start - 1].Columns.All(c => IsOwner(Current, c.Column)))
            return new(() => Labelled(schema.Find(_draft.From)!, negated));
        if (located && IsTable(Current) && At(1).Number is { } number && !IsTable(At(2)) && At(2).Concept is not (Concept.Data or Concept.Until)
            && KeyColumn(OneTable(Current).Name) is { } key)
        {
            var text = $"{Current.Text} {At(1).Text}";
            _pos += 2;
            return new(() =>
            {
                Notes.Add(new($"'{text}' dibaca sebagai {key.Column} = {number.ToString(CultureInfo.InvariantCulture)}.", $"'{text}' is read as {key.Column} = {number.ToString(CultureInfo.InvariantCulture)}."));
                return new ComparisonExpression(key, negated ? ComparisonOperator.NotEqual : ComparisonOperator.Equal, new NumberLiteral(number));
            });
        }
        _pos = start;
        return null;
    }

    /// <summary>"the 'Finance' department", "the Human Resources department"</summary>
    private bool LabelsTable(out int names)
    {
        names = 0;
        while (At(names).Concept is Concept.Noise)
            names++;
        if (!IsValue(At(names)))
            return false;
        do
            names++;
        while (At(names).IsName || At(names).Concept is Concept.Noise);
        return IsTable(At(names));
    }

    private Condition Labelled(TableInfo table, bool negated)
    {
        var value = Current.Text;
        var column = LabelColumn(table);
        if (column is null)
        {
            var names = string.Join(", ", table.Columns.Where(c => c.Kind == ColumnKind.Text).Select(c => $"{table.Name}.{c.Name}"));
            throw new RequestException(DiagnosticCode.AmbiguousColumn, $"Kolom mana yang berisi '{value}'? Pilihannya: {names}.", $"Which column holds '{value}'? The choices are: {names}.");
        }
        Notes.Add(new($"'{value}' dicari di kolom {column.Table}.{column.Column}.", $"'{value}' is looked up in the column {column.Table}.{column.Column}."));
        return Compare(column, Op.Equal, negated);
    }

    /// <summary>The numeric column that identifies a row of the table, preferably without a join.</summary>
    private ColumnRef? KeyColumn(string table)
    {
        if (table != _draft.From && schema.Keys(_draft.From, table) is [{ Columns: [var link] }])
            return KindOf(new ColumnRef(_draft.From, link.Column)) == ColumnKind.Numeric ? new(_draft.From, link.Column) : null;
        return schema.Find(table)!.Columns.Where(c => c.PrimaryKey).ToList() is [{ Kind: ColumnKind.Numeric } key] ? new(table, key.Name) : null;
    }

    /// <summary>"products that are out of stock", "barang yang tersedia"</summary>
    private Head? StockHead(bool negated)
    {
        // "more than 5 in stock"
        int start = _pos;
        if (ParseOperator() is { Op: <= Op.LessOrEqual } bound && Current.Number is { } number)
        {
            _pos++;
            Accept(Concept.Unit);
            if (Is(Concept.Available) && Current.ImpliedColumn is { } of && ImpliedColumn(of) is { } counted)
            {
                _pos++;
                return new(() => Comparison(counted, bound.Op, new NumberLiteral(number)) is var compared && negated ^ bound.Negated ? AstWalker.Negate(compared) : compared);
            }
        }
        _pos = start;
        if (!Is(Concept.Zero, Concept.Available) || Current.ImpliedColumn is not { } hint || ImpliedColumn(hint) is not { } column)
            return null;
        bool available = Is(Concept.Available) ^ negated;
        _pos++;
        return new(() => Comparison(column, available ? Op.Greater : Op.Equal, new NumberLiteral(0)));
    }

    /// <summary>"yang tinggal di 'Bandung'", "who live in Jakarta": a place is a city, or part of an address.</summary>
    private Head? PlaceHead(bool negated)
    {
        if (!Is(Concept.Resides) || !IsValue(At(1)))
            return null;
        var texts = schema.Find(_draft.From)!.Columns.Where(c => c.Kind == ColumnKind.Text).ToList();
        var cities = texts.Where(c => entities.HasWord(c, "kota")).ToList();
        var addresses = texts.Where(c => entities.HasWord(c, "alamat")).ToList();
        if ((cities.Count > 0 ? cities : addresses) is not [var place])
            return null;
        _pos++;
        return new(() =>
        {
            Notes.Add(new($"'{Current.Text}' dicari di kolom {place.Name}.", $"'{Current.Text}' is looked up in the column {place.Name}."));
            return Compare(new ColumnRef(_draft.From, place.Name), cities.Count > 0 ? Op.Equal : Op.Contains, negated);
        });
    }

    // ---- comparisons ----

    private Head? ComparisonHead()
    {
        int start = _pos;
        // "di kota 'Bandung'", "yang tidak bernama 'Budi'", "who have salaries above 5 million"
        bool negated = false;
        while (Is(Concept.From, Concept.In, Concept.Resides, Concept.Not, Concept.Eq, Concept.Has, Concept.Noise))
        {
            negated |= Is(Concept.Not);
            _pos++;
        }
        // "bagian yang pegawainya bergaji di atas 10 juta": the salary of the pegawai
        if (IsTable(Current) && OneTable(Current) is var owner && owner.Name != _draft.From && At(1).Columns.Where(c => c.Table == owner).ToList() is { Count: > 0 } owned)
        {
            _pos++;
            _lexemes[_pos] = Current with { Columns = owned };
        }
        var operand = ParseOperand();
        bool named = operand is not null;
        if (!named)
        {
            // "gaji lebih dari 5 juta dan kurang dari 10 juta"
            _pos = start;
            negated = false;
            operand = ImpliedOperand();
        }
        if (operand is null || !named && !Fits(operand))
            return UnnamedHead();
        Skip(Concept.Where, Concept.Happened);
        if (named && KindOf(operand) == ColumnKind.Text && Current.Text.Equals("of", StringComparison.OrdinalIgnoreCase) && (IsValue(At(1)) || At(1).IsUnknown) && TakesBareValue())
            _pos++; // "in the city of Jakarta"
        int beforeOperator = _pos;
        if (ParseOperator() is { } op)
        {
            // "who ordered this month and have more than 3 orders": what they have comes next, it is not the date.
            if (!named && op.Op == Op.Present && _lexemes[_pos - 1].Concept is Concept.Has or Concept.HasNo)
                return null;
            // "which cities have more than 2 employees": the cities are the ones that have them
            if (named && op.Op == Op.Present && _lexemes[_pos - 1].Concept == Concept.Has)
            {
                int present = _pos;
                Skip();
                if (IsTable(Current) || AtAdjective() || AtAggregate() || RanksAt(0) || ParseOperator() is not null || Current.Number is not null)
                    return null;
                _pos = present;
            }
            // "names in the 'Finance' department": the value is of the department, not one of the names
            if (op.Op == Op.In && LabelsTable(out _))
                return null;
            // "number of orders in 2025 and 2026" are years, "id in 1, 2" are values
            if (op.Op == Op.In && IsYear(Current) && KindOf(operand) == ColumnKind.Numeric && !(operand is ColumnRef c && entities.HasWord(Info(c), "tahun", "year")))
                return null;
            // "how many products are active", "how many employees does each department have": this is about the rows, not about their number.
            if (operand is AggregateExpression && KindOf(operand) == ColumnKind.Numeric && (op.Op is Op.Equal or Op.NotEqual or Op.In && Current.Number is null && !IsSymbol("(") || op.Op is Op.Null or Op.Present && (!named || operand is AggregateExpression { Function: AggregateFunction.Count })))
                return null;
            // "total of all orders before 2025", "average salary between 2019 and 2021": the time belongs to the rows, not to the total.
            var word = _lexemes[_pos - 1];
            bool aboutTime = KindOf(operand) != ColumnKind.Temporal && (vocabulary.IsTimeOnly(word.Text)
                || operand is AggregateExpression && _showing && _separated && vocabulary.AllowsTime(word.Text) && IsYear(Current));
            if (!aboutTime)
                return new(() => WithPeriod(operand, Compare(operand, op.Op, op.Negated ^ negated)), named ? operand : null);
            _pos = beforeOperator;
        }
        if (!named || !AtValue(operand))
            return null;
        return new(() => Compare(operand, At(1).Concept == Concept.Until ? Op.Range : Op.Equal, negated), operand);
    }

    /// <summary>"total pesanan di atas 1 juta tahun ini": the period is about the rows that were added up.</summary>
    private Condition WithPeriod(Expression operand, Condition condition)
    {
        if (operand is not AggregateExpression { Filter: null } aggregate || aggregate.Table() is not { } table || !Points(table)
            || !HasDates(schema.Find(table)!) || PeriodHead(false, table) is not { } period)
            return condition;
        var filtered = aggregate with { Filter = period.Build() };
        return condition.Map(e => e == aggregate ? filtered : e);
    }

    /// <summary>What "lebih dari 3" is about when nothing is named: what was compared last, the total shown per group, or the last query's condition.</summary>
    private Expression? ImpliedOperand() => _lastOperand
        ?? (_draft.GroupBy.Count > 0 && _draft.Items.Select(i => i.Expression).OfType<AggregateExpression>().ToList() is [var total] ? total : null)
        ?? _draft.Conditions.SelectMany(c => c.Expressions()).LastOrDefault(e => e is ColumnRef c && Info(c) is { IsBoolean: false, Kind: ColumnKind.Numeric or ColumnKind.Temporal });

    /// <summary>In "orders in 2025 above 1000" the last thing compared was a date, and 1000 is none.</summary>
    private bool Fits(Expression operand)
    {
        int start = _pos;
        ParseOperator();
        bool fits = Current.Number is null || KindOf(operand) == ColumnKind.Numeric || KindOf(operand) == ColumnKind.Temporal && IsYear(Current);
        _pos = start;
        return fits;
    }

    /// <summary>"orders above 1 million" means the only amount the table has, "products like 'co'" their name.</summary>
    private Head? UnnamedHead()
    {
        int start = _pos;
        var parsed = ParseOperator();
        if (parsed is { Op: Op.Contains or Op.StartsWith or Op.EndsWith } search && Current.Quoted is not null && LabelColumn(schema.Find(_draft.From)!) is { } label)
        {
            return new(() =>
            {
                Notes.Add(new($"'{Current.Text}' dicari di kolom {label.Column}.", $"'{Current.Text}' is looked up in the column {label.Column}."));
                return Compare(label, search.Op, search.Negated);
            });
        }
        if (parsed is not { Op: Op.Greater or Op.GreaterOrEqual or Op.Less or Op.LessOrEqual or Op.Between } op || vocabulary.IsTimeOnly(_lexemes[_pos - 1].Text)
            || Current.Number is null || IsYear(Current) || IsTable(At(1)) || At(1).Concept is Concept.Data)
        {
            _pos = start;
            return null;
        }
        var amounts = Amounts(_draft.From);
        var said = $"{_lexemes[_pos - 1].Text} {Current.Text}";
        // "lebih dari 3" may as well be about a number of rows.
        if (amounts.Count != 1 || !vocabulary.IsAmount(_lexemes[_pos - 1].Text) && Current.Multiplier == 1)
        {
            var choices = amounts.Count == 0 ? ("", "") : ($" Pilihannya: {string.Join(", ", amounts)}.", $" The choices are: {string.Join(", ", amounts)}.");
            throw new RequestException(DiagnosticCode.MissingValue, $"Kolom mana yang {said}?{choices.Item1}", $"Which column is {said}?{choices.Item2}");
        }
        var column = new ColumnRef(_draft.From, amounts[0]);
        return new(() =>
        {
            Notes.Add(new($"'{said}' dibandingkan dengan kolom {column.Column}.", $"'{said}' is compared with the column {column.Column}."));
            return Compare(column, op.Op, op.Negated);
        });
    }

    private List<string> Amounts(string table) =>
        [.. schema.Find(table)!.Columns.Where(c => c.Kind == ColumnKind.Numeric && !c.IsBoolean && !schema.IsKey(table, c)).Select(c => c.Name)];

    private Expression? ParseOperand()
    {
        Skip();
        if (AtAggregate())
            return ParseAggregate();
        if (Current.Columns.Count > 0)
        {
            var lexeme = Current;
            var column = ParseColumn()!;
            if (Is(Concept.High, Concept.Low) && At(1).Number is null)
                return new AggregateExpression(_lexemes[_pos++].Concept == Concept.High ? AggregateFunction.Max : AggregateFunction.Min, column);
            if (Is(Concept.Avg) && Info(column).Kind == ColumnKind.Numeric)
            {
                _pos++;
                return new AggregateExpression(AggregateFunction.Avg, column);
            }
            return column.Table == _draft.From ? column : Totalled(lexeme, column);
        }
        // "yang pesanannya lebih dari 3": a table compared with a number stands for its rows
        if (!IsTable(Current) || !Countable(OneTable(Current).Name))
            return null;
        int start = _pos;
        var table = TakeTable().Name;
        int after = _pos;
        bool compared = ParseOperator() is { Op: <= Op.LessOrEqual } && Current.Number is not null;
        // "yang nilainya di bawah 60": of the rows looked for, and an amount
        if (compared && table == _draft.From && vocabulary.IsAmount(_lexemes[_pos - 1].Text) && Amounts(table) is [var amount])
        {
            Notes.Add(new($"'{_lexemes[start].Text}' dibaca sebagai kolom {amount}.", $"'{_lexemes[start].Text}' is read as the column {amount}."));
            _pos = after;
            return new ColumnRef(table, amount);
        }
        _pos = compared ? after : start;
        return compared ? CountOf(table) : null;
    }

    /// <summary>"gaji 'Budi'", "email Budi": a number, a date, an address or a phone number does not look like that, so it says whose it is.</summary>
    private bool IsOwner(Lexeme value, ColumnInfo column) => column.Kind != ColumnKind.Text || entities.HasWord(column, "telepon") ? !value.Text.Any(char.IsDigit)
        : entities.HasWord(column, "email") && !value.Text.Contains('@');

    /// <summary>A value directly after a column: "kode bagian 3", "nama 'Budi'", "kota Jakarta", "status dikirim".</summary>
    private bool AtValue(Expression? operand)
    {
        if (operand is null)
            return Current.Number is not null;
        if (Current.Quoted is not null)
            return operand is not ColumnRef asked || !IsOwner(Current, Info(asked));
        if (Current.Number is not null)
            return !IsTable(At(1)) && At(1).Concept is not (Concept.Data or Concept.Top); // "gaji 5 pegawai" is about five rows
        if (operand is ColumnRef c && Current.Values.Any(v => v.Column == Info(c)))
            return true;
        if (KindOf(operand) == ColumnKind.Temporal)
            return PeriodAt(loose: true) is not null;
        if (KindOf(operand) != ColumnKind.Text || !Current.IsUnknown && !IsMonthName(Current))
            return false;
        if (Current.IsName)
            return true;
        // "kotanya semarang" is a city, however close it is to "sekarang". Only a mistyped "kosong" or "mengandung" can stand in its place.
        if (Current.IsUnknown && spelling.Correct(Current.Text) is { } meant && vocabulary.ComparesText(meant))
            throw UnknownWord(Current);
        return TakesBareValue();
    }

    /// <summary>"kotanya jakarta", "di kota bandung", "named ana". In "email domain" and "nama depan" the small word belongs to the column.</summary>
    private bool TakesBareValue()
    {
        int column = _pos - 1;
        while (column > 0 && _lexemes[column].Columns.Count == 0)
            column--;
        var word = _lexemes[column];
        var name = word.Text.Split(' ')[^1].ToLowerInvariant();
        if (name.EndsWith("nya") || vocabulary.IsVerb(name))
            return true;
        var before = _lexemes.Take(column).LastOrDefault(l => l.Concept is not Concept.Noise)?.Concept;
        return !vocabulary.IsQualifier(Current.Text) && (before is Concept.From or Concept.In or Concept.Resides
            || language == Language.Indonesian && (before is Concept.Where or Concept.With || word.Columns.Any(c => c.TableFirst)));
    }

    /// <summary>"bernama Juli", "named june"</summary>
    private bool IsMonthName(Lexeme l) => l.Period is not null && vocabulary.Months.ContainsKey(l.Text.ToLowerInvariant());

    private (Op Op, bool Negated)? ParseOperator()
    {
        int start = _pos;
        // "adalah lebih dari" = "lebih dari"; "bukan 5" and "selain 5" = not equal.
        Skip();
        bool equal = Accept(Concept.Eq);
        Skip();
        bool negated = Accept(Concept.Not, Concept.Except);
        Skip(Concept.Eq);
        if (Is(Concept.From) && (IsComparison(At(1)) || At(1).Concept is Concept.Between || At(1).Number is not null && At(2).Concept != Concept.Until))
        {
            _pos++; // "a salary of 5 million"
            equal |= Current.Number is not null;
        }
        bool number = At(1).Number is not null || At(1).Concept is Concept.Noise && At(2).Number is not null;
        bool value = number || At(1).Quoted is not null || At(1).Period is not null;
        Op? simple = Current.Concept switch
        {
            Concept.Gt => Op.Greater,
            Concept.Lt => Op.Less,
            Concept.Ge => Op.GreaterOrEqual,
            Concept.Le => Op.LessOrEqual,
            Concept.Ne => Op.NotEqual,
            Concept.Between => Op.Between,
            // "in (1, 2)" is a list, "in 2025" a year
            Concept.In when !At(1).IsEntity && !(IsYear(At(1)) && At(2).Symbol != "," && At(2).Concept is not (Concept.And or Concept.Or)) => Op.In,
            Concept.Contains => Op.Contains,
            Concept.StartsWith => Op.StartsWith,
            Concept.EndsWith => Op.EndsWith,
            Concept.IsNull or Concept.IsNotNull => Op.Null,
            Concept.Has or Concept.HasNo when !At(1).IsEntity => Op.Present, // "emailnya belum ada"
            Concept.Available => Op.Present,
            Concept.Zero => Op.Zero,
            Concept.BoundMax or Concept.High when value => Op.LessOrEqual,
            Concept.BoundMin or Concept.Low when value => Op.GreaterOrEqual,
            Concept.Until when value => Op.LessOrEqual,
            Concept.From when number && At(2).Concept is Concept.Until => Op.Range,
            _ => Current.Symbol switch
            {
                "=" => Op.Equal,
                "!=" or "<>" => Op.NotEqual,
                ">" => Op.Greater,
                ">=" => Op.GreaterOrEqual,
                "<" => Op.Less,
                "<=" => Op.LessOrEqual,
                _ => null,
            },
        };
        if (simple is { } op)
        {
            negated ^= Is(Concept.IsNotNull, Concept.Has, Concept.Available);
            _pos++;
            return (op, negated);
        }
        // "is", "are" and "tidak" compare only when something to compare with follows: not in "how many employees are in each ..."
        if ((equal || negated) && (Current.Number is not null || Current.Quoted is not null || Current.Period is not null || Current.IsUnknown || Current.IsEntity
            || Current.Values.Count > 0 || Is(Concept.Avg, Concept.High, Concept.Low, Concept.With)))
            return (negated ? Op.NotEqual : Op.Equal, false);
        _pos = start;
        return null;
    }

    private static Condition Comparison(Expression left, Op op, Expression right) => new ComparisonExpression(left, op switch
    {
        Op.Equal => ComparisonOperator.Equal,
        Op.NotEqual => ComparisonOperator.NotEqual,
        Op.Greater => ComparisonOperator.Greater,
        Op.GreaterOrEqual => ComparisonOperator.GreaterOrEqual,
        Op.Less => ComparisonOperator.Less,
        _ => ComparisonOperator.LessOrEqual,
    }, right);

    private Condition Compare(Expression operand, Op op, bool negated)
    {
        _lastOperand = operand;
        Skip(Concept.With, Concept.From);
        switch (op)
        {
            case Op.Null:
                return NullCheck(operand, negated);
            case Op.Present:
                return operand is ColumnRef present ? Presence(present, negated) : NullCheck(operand, negated);
            case Op.Zero:
                return Comparison(operand, negated ? Op.NotEqual : Op.Equal, new NumberLiteral(0));
            case Op.In:
                return WithoutNulls(new InExpression(operand, ParseList(operand), negated));
        }
        if (operand is ColumnRef { } date && KindOf(date) == ColumnKind.Temporal && op is not (Op.Contains or Op.StartsWith or Op.EndsWith) && PeriodAt(loose: true) is { } period)
        {
            _pos++;
            return ReadPeriod(date, op, negated, period);
        }
        if (op is Op.Between or Op.Range)
            return ParseRange(operand, negated);

        bool like = op is Op.Contains or Op.StartsWith or Op.EndsWith;
        if (like && KindOf(operand) != ColumnKind.Text)
        {
            throw new RequestException(DiagnosticCode.InvalidValue, $"Pencarian teks hanya untuk kolom teks, bukan {operand.Column()?.Column}.",
                $"Text can only be searched in text columns, not in {operand.Column()?.Column}.");
        }
        var values = ReadValues(operand, op, negated, out var together);
        bool negative = negated || op == Op.NotEqual;
        if (values.Count > 2 && !like && !together)
            return WithoutNulls(new InExpression(operand, [.. values.Cast<Literal>()], negative));
        var terms = values.Select(v => like
            ? new LikeExpression(operand, op switch { Op.StartsWith => LikeKind.StartsWith, Op.EndsWith => LikeKind.EndsWith, _ => LikeKind.Contains }, ((StringLiteral)v).Value, negated)
            : negated ? AstWalker.Negate(Comparison(operand, op, v)) : Comparison(operand, op, v));
        return WithoutNulls(LogicalExpression.Combine(negative || together ? LogicalOperator.And : LogicalOperator.Or, terms));
    }

    /// <summary>
    /// "kotanya 'A' atau 'B' dan ...": extra values belong to this column, so they bind tighter than AND. A column has one
    /// value per row, so "'A' dan 'B'" can only mean either of them, and "bukan 'A' atau 'B'" neither.
    /// </summary>
    /// <param name="together">All must hold: a text can contain both words.</param>
    private List<Expression> ReadValues(Expression operand, Op op, bool negated, out bool together)
    {
        var lexemes = new List<Lexeme> { Current };
        var values = new List<Expression>();
        values.AddRange(op == Op.Equal && SplitList(operand, Current) is { } parts ? parts : [ReadValue(operand, op)]);
        bool negative = negated || op == Op.NotEqual;
        together = false;
        while (Is(Concept.Or, Concept.And) && MoreValue(1) || IsSymbol(",") && (MoreValue(1) || At(1).Concept is Concept.Or or Concept.And && MoreValue(2)))
        {
            if (op is not (Op.Equal or Op.NotEqual or Op.Contains or Op.StartsWith or Op.EndsWith))
            {
                throw new RequestException(DiagnosticCode.Ambiguous,
                    $"Arti '{Current.Text} {At(1).Text}' di sini tidak jelas. Tulis kondisinya dengan lengkap.",
                    $"What '{Current.Text} {At(1).Text}' means here is not clear. Write the condition in full.");
            }
            if (IsSymbol(","))
                _pos++;
            var word = Is(Concept.Or, Concept.And) ? Current : null;
            if (word is not null)
                _pos++;
            if (word?.Concept == Concept.And && !negative)
            {
                together = op == Op.Contains;
                if (!together)
                    Notes.Add(new($"'{word.Text}' di antara dua nilai dibaca sebagai salah satu dari keduanya.", $"'{word.Text}' between two values is read as either of them."));
            }
            else if (word?.Concept == Concept.Or && negative)
                Notes.Add(new("Kedua nilai dikecualikan.", "Both values are excluded."));
            lexemes.Add(Current);
            values.Add(ReadValue(operand, op));
        }
        if (lexemes.Count == values.Count)
        {
            for (int i = 0; i < values.Count - 1; i++)
                values[i] = Scaled(values[i], lexemes[i], lexemes[^1]);
        }
        return values;

        bool MoreValue(int offset) => At(offset).Quoted is not null && !IsTable(At(offset + 1))
            || At(offset).Number is not null && !IsTable(At(offset + 1)) && At(offset + 1).Concept is not (Concept.Data or Concept.Top)
            || KindOf(operand) == ColumnKind.Text && At(offset).IsName
            || operand is ColumnRef c && At(offset).Values.Any(v => v.Column == Info(c));
    }

    private Condition ParseRange(Expression operand, bool negated)
    {
        var from = Current;
        var low = ReadLiteral(operand);
        if (!Accept(Concept.And, Concept.Until))
            throw new RequestException(DiagnosticCode.MissingValue, "Rentang nilai belum lengkap. Contoh: gaji antara 3 juta dan 5 juta", "The range is incomplete. For example: salary between 3000 and 5000");
        Skip();
        var to = Current;
        var high = ReadLiteral(operand);
        low = (Literal)Scaled(low, from, to);
        if (low is NumberLiteral { Value: var a } && high is NumberLiteral { Value: var b } && a > b)
        {
            throw new RequestException(DiagnosticCode.InvalidValue, $"Rentang terbalik: {a.ToString(CultureInfo.InvariantCulture)} lebih besar dari {b.ToString(CultureInfo.InvariantCulture)}.",
                $"The range is reversed: {a.ToString(CultureInfo.InvariantCulture)} is larger than {b.ToString(CultureInfo.InvariantCulture)}.");
        }
        return new BetweenExpression(operand, low, high, negated);
    }

    /// <summary>"4 sampai 6 juta" means 4 million: the multiplier belongs to both numbers.</summary>
    private Expression Scaled(Expression value, Lexeme from, Lexeme last)
    {
        if (value is not NumberLiteral { Value: > 0 and < 1000 } n || from.Multiplier != 1 || last.Multiplier == 1)
            return value;
        var scaled = n.Value * last.Multiplier;
        if (scaled > last.Number * 1000)
            return value;
        Notes.Add(new($"'{from.Text}' dibaca sebagai {scaled.ToString("0.####", CultureInfo.InvariantCulture)}, mengikuti '{last.Text}'.",
            $"'{from.Text}' is read as {scaled.ToString("0.####", CultureInfo.InvariantCulture)}, following '{last.Text}'."));
        return new NumberLiteral(scaled);
    }

    /// <summary>"yang masih ada stoknya", "without a salary": nothing of an amount can be 0 as well as NULL.</summary>
    private Condition Presence(ColumnRef column, bool present)
    {
        var info = Info(column);
        if (info.Kind != ColumnKind.Numeric || info.IsBoolean || schema.IsKey(column.Table, info))
            return NullCheck(column, present);
        _lastOperand = column;
        var zero = new NumberLiteral(0);
        if (present)
        {
            Notes.Add(new($"'{column.Column}' ada dibaca sebagai lebih dari 0.", $"Having '{column.Column}' is read as more than 0."));
            return Comparison(column, Op.Greater, zero);
        }
        Notes.Add(new($"'{column.Column}' tidak ada dibaca sebagai 0{(info.Nullable ? " atau NULL" : "")}.", $"Having no '{column.Column}' is read as 0{(info.Nullable ? " or NULL" : "")}."));
        return info.Nullable ? LogicalExpression.Combine(LogicalOperator.Or, new NullCheckExpression(column, false), Comparison(column, Op.Equal, zero)) : Comparison(column, Op.Equal, zero);
    }

    private Condition NullCheck(Expression operand, bool negated)
    {
        _lastOperand = operand;
        if (operand is ColumnRef c)
        {
            var info = Info(c);
            if (info.Kind == ColumnKind.Text)
                Notes.Add(new($"'{c.Column}' kosong dibaca sebagai NULL. Teks kosong ('') adalah nilai yang berbeda.", $"An empty '{c.Column}' is read as NULL. An empty text ('') is a different value."));
            // An empty stock has nothing left, which is 0. "Stoknya null" is what it says.
            else if (info is { Kind: ColumnKind.Numeric, PrimaryKey: false } && (!info.Nullable || entities.HasWord(info, "stok") && !_lexemes[_pos - 1].Text.Contains("null", StringComparison.OrdinalIgnoreCase)))
            {
                Notes.Add(info.Nullable ? new($"'{c.Column}' kosong dibaca sebagai 0.", $"An empty '{c.Column}' is read as 0.")
                    : new($"'{c.Column}' tidak pernah NULL, jadi kosong dibaca sebagai 0.", $"'{c.Column}' is never NULL, so empty is read as 0."));
                return Comparison(c, negated ? Op.NotEqual : Op.Equal, new NumberLiteral(0));
            }
        }
        return new NullCheckExpression(operand, negated);
    }

    /// <summary>In SQL, NULL is neither equal nor unequal to a value, so rows without a value drop out of every "not".</summary>
    private Condition WithoutNulls(Condition condition)
    {
        NoteNulls(condition);
        return condition;
    }

    private void NoteNulls(Condition condition)
    {
        var operand = condition switch
        {
            LogicalExpression l => l.Terms.Select(t => t.Expressions().FirstOrDefault()).Distinct().ToList() is [var same] && l.Terms.All(IsNegative) ? same : null,
            _ when IsNegative(condition) => condition.Expressions().FirstOrDefault(),
            _ => null,
        };
        if (operand is not ColumnRef c)
            return;
        if (Info(c).Nullable)
            Notes.Add(new($"Baris dengan {c.Column} kosong (NULL) tidak ikut ditampilkan.", $"Rows without a {c.Column} (NULL) are not shown."));
        else if (schema.Keys(_draft.From, c.Table) is [{ Columns: [var link] }] && Info(new(_draft.From, link.Column)).Nullable)
            Notes.Add(new($"Baris {_draft.From} tanpa {c.Table} tidak ikut ditampilkan.", $"Rows of {_draft.From} without {c.Table} are not shown."));

        static bool IsNegative(Condition c) =>
            c is ComparisonExpression { Operator: ComparisonOperator.NotEqual } or LikeExpression { Negated: true } or InExpression { Negated: true };
    }

    // ---- values ----

    private List<Literal> ParseList(Expression operand)
    {
        bool parenthesis = IsSymbol("(");
        if (parenthesis)
            _pos++;
        var values = new List<Literal>();
        do
        {
            if (SplitList(operand, Current, always: true) is { } parts)
                values.AddRange(parts.Cast<Literal>());
            else
                values.Add(ReadLiteral(operand));
        }
        while (AcceptSeparator(() => Current.Number is not null && At(1).Concept is not (Concept.Data or Concept.Top) || Current.Quoted is not null
            || KindOf(operand) == ColumnKind.Text && (Current.IsUnknown || Current.Values.Count > 0), Concept.And, Concept.Or));
        if (parenthesis)
        {
            if (!IsSymbol(")"))
                throw NotClosed();
            _pos++;
        }
        return values;
    }

    /// <summary>"1,2" without a space is one number to the tokenizer. For whole numbers it is a list.</summary>
    private List<Expression>? SplitList(Expression operand, Lexeme lexeme, bool always = false)
    {
        if (lexeme.Number is null || lexeme.Multiplier != 1 || !lexeme.Text.Contains(',') || operand is not ColumnRef c)
            return null;
        var parts = lexeme.Text.Split(',');
        if (!always && !(Info(c).IsInteger && parts.Any(p => p.Length < 3)))
            return null;
        _pos++;
        return [.. parts.Select(p => new NumberLiteral(decimal.Parse(p, CultureInfo.InvariantCulture)))];
    }

    private Expression ReadValue(Expression operand, Op op)
    {
        Skip(Concept.With, Concept.From);
        bool compares = op <= Op.LessOrEqual;
        // "di atas rata-rata", "sama dengan gaji tertinggi"
        if (compares && operand is ColumnRef own && KindOf(own) != ColumnKind.Text && ReadTableAggregate(own) is { } aggregate)
            return aggregate;
        // "stok kurang dari stok minimum"
        if (compares && operand is ColumnRef && Current.Columns.Count > 0 && Current.Quoted is null)
        {
            int start = _pos;
            var other = ParseColumn()!;
            if (KindOf(other) == KindOf(operand) && other != operand)
                return other;
            _pos = start;
        }
        return ReadLiteral(operand);
    }

    private TableAggregate? ReadTableAggregate(ColumnRef operand)
    {
        int start = _pos;
        Skip(Concept.All);
        var word = Current;
        AggregateFunction? function = null;
        var column = operand;
        if (Is(Concept.Avg, Concept.High, Concept.Low))
        {
            function = FunctionOf(Current.Concept);
            _pos++;
            Skip(Concept.All, Concept.From);
            if (Current.Columns.Count > 0)
                column = ParseColumn()!;
            else if (IsTable(Current) && OneTable(Current).Name == operand.Table && !IsValue(At(1)))
                _pos++;
        }
        else if (Current.Columns.Count > 0 && At(1).Concept is Concept.Avg or Concept.High or Concept.Low && At(2).Number is null)
        {
            column = ParseColumn()!;
            word = Current;
            function = FunctionOf(Current.Concept);
            _pos++;
        }
        if (function is not { } f || Info(column).Kind != KindOf(operand) || Info(column).Kind == ColumnKind.Temporal && f == AggregateFunction.Avg)
        {
            _pos = start;
            return null;
        }
        Notes.Add(new($"'{word.Text}' dihitung dari semua baris {column.Table}.", $"'{word.Text}' is taken over all rows of {column.Table}."));
        return new(new(f, column));
    }

    private Literal ReadLiteral(Expression operand)
    {
        Skip(Concept.With, Concept.From);
        var kind = KindOf(operand);
        var name = operand.Column()?.Column;
        var lexeme = Current;
        if (End)
        {
            throw new RequestException(DiagnosticCode.MissingValue, $"Nilai untuk {name ?? "jumlah data"} belum ditulis.", $"The value for {name ?? "the number of rows"} is missing.");
        }

        if (kind == ColumnKind.Numeric)
        {
            if (lexeme.Number is not { } number)
            {
                // A word nobody knows is a better thing to report than a type mismatch.
                if (lexeme.IsUnknown && !lexeme.IsName)
                    throw UnknownWord(lexeme);
                throw new RequestException(DiagnosticCode.InvalidValue, $"{(name is null ? "Jumlah data" : $"Kolom {name}")} berisi angka, tetapi nilainya '{lexeme.Text}'.",
                    $"{(name is null ? "The number of rows" : $"The column {name}")} is a number, but the value is '{lexeme.Text}'.");
            }
            _pos++;
            Accept(Concept.Unit);
            if (Current.IsUnknown && vocabulary.TimeUnits.ContainsKey(Current.Text.ToLowerInvariant()))
                _pos++; // "umur di atas 30 tahun"
            if (lexeme.Text.EndsWith("m", StringComparison.OrdinalIgnoreCase) && lexeme.Multiplier == 1_000_000)
                Notes.Add(new($"'{lexeme.Text}' dibaca sebagai {number.ToString("0.####", CultureInfo.InvariantCulture)}.", $"'{lexeme.Text}' is read as {number.ToString("0.####", CultureInfo.InvariantCulture)}."));
            return new NumberLiteral(number);
        }
        if (kind == ColumnKind.Temporal)
        {
            // A period of several days was handled before; this is a day, or a moment with a time.
            if (lexeme.Period is { IsDay: true } day)
            {
                _pos++;
                return new StringLiteral(day.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }
            if (lexeme.Quoted is { } text && char.IsAsciiDigit(text.FirstOrDefault()) && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                _pos++;
                return new StringLiteral(text);
            }
            throw new RequestException(DiagnosticCode.InvalidValue,
                $"Kolom {name} berisi tanggal. Contoh nilainya: 2024-01-31, '31 Januari 2024', 'tahun 2024' atau 'bulan ini'.",
                $"The column {name} is a date. Examples of a value: 2024-01-31, 'January 31, 2024', 'year 2024' or 'this month'.");
        }
        if (operand is ColumnRef c && Info(c).Values is { Count: > 0 } allowed)
            return ReadEnum(c, allowed);
        if (lexeme.Quoted is not null || lexeme.Number is not null)
        {
            _pos++;
            return new StringLiteral(lexeme.Quoted ?? lexeme.Text);
        }
        if (!lexeme.IsUnknown && !IsMonthName(lexeme))
        {
            throw new RequestException(DiagnosticCode.MissingValue,
                $"Nilai untuk {name} tidak jelas pada '{lexeme.Text}'. Tulis nilai teks di antara tanda kutip, misalnya 'Budi'.",
                $"The value for {name} is not clear at '{lexeme.Text}'. Put text values between quotes, for example 'Ana'.");
        }
        // "customer Ana spend": a name goes on only as long as its words have a capital.
        var words = new List<string>();
        while (words.Count == 0 || (Current.IsUnknown || IsMonthName(Current) && char.IsUpper(Current.Text[0])) && !(char.IsUpper(words[0][0]) && char.IsLower(Current.Text[0])))
            words.Add(_lexemes[_pos++].Text);
        var value = string.Join(' ', words);
        Notes.Add(new($"'{value}' dibaca sebagai nilai teks untuk {name}.", $"'{value}' is read as the text value for {name}."));
        return new StringLiteral(value);
    }

    /// <summary>An ENUM column accepts only the values in its definition, so anything else is a mistake worth pointing out.</summary>
    private StringLiteral ReadEnum(ColumnRef column, IReadOnlyList<string> allowed)
    {
        var lexeme = Current;
        var meant = lexeme.Values.FirstOrDefault(v => v.Column == Info(column) && !v.Negated)?.Value as StringLiteral;
        for (int length = 3; meant is null && length > 0; length--)
        {
            var text = string.Join(' ', Enumerable.Range(0, length).Select(i => At(i).Text));
            if (allowed.FirstOrDefault(a => a.Equals(text, StringComparison.OrdinalIgnoreCase)) is not { } value)
                continue;
            _pos += length;
            return new(value);
        }
        if (meant is null)
        {
            var list = string.Join(", ", allowed);
            throw new RequestException(DiagnosticCode.InvalidValue, $"Kolom {column.Column} tidak punya nilai '{lexeme.Text}'. Pilihannya: {list}.",
                $"The column {column.Column} has no value '{lexeme.Text}'. The choices are: {list}.");
        }
        _pos++;
        return meant;
    }
}
