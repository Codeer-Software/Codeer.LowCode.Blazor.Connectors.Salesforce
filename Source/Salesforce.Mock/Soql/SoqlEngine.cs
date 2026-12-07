using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Salesforce.Mock.Soql
{
    /// <summary>照会の結果。Records は 1 行ずつの JSON (応答の records[] の要素)。</summary>
    sealed class SoqlResult
    {
        /// <summary>SELECT COUNT() (件数だけ)。</summary>
        public bool IsCount { get; init; }
        public bool IsAggregate { get; init; }
        public int TotalSize { get; init; }
        public List<string> Records { get; init; } = new();
    }

    /// <summary>
    /// SOQL を解釈して行を返す。名前の解決 (関係名のドット記法・5 段まで)・型の確かめ・実物の制限 (半結合・OFFSET・filterable など) もここ。
    /// 実物の挙動が「不明」のものは <see cref="SalesforceMockOptions"/> に従う。
    /// </summary>
    sealed class SoqlEngine
    {
        public const int MaxSoqlLength = 100_000;
        public const int MaxOffset = 2000;
        public const int MaxRelationshipDepth = 5;
        public const int MaxRelationships = 55;
        public const int MaxSemiJoins = 2;

        static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        static readonly HashSet<string> SemiJoinUnsupported = new(StringComparer.OrdinalIgnoreCase)
        {
            "Task", "Event", "EventAttendee", "Attachment", "Note", "ActivityHistory", "OpenActivity",
        };

        // 多態の参照のドット記法で読める項目 (実物の Name オブジェクトの共通項目の一部)
        static readonly MockField PseudoId = new() { Name = "Id", Label = "Id", Type = MockFieldType.Id, Length = 18 };
        static readonly MockField PseudoName = new() { Name = "Name", Label = "Name", Type = MockFieldType.String, Length = 255 };
        static readonly MockField PseudoType = new() { Name = "Type", Label = "Type", Type = MockFieldType.String, Length = 255 };
        static readonly MockField IntResult = new() { Name = "expr", Label = "expr", Type = MockFieldType.Int };
        static readonly MockField DateResult = new() { Name = "expr", Label = "expr", Type = MockFieldType.Date };

        readonly MockStore _store;
        readonly SalesforceMockOptions _options;
        readonly string _apiVersion;
        readonly HashSet<string> _relationships = new(StringComparer.OrdinalIgnoreCase);

        public SoqlEngine(MockStore store, SalesforceMockOptions options, string apiVersion)
        {
            _store = store;
            _options = options;
            _apiVersion = apiVersion;
        }

        bool TwoValued => _options.NegationMatchesNull;

        // ---------------------------------------------------------------- 入口

        public SoqlResult Execute(string soql)
        {
            if (soql.Length > MaxSoqlLength) throw MockApiException.Malformed($"Query is too long (more than {MaxSoqlLength.ToString(CultureInfo.InvariantCulture)} characters)");
            var query = SoqlParser.Parse(soql);
            if (query.Offset > MaxOffset) throw new MockApiException(400, "NUMBER_OUTSIDE_VALID_RANGE", $"Maximum SOQL offset allowed is {MaxOffset.ToString(CultureInfo.InvariantCulture)}");
            var obj = ResolveObject(query.From);
            CheckLinkFilter(obj, query.Where);
            var where = query.Where == null ? null : CompileWhere(obj, query.Where, new ConditionContext());

            if (query.IsCountQuery)
            {
                if (query.GroupBy.Count > 0) throw MockApiException.Malformed("COUNT() can not be used with GROUP BY (use COUNT(Id))");
                if (query.OrderBy.Count > 0 || query.Offset != null) throw MockApiException.NotSent("ORDER BY / OFFSET with SELECT COUNT()");
                CheckRelationshipCount();
                var count = _store.Rows(obj).Count(r => where == null || where(r) == true);
                if (query.Limit is { } limit) count = Math.Min(count, limit);
                return new SoqlResult { IsCount = true, TotalSize = count };
            }
            var isAggregate = query.GroupBy.Count > 0 || query.Select.Any(e => e.Expr is SoqlFunctionExpr);
            return isAggregate ? ExecuteAggregate(obj, query, where) : ExecuteRows(obj, query, where);
        }

        MockObject ResolveObject(string name)
        {
            var obj = _store.FindObject(name);
            if (obj == null || !obj.Queryable)
                throw new MockApiException(400, "INVALID_TYPE", $"sObject type '{name}' is not supported. If you are attempting to use a custom object, be sure to append the '__c' after the entity name.");
            return obj;
        }

        /// <summary>
        /// ContentDocumentLink の照会は、ContentDocumentId か LinkedEntityId の = か IN (値) の条件が要る (実物の実装上の制限)。
        /// 条件は WHERE のいちばん外か、AND でつないだ中にあること (OR・NOT の中は数えない)。
        /// </summary>
        static void CheckLinkFilter(MockObject obj, SoqlCondition? where)
        {
            if (!string.Equals(obj.Name, "ContentDocumentLink", StringComparison.OrdinalIgnoreCase)) return;
            static bool IsKey(SoqlValueExpr expr)
                => expr is SoqlFieldExpr field && (string.Equals(field.Path, "ContentDocumentId", StringComparison.OrdinalIgnoreCase) || string.Equals(field.Path, "LinkedEntityId", StringComparison.OrdinalIgnoreCase));
            static bool Has(SoqlCondition? condition) => condition switch
            {
                SoqlComparison { Operator: "=" } c => IsKey(c.Left) && c.Right.Kind != SoqlLiteralKind.Null,
                SoqlIn { Not: false } i => IsKey(i.Left),
                SoqlAnd a => a.Items.Any(Has),
                _ => false,
            };
            if (!Has(where))
                throw MockApiException.Malformed("Implementation restriction: ContentDocumentLink requires a filter by a single Id on ContentDocumentId or LinkedEntityId using the equals operator or multiple Id's using the IN operator.");
        }

        void CheckRelationshipCount()
        {
            if (_relationships.Count > MaxRelationships)
                throw MockApiException.Malformed($"A SOQL query can reference at most {MaxRelationships.ToString(CultureInfo.InvariantCulture)} relationships (this query references {_relationships.Count.ToString(CultureInfo.InvariantCulture)})");
        }

        // ---------------------------------------------------------------- 名前の解決

        sealed class BoundPath
        {
            public MockObject Root { get; init; } = null!;
            public List<MockField> Chain { get; } = new();
            public MockField Field { get; set; } = null!;
            /// <summary>多態の参照の先の項目 (Id / Name / Type)。</summary>
            public bool Pseudo { get; set; }
            public string Canonical { get; set; } = string.Empty;
            public bool IsDot => Chain.Count > 0;
            public override string ToString() => Canonical;
        }

        BoundPath Resolve(MockObject root, string path, bool countRelationships = true)
        {
            var segments = path.Split('.');
            if (segments.Length - 1 > MaxRelationshipDepth)
                throw MockApiException.Malformed($"SOQL statements cannot query relationships that are more than {MaxRelationshipDepth.ToString(CultureInfo.InvariantCulture)} levels away: {path}");
            var bound = new BoundPath { Root = root };
            var canonical = new List<string>();
            var current = root;
            for (var i = 0; i < segments.Length - 1; i++)
            {
                var reference = current.FindRelationship(segments[i])
                    ?? throw new MockApiException(400, "INVALID_FIELD", $"Didn't understand relationship '{segments[i]}' in field path. If you are attempting to use a custom relationship, be sure to append the '__r' after the custom relationship name.");
                bound.Chain.Add(reference);
                canonical.Add(reference.RelationshipName!);
                if (countRelationships) _relationships.Add(string.Join(".", canonical));
                if (reference.IsPolymorphic)
                {
                    var last = segments[^1];
                    if (i != segments.Length - 2 || !(last.Equals("Id", StringComparison.OrdinalIgnoreCase) || last.Equals("Name", StringComparison.OrdinalIgnoreCase) || last.Equals("Type", StringComparison.OrdinalIgnoreCase)))
                        throw new MockApiException(400, "INVALID_FIELD", $"No such column '{segments[i + 1]}' on entity 'Name'. Polymorphic relationship '{reference.RelationshipName}' exposes only Id, Name and Type.");
                    bound.Field = last.ToUpperInvariant() switch { "ID" => PseudoId, "NAME" => PseudoName, _ => PseudoType };
                    bound.Pseudo = true;
                    canonical.Add(bound.Field.Name);
                    bound.Canonical = string.Join(".", canonical);
                    return bound;
                }
                current = _store.GetObject(reference.ReferenceTo[0]);
            }
            var field = current.FindField(segments[^1])
                ?? throw new MockApiException(400, "INVALID_FIELD", $"No such column '{segments[^1]}' on entity '{current.Name}'. If you are attempting to use a custom field, be sure to append the '__c' after the custom field name.");
            if (field.Type == MockFieldType.Address) throw MockApiException.NotSent($"the compound field {field.Name} (select its components)");
            bound.Field = field;
            canonical.Add(field.Name);
            bound.Canonical = string.Join(".", canonical);
            return bound;
        }

        /// <summary>行の値。親が無い (どこかの段の参照が空・行が無い) なら null で parentMissing = true。</summary>
        object? Evaluate(BoundPath path, MockRow row, out bool parentMissing)
        {
            parentMissing = false;
            var current = row;
            foreach (var reference in path.Chain)
            {
                if (_store.GetValue(current, reference) is not string id || _store.FindRow(id) is not { } target)
                {
                    parentMissing = true;
                    return null;
                }
                current = target;
            }
            if (path.Pseudo) return PseudoValue(current, path.Field);
            return _store.GetValue(current, path.Field);
        }

        object? Evaluate(BoundPath path, MockRow row) => Evaluate(path, row, out _);

        object? PseudoValue(MockRow row, MockField pseudo)
            => pseudo == PseudoId ? row.Id : pseudo == PseudoType ? row.Object.Name : row.Object.NameFieldOrNull is { } name ? _store.GetValue(row, name) : null;

        // ---------------------------------------------------------------- 条件

        sealed class ConditionContext
        {
            public bool UnderOr { get; set; }
            public bool UnderNot { get; set; }
            public bool InSubquery { get; set; }
            public int SemiJoins { get; set; }
        }

        sealed class Operand<T>
        {
            public Func<T, object?> Get { get; init; } = null!;
            /// <summary>親の無い行か (ドット記法の列だけ。それ以外は null)。</summary>
            public Func<T, bool>? IsParentMissing { get; init; }
            public MockField Field { get; init; } = null!;
            public string Display { get; init; } = string.Empty;
        }

        Func<MockRow, bool?> CompileWhere(MockObject obj, SoqlCondition condition, ConditionContext context)
        {
            Operand<MockRow> Bind(SoqlValueExpr expr)
            {
                if (expr is SoqlFunctionExpr f)
                {
                    if (f.IsAggregate) throw MockApiException.Malformed($"Aggregate functions are not allowed in WHERE: {f}");
                    throw MockApiException.NotSent($"the function {f.Name}() in WHERE");
                }
                var path = Resolve(obj, ((SoqlFieldExpr)expr).Path, countRelationships: !context.InSubquery);
                if (!path.Field.Filterable) throw new MockApiException(400, "INVALID_FIELD", $"field '{path.Canonical}' can not be filtered in a query call");
                return new Operand<MockRow>
                {
                    Get = row => Evaluate(path, row),
                    IsParentMissing = path.Chain.Count == 0 ? null : row => { Evaluate(path, row, out var missing); return missing; },
                    Field = path.Field,
                    Display = path.Canonical,
                };
            }
            return Compile(condition, Bind, context, (semi, ctx) => CompileSemiJoin(obj, semi, ctx));
        }

        Func<T, bool?> Compile<T>(SoqlCondition condition, Func<SoqlValueExpr, Operand<T>> bind, ConditionContext context, Func<SoqlSemiJoin, ConditionContext, Func<T, bool?>>? semiJoin)
        {
            switch (condition)
            {
                case SoqlAnd and:
                {
                    var items = and.Items.Select(e => Compile(e, bind, context, semiJoin)).ToList();
                    return x =>
                    {
                        var unknown = false;
                        foreach (var item in items)
                        {
                            var r = item(x);
                            if (r == false) return false;
                            if (r == null) unknown = true;
                        }
                        return unknown ? null : true;
                    };
                }
                case SoqlOr or:
                {
                    var saved = context.UnderOr;
                    context.UnderOr = true;
                    var items = or.Items.Select(e => Compile(e, bind, context, semiJoin)).ToList();
                    context.UnderOr = saved;
                    return x =>
                    {
                        var unknown = false;
                        foreach (var item in items)
                        {
                            var r = item(x);
                            if (r == true) return true;
                            if (r == null) unknown = true;
                        }
                        return unknown ? null : false;
                    };
                }
                case SoqlNot not:
                {
                    var saved = context.UnderNot;
                    context.UnderNot = true;
                    var inner = Compile(not.Inner, bind, context, semiJoin);
                    context.UnderNot = saved;
                    return x => inner(x) is { } r ? !r : null;
                }
                case SoqlComparison comparison:
                    return CompileComparison(bind(comparison.Left), comparison.Operator, comparison.Right);
                case SoqlLike like:
                    return CompileLike(bind(like.Left), like.Pattern);
                case SoqlIn list:
                    return CompileIn(bind(list.Left), list);
                case SoqlSemiJoin semi:
                    if (semiJoin == null) throw MockApiException.Malformed("Semi join sub-selects are not allowed here");
                    return semiJoin(semi, context);
            }
            throw new InvalidOperationException(condition.GetType().Name);
        }

        static string FilterTypeName(MockField field) => field.Type switch
        {
            MockFieldType.Boolean => "boolean",
            MockFieldType.Int or MockFieldType.Long or MockFieldType.Double or MockFieldType.Currency or MockFieldType.Percent => "double",
            MockFieldType.Date => "date",
            MockFieldType.DateTime => "dateTime",
            MockFieldType.Time => "time",
            MockFieldType.Id or MockFieldType.Reference => "id",
            _ => "string",
        };

        static MockApiException InvalidLiteral(MockField field, string display)
            => new(400, "INVALID_FIELD", $"value of filter criterion for field '{display}' must be of type {FilterTypeName(field)} and should {(field.IsText ? "" : "not ")}be enclosed in quotes");

        /// <summary>リテラルを列の型の値にする。型が合わなければ INVALID_FIELD (date の列に日時・文字の列に引用符なしの値なども)。'' は null。</summary>
        static object? ConvertLiteral(SoqlLiteral literal, MockField field, string display)
        {
            if (literal.Kind == SoqlLiteralKind.Null) return null;
            if (field.IsText)
            {
                if (literal.Kind != SoqlLiteralKind.String) throw InvalidLiteral(field, display);
                var text = (string)literal.Value!;
                if (text.Length == 0) return null;
                if (field.IsIdLike) return MockValues.NormalizeId(text) ?? throw new MockApiException(400, "INVALID_QUERY_FILTER_OPERATOR", $"invalid ID field: {text}");
                return text;
            }
            var expected = field.Type switch
            {
                MockFieldType.Boolean => SoqlLiteralKind.Boolean,
                MockFieldType.Date => SoqlLiteralKind.Date,
                MockFieldType.DateTime => SoqlLiteralKind.DateTime,
                MockFieldType.Time => SoqlLiteralKind.Time,
                _ => SoqlLiteralKind.Number,
            };
            if (literal.Kind != expected) throw InvalidLiteral(field, display);
            return literal.Value;
        }

        static MockApiException InvalidOperator(string op, MockField field, string display)
            => new(400, "INVALID_QUERY_FILTER_OPERATOR", $"invalid operator on {field.TypeName} field: {op} ({display})");

        Func<T, bool?> CompileComparison<T>(Operand<T> operand, string op, SoqlLiteral literal)
        {
            var field = operand.Field;
            if (op is "<" or "<=" or ">" or ">=" && field.Type is MockFieldType.Boolean or MockFieldType.Picklist or MockFieldType.MultiPicklist)
                throw InvalidOperator(op, field, operand.Display);
            var value = ConvertLiteral(literal, field, operand.Display);
            var get = operand.Get;
            var isBoolean = field.Type == MockFieldType.Boolean;
            var twoValued = TwoValued;
            switch (op)
            {
                case "=":
                    if (value == null) return isBoolean ? x => get(x) is not true : x => get(x) == null;
                    return x => get(x) is { } v ? MockValues.AreEqual(field, v, value) : twoValued ? false : null;
                case "!=":
                {
                    //親の無い行での != は切り替え (NotEqualMatchesMissingParent): 合うか、null の値として扱うか
                    var missing = _options.NotEqualMatchesMissingParent ? operand.IsParentMissing : null;
                    if (value == null) return isBoolean ? x => get(x) is true : x => get(x) != null || missing?.Invoke(x) == true;
                    return x => get(x) is { } v ? !MockValues.AreEqual(field, v, value) : missing?.Invoke(x) == true || twoValued ? true : null;
                }
                default:
                    if (value == null) return _ => false;
                    return x =>
                    {
                        if (get(x) is not { } v) return twoValued ? false : null;
                        var c = MockValues.Compare(field, v, value);
                        return op switch { "<" => c < 0, "<=" => c <= 0, ">" => c > 0, _ => c >= 0 };
                    };
            }
        }

        Func<T, bool?> CompileLike<T>(Operand<T> operand, SoqlLiteral pattern)
        {
            var field = operand.Field;
            if (!field.IsLikeable) throw InvalidOperator("LIKE", field, operand.Display);
            var options = RegexOptions.Singleline | RegexOptions.CultureInvariant | (field.CompareOrdinal ? RegexOptions.None : RegexOptions.IgnoreCase);
            var regex = new Regex(pattern.LikeRegex!, options);
            var get = operand.Get;
            var twoValued = TwoValued;
            return x => get(x) is string s ? regex.IsMatch(s) : twoValued ? false : null;
        }

        Func<T, bool?> CompileIn<T>(Operand<T> operand, SoqlIn list)
        {
            var field = operand.Field;
            if (field.Type == MockFieldType.MultiPicklist) throw InvalidOperator(list.Not ? "NOT IN" : "IN", field, operand.Display);
            var values = list.Values.Select(e => ConvertLiteral(e, field, operand.Display)).ToList();
            var hasNull = values.Any(e => e == null);
            var nonNull = values.Where(e => e != null).Select(e => e!).ToList();
            var get = operand.Get;
            var twoValued = TwoValued;
            var not = list.Not;
            return x =>
            {
                if (get(x) is not { } v)
                {
                    if (hasNull) return !not;
                    return twoValued ? not : null;
                }
                var found = nonNull.Any(e => MockValues.AreEqual(field, v, e));
                return not ? !found : found;
            };
        }

        Func<MockRow, bool?> CompileSemiJoin(MockObject outer, SoqlSemiJoin semi, ConditionContext context)
        {
            if (context.InSubquery) throw MockApiException.Malformed("Nesting of semi join sub-selects is not supported");
            if (context.UnderOr) throw MockApiException.Malformed("Semi join sub-selects are not allowed with the 'OR' operator");
            if (context.UnderNot) throw MockApiException.Malformed("Semi join sub-selects are not allowed with the 'NOT' operator (use NOT IN)");
            if (++context.SemiJoins > MaxSemiJoins) throw MockApiException.Malformed($"Maximum {MaxSemiJoins.ToString(CultureInfo.InvariantCulture)} semi join sub-selects are allowed");

            if (semi.Left is not SoqlFieldExpr leftExpr || leftExpr.Path.Contains('.'))
                throw MockApiException.Malformed("The left operand of a semi join must be an Id or a reference field of the queried object (no relationship path)");
            var left = Resolve(outer, leftExpr.Path);
            if (!left.Field.IsIdLike) throw MockApiException.Malformed($"The left operand of a semi join must be an Id or a reference field: {left.Canonical}");

            var sub = semi.Subquery;
            var inner = ResolveObject(sub.From);
            CheckLinkFilter(inner, sub.Where);
            if (inner == outer) throw MockApiException.Malformed("The inner and outer selects should not be on the same object type");
            if (SemiJoinUnsupported.Contains(inner.Name) || inner.Name.EndsWith("Tag", StringComparison.Ordinal))
                throw MockApiException.Malformed($"Entity '{inner.Name}' is not supported for semi join inner selects");
            if (sub.IsCountQuery || sub.Select.Count != 1 || sub.GroupBy.Count > 0 || sub.Having != null || sub.OrderBy.Count > 0 || sub.Limit != null || sub.Offset != null)
                throw MockApiException.Malformed("The inner select of a semi join must select exactly one Id or reference field, without COUNT / GROUP BY / ORDER BY / LIMIT / OFFSET");
            if (sub.Select[0].Expr is not SoqlFieldExpr innerExpr || innerExpr.Path.Contains('.') || sub.Select[0].Alias != null)
                throw MockApiException.Malformed("The inner select of a semi join must select an Id or a reference field without a relationship path");
            var innerField = Resolve(inner, innerExpr.Path, countRelationships: false);
            if (!innerField.Field.IsIdLike) throw MockApiException.Malformed($"The inner select of a semi join must select an Id or a reference field: {innerField.Canonical}");

            var leftTargets = left.Field.Type == MockFieldType.Id ? new[] { outer.Name } : left.Field.ReferenceTo.ToArray();
            var innerTargets = innerField.Field.Type == MockFieldType.Id ? new[] { inner.Name } : innerField.Field.ReferenceTo.ToArray();
            if (!leftTargets.Intersect(innerTargets, StringComparer.OrdinalIgnoreCase).Any())
                throw MockApiException.Malformed($"The semi join field {left.Canonical} and the inner select field {inner.Name}.{innerField.Canonical} refer to different object types");

            var innerWhere = sub.Where == null ? null : CompileWhere(inner, sub.Where, new ConditionContext { InSubquery = true });
            HashSet<string>? set = null;
            HashSet<string> Values()
            {
                if (set != null) return set;
                set = new HashSet<string>(StringComparer.Ordinal);
                foreach (var row in _store.Rows(inner))
                {
                    if (innerWhere != null && innerWhere(row) != true) continue;
                    if (_store.GetValue(row, innerField.Field) is string v) set.Add(v);
                }
                return set;
            }
            var not = semi.Not;
            var antiNull = _options.AntiJoinMatchesNullLeft;
            return row =>
            {
                if (_store.GetValue(row, left.Field) is not string v) return not && antiNull;
                var contains = Values().Contains(v);
                return not ? !contains : contains;
            };
        }

        // ---------------------------------------------------------------- 行の照会

        SoqlResult ExecuteRows(MockObject obj, SoqlQuery query, Func<MockRow, bool?>? where)
        {
            var select = new List<BoundPath>();
            foreach (var item in query.Select)
            {
                if (item.Alias != null) throw MockApiException.Malformed($"Only aggregate expressions use field aliasing: {item.Alias}");
                var path = Resolve(obj, ((SoqlFieldExpr)item.Expr).Path);
                if (select.Any(e => string.Equals(e.Canonical, path.Canonical, StringComparison.OrdinalIgnoreCase)))
                    throw MockApiException.Malformed($"duplicate field selected: {path.Canonical}");
                select.Add(path);
            }
            var order = new List<(BoundPath Path, SoqlOrderItem Item)>();
            foreach (var item in query.OrderBy)
            {
                if (item.Expr is not SoqlFieldExpr fieldExpr) throw MockApiException.Malformed($"Ordered field must be grouped or aggregated: {item.Expr}");
                var path = Resolve(obj, fieldExpr.Path);
                if (!path.Field.Sortable) throw new MockApiException(400, "INVALID_FIELD", $"field '{path.Canonical}' can not be sorted in a query call");
                order.Add((path, item));
            }
            CheckRelationshipCount();

            var rows = _store.Rows(obj).Where(r => where == null || where(r) == true).ToList();
            if (order.Count > 0)
            {
                var keyed = rows.Select(r => (Row: r, Keys: order.Select(o => (Value: Evaluate(o.Path, r, out var missing), Missing: missing)).ToArray())).ToList();
                var comparer = Comparer<(MockRow Row, (object? Value, bool Missing)[] Keys)>.Create((a, b) =>
                {
                    for (var i = 0; i < order.Count; i++)
                    {
                        var c = CompareOrderKey(order[i].Path.Field, order[i].Item, order[i].Path.IsDot, a.Keys[i], b.Keys[i]);
                        if (c != 0) return c;
                    }
                    return 0;
                });
                rows = keyed.OrderBy(e => e, comparer).Select(e => e.Row).ToList();
            }
            IEnumerable<MockRow> paged = rows;
            if (query.Offset is { } offset) paged = paged.Skip(offset);
            if (query.Limit is { } limit) paged = paged.Take(limit);

            var plan = BuildPlan(select);
            var records = paged.Select(r => WriteRecord(r, plan)).ToList();
            return new SoqlResult { TotalSize = records.Count, Records = records };
        }

        int CompareOrderKey(MockField field, SoqlOrderItem item, bool isDot, (object? Value, bool Missing) a, (object? Value, bool Missing) b)
        {
            if (isDot && _options.NullsLastIgnoredOnParentField && (a.Missing || b.Missing))
            {
                if (a.Missing && b.Missing) return 0;
                return a.Missing ? -1 : 1;
            }
            return CompareWithNulls(field, item.Descending, item.NullsFirst, a.Value, b.Value);
        }

        /// <summary>空の位置: 書いていなければ先頭 (実物の既定)。向きで空の位置は変わらない。</summary>
        static int CompareWithNulls(MockField field, bool descending, bool? nullsFirst, object? a, object? b)
        {
            if (a == null && b == null) return 0;
            var first = nullsFirst ?? true;
            if (a == null) return first ? -1 : 1;
            if (b == null) return first ? 1 : -1;
            var c = MockValues.Compare(field, a, b);
            return descending ? -c : c;
        }

        // ---------------------------------------------------------------- 応答の行

        sealed class PlanNode
        {
            public List<PlanEntry> Entries { get; } = new();
        }

        sealed class PlanEntry
        {
            public string Key { get; init; } = string.Empty;
            public MockField? Field { get; init; }
            public bool Pseudo { get; init; }
            public MockField? Reference { get; init; }
            public PlanNode? Child { get; init; }
        }

        static PlanNode BuildPlan(List<BoundPath> select)
        {
            var root = new PlanNode();
            foreach (var path in select)
            {
                var node = root;
                foreach (var reference in path.Chain)
                {
                    var entry = node.Entries.FirstOrDefault(e => e.Reference == reference);
                    if (entry == null)
                    {
                        entry = new PlanEntry { Key = reference.RelationshipName!, Reference = reference, Child = new PlanNode() };
                        node.Entries.Add(entry);
                    }
                    node = entry.Child!;
                }
                node.Entries.Add(new PlanEntry { Key = path.Field.Name, Field = path.Field, Pseudo = path.Pseudo });
            }
            return root;
        }

        string WriteRecord(MockRow row, PlanNode plan)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream, WriterOptions)) WriteNode(w, row, plan, polymorphic: false);
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        void WriteNode(Utf8JsonWriter w, MockRow row, PlanNode node, bool polymorphic)
        {
            w.WriteStartObject();
            w.WriteStartObject("attributes");
            w.WriteString("type", polymorphic ? "Name" : row.Object.Name);
            w.WriteString("url", $"/services/data/v{_apiVersion}/sobjects/{row.Object.Name}/{row.Id}");
            w.WriteEndObject();
            foreach (var entry in node.Entries)
            {
                if (entry.Field != null)
                {
                    w.WritePropertyName(entry.Key);
                    MockValues.WriteJson(w, entry.Field, entry.Pseudo ? PseudoValue(row, entry.Field) : _store.GetValue(row, entry.Field), _options);
                    continue;
                }
                var parent = _store.GetValue(row, entry.Reference!) is string id ? _store.FindRow(id) : null;
                if (parent == null)
                {
                    if (_options.OmitNullParent) continue;
                    w.WritePropertyName(entry.Key);
                    w.WriteNullValue();
                    continue;
                }
                w.WritePropertyName(entry.Key);
                WriteNode(w, parent, entry.Child!, entry.Reference!.IsPolymorphic);
            }
            w.WriteEndObject();
        }

        // ---------------------------------------------------------------- 集計

        sealed class GroupExpr
        {
            public string Canonical { get; init; } = string.Empty;
            public bool IsFunction { get; init; }
            public MockField ResultField { get; init; } = null!;
            public Func<MockRow, object?> Get { get; init; } = null!;
        }

        sealed class AggregateSpec
        {
            public string Function { get; init; } = string.Empty;
            public BoundPath Path { get; init; } = null!;
            public MockField ResultField { get; init; } = null!;
        }

        sealed class Group
        {
            public object?[] Keys { get; init; } = Array.Empty<object?>();
            public List<MockRow> Rows { get; } = new();
            public Dictionary<AggregateSpec, object?> Cache { get; } = new();
        }

        sealed class KeyComparer : IEqualityComparer<object[]>
        {
            public bool Equals(object[]? x, object[]? y) => x!.SequenceEqual(y!);
            public int GetHashCode(object[] obj)
            {
                var hash = new HashCode();
                foreach (var e in obj) hash.Add(e);
                return hash.ToHashCode();
            }
        }

        GroupExpr BindGroupExpr(MockObject obj, SoqlValueExpr expr)
        {
            if (expr is SoqlFieldExpr fieldExpr)
            {
                var path = Resolve(obj, fieldExpr.Path);
                if (!path.Field.Groupable) throw MockApiException.Malformed($"field '{path.Canonical}' can not be grouped in a query call");
                return new GroupExpr { Canonical = path.Canonical, ResultField = path.Field, Get = row => Evaluate(path, row) };
            }
            var function = (SoqlFunctionExpr)expr;
            if (function.Name is not ("DAY_ONLY" or "HOUR_IN_DAY")) throw MockApiException.Malformed($"Aggregate functions are not allowed in GROUP BY: {function}");
            var arg = Resolve(obj, function.Argument!.Path);
            if (arg.Field.Type != MockFieldType.DateTime) throw MockApiException.Malformed($"{function.Name}() accepts only a datetime field: {arg.Canonical}");
            var day = function.Name == "DAY_ONLY";
            return new GroupExpr
            {
                Canonical = $"{function.Name}({arg.Canonical})",
                IsFunction = true,
                ResultField = day ? DateResult : IntResult,
                Get = row => Evaluate(arg, row) is DateTime dt ? (day ? DateOnly.FromDateTime(dt) : (object)dt.Hour) : null,
            };
        }

        AggregateSpec BindAggregate(MockObject obj, SoqlFunctionExpr function)
        {
            if (function.Argument == null) throw MockApiException.Malformed("COUNT() must be the only element in the SELECT list (use COUNT(Id) with other elements)");
            var path = Resolve(obj, function.Argument.Path);
            var field = path.Field;
            switch (function.Name)
            {
                case "COUNT":
                    if (path.IsDot || field.Type != MockFieldType.Id) throw MockApiException.NotSent($"COUNT({path.Canonical}) (use COUNT(Id))");
                    return new AggregateSpec { Function = function.Name, Path = path, ResultField = IntResult };
                case "SUM":
                case "AVG":
                    if (!field.IsNumeric || !field.Aggregatable) throw MockApiException.Malformed($"field {path.Canonical} does not support aggregate operator {function.Name}");
                    return new AggregateSpec { Function = function.Name, Path = path, ResultField = field };
                default:
                    if (!field.Aggregatable || field.Type is MockFieldType.Boolean or MockFieldType.Time or MockFieldType.MultiPicklist)
                        throw MockApiException.Malformed($"field {path.Canonical} does not support aggregate operator {function.Name}");
                    return new AggregateSpec { Function = function.Name, Path = path, ResultField = function.Name == "COUNT_DISTINCT" ? IntResult : field };
            }
        }

        object? Compute(AggregateSpec spec, Group group)
        {
            if (group.Cache.TryGetValue(spec, out var cached)) return cached;
            object? result;
            if (spec.Function == "COUNT")
            {
                result = group.Rows.Count;
            }
            else
            {
                var values = group.Rows.Select(r => Evaluate(spec.Path, r)).Where(v => v != null).Select(v => v!).ToList();
                result = spec.Function switch
                {
                    "COUNT_DISTINCT" => values.Select(v => MockValues.KeyOf(spec.Path.Field, v)).Distinct().Count(),
                    "SUM" => values.Count == 0 ? null : values.Cast<decimal>().Sum(),
                    "AVG" => values.Count == 0 ? null : values.Cast<decimal>().Sum() / values.Count,
                    "MIN" => values.Count == 0 ? null : values.Aggregate((a, b) => MockValues.Compare(spec.Path.Field, a, b) <= 0 ? a : b),
                    _ => values.Count == 0 ? null : values.Aggregate((a, b) => MockValues.Compare(spec.Path.Field, a, b) >= 0 ? a : b),
                };
            }
            group.Cache[spec] = result;
            return result;
        }

        /// <summary>集計の照会の項目 (グループの値か集計の値) を、グループに対する値にする。別名は使えない (実物も SELECT の別名を HAVING / ORDER BY に書けない前提)。</summary>
        Operand<Group> BindGroupOperand(MockObject obj, SoqlValueExpr expr, List<GroupExpr> groupBy, HashSet<string> aliases, string clause)
        {
            if (expr is SoqlFunctionExpr function && function.IsAggregate)
            {
                var spec = BindAggregate(obj, function);
                return new Operand<Group> { Get = g => Compute(spec, g), Field = spec.ResultField, Display = function.ToString() };
            }
            string canonical;
            if (expr is SoqlFieldExpr fieldExpr)
            {
                BoundPath path;
                try
                {
                    path = Resolve(obj, fieldExpr.Path);
                }
                catch (MockApiException) when (aliases.Contains(fieldExpr.Path))
                {
                    throw MockApiException.Malformed($"An alias can not be used in {clause}: {fieldExpr.Path}");
                }
                canonical = path.Canonical;
            }
            else
            {
                var f = (SoqlFunctionExpr)expr;
                if (f.Name is not ("DAY_ONLY" or "HOUR_IN_DAY")) throw MockApiException.NotSent($"the function {f.Name}()");
                canonical = $"{f.Name}({Resolve(obj, f.Argument!.Path).Canonical})";
            }
            var index = groupBy.FindIndex(g => string.Equals(g.Canonical, canonical, StringComparison.OrdinalIgnoreCase));
            if (index < 0) throw MockApiException.Malformed($"{(clause == "ORDER BY" ? "Ordered field" : "Field")} must be grouped or aggregated: {canonical}");
            var group = groupBy[index];
            return new Operand<Group> { Get = g => g.Keys[index], Field = group.ResultField, Display = canonical };
        }

        SoqlResult ExecuteAggregate(MockObject obj, SoqlQuery query, Func<MockRow, bool?>? where)
        {
            var groupBy = query.GroupBy.Select(e => BindGroupExpr(obj, e)).ToList();
            var aliases = new HashSet<string>(query.Select.Where(e => e.Alias != null).Select(e => e.Alias!), StringComparer.OrdinalIgnoreCase);
            var columns = new List<(string Key, Operand<Group> Operand)>();
            var exprIndex = 0;
            foreach (var item in query.Select)
            {
                string key;
                Operand<Group> operand;
                if (item.Expr is SoqlFieldExpr fieldExpr)
                {
                    operand = BindGroupOperand(obj, fieldExpr, groupBy, new HashSet<string>(), "SELECT");
                    key = item.Alias ?? Resolve(obj, fieldExpr.Path, countRelationships: false).Field.Name;
                }
                else
                {
                    var function = (SoqlFunctionExpr)item.Expr;
                    operand = BindGroupOperand(obj, function, groupBy, new HashSet<string>(), "SELECT");
                    key = item.Alias ?? "expr" + (exprIndex++).ToString(CultureInfo.InvariantCulture);
                }
                if (columns.Any(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))) throw MockApiException.Malformed($"duplicate alias: {key}");
                columns.Add((key, operand));
            }
            var having = query.Having == null ? null
                : Compile(query.Having, e => BindGroupOperand(obj, e, groupBy, aliases, "HAVING"), new ConditionContext(), null);
            var order = query.OrderBy.Select(e => (Operand: BindGroupOperand(obj, e.Expr, groupBy, aliases, "ORDER BY"), Item: e)).ToList();
            CheckRelationshipCount();

            var rows = _store.Rows(obj).Where(r => where == null || where(r) == true).ToList();
            var groups = new List<Group>();
            if (groupBy.Count == 0)
            {
                if (rows.Count > 0 || !_options.EmptyAggregateReturnsNoRow)
                {
                    var single = new Group();
                    single.Rows.AddRange(rows);
                    groups.Add(single);
                }
            }
            else
            {
                var map = new Dictionary<object[], Group>(new KeyComparer());
                foreach (var row in rows)
                {
                    var values = groupBy.Select(g => g.Get(row)).ToArray();
                    //文字の値のまとめ方は切り替え (GroupByCaseSensitive): 大文字小文字だけ違う値を別のグループにするか、比較と同じ規則で 1 つにするか
                    var key = values.Select((v, i) => _options.GroupByCaseSensitive && v is string ? v : MockValues.KeyOf(groupBy[i].ResultField, v)).ToArray();
                    if (!map.TryGetValue(key, out var group))
                    {
                        group = new Group { Keys = values };
                        map[key] = group;
                        groups.Add(group);
                    }
                    group.Rows.Add(row);
                }
            }
            if (having != null) groups = groups.Where(g => having(g) == true).ToList();
            if (order.Count > 0)
            {
                var keyed = groups.Select(g => (Group: g, Keys: order.Select(o => o.Operand.Get(g)).ToArray())).ToList();
                var comparer = Comparer<(Group Group, object?[] Keys)>.Create((a, b) =>
                {
                    for (var i = 0; i < order.Count; i++)
                    {
                        var c = CompareWithNulls(order[i].Operand.Field, order[i].Item.Descending, order[i].Item.NullsFirst, a.Keys[i], b.Keys[i]);
                        if (c != 0) return c;
                    }
                    return 0;
                });
                groups = keyed.OrderBy(e => e, comparer).Select(e => e.Group).ToList();
            }
            IEnumerable<Group> paged = groups;
            if (query.Offset is { } offset) paged = paged.Skip(offset);
            if (query.Limit is { } limit) paged = paged.Take(limit);

            var records = new List<string>();
            foreach (var group in paged)
            {
                using var stream = new MemoryStream();
                using (var w = new Utf8JsonWriter(stream, WriterOptions))
                {
                    w.WriteStartObject();
                    w.WriteStartObject("attributes");
                    w.WriteString("type", "AggregateResult");
                    w.WriteEndObject();
                    foreach (var (key, operand) in columns)
                    {
                        w.WritePropertyName(key);
                        MockValues.WriteJson(w, operand.Field, operand.Get(group), _options);
                    }
                    w.WriteEndObject();
                }
                records.Add(Encoding.UTF8.GetString(stream.ToArray()));
            }
            return new SoqlResult { IsAggregate = query.GroupBy.Count > 0, TotalSize = records.Count, Records = records };
        }
    }
}
