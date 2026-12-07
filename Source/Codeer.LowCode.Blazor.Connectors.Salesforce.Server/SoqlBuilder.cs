using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Globalization;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Server
{
    /// <summary>
    /// 本体が渡す問い合わせ (ConnectorSelectQuery / ConnectorAggregateQuery・条件は ConnectorCondition の木) を、Salesforce の SOQL で実行する計画
    /// (<see cref="SoqlRead"/> / <see cref="SoqlAggregate"/>) にする。
    /// 親への関係で書ける結合は関係名のドット記法の列にし、書けない結合と一覧をまたぐ条件 (exists) は、別の表を読んで集めた値との一致 (<see cref="InSetNode"/>) に置き換える
    /// (exists のうち SOQL の副照会で書ける形には、その書き方も添える)。
    /// 表せない形は <see cref="SalesforceException"/> で断る (条件を落として続けない)。SOQL に書く名前は、ここで定義から引いたものだけ。
    /// </summary>
    static class SoqlBuilder
    {
        /// <summary>主表の照会の単位の名前。</summary>
        internal const string MainUnit = "";

        /// <summary>親へのドット記法の段数の上限 (Salesforce の制限)。</summary>
        internal const int MaxRelationshipDepth = 5;

        /// <summary>1 つの照会に書ける親への関係の数の上限 (Salesforce の制限)。</summary>
        internal const int MaxRelationships = 55;

        //結合の別名 (本体の JoinId) が指す表: どの照会の単位の、どの関係の先か
        sealed class Place
        {
            public string Unit = MainUnit;
            /// <summary>その単位の表からの関係名の並び ("Account.Owner")。単位の表そのものなら空。</summary>
            public string Prefix = string.Empty;
            public SalesforceTableDefinition Definition = new();
            public List<SoqlColumn> Parents = new();
        }

        /// <summary>主表と結合 (本体の ConnectorRowSource の表の部分)。</summary>
        internal sealed class Scope
        {
            public string Table = string.Empty;
            public SalesforceTableDefinition Definition = new();
            /// <summary>メモリで突き合わせる結合 (結合の元が先)。</summary>
            public List<SoqlJoin> Joins = new();

            readonly Dictionary<string, Place> _places = new(StringComparer.Ordinal);
            readonly Dictionary<(string Unit, string Path), SoqlColumn> _columns = new();
            readonly Dictionary<string, HashSet<string>> _relationships = new(StringComparer.Ordinal);

            static string Alias(int? joinId) => joinId == null ? MainUnit : "j" + joinId.Value.ToString(CultureInfo.InvariantCulture);

            public SoqlJoin Join(string unit) => Joins.First(e => e.Alias == unit);

            /// <summary>列の参照を確かめて、照会の列にする。定義に無い列・無い結合の番号は例外。</summary>
            public SoqlColumn Resolve(ConnectorColumnRef column)
            {
                if (!_places.TryGetValue(Alias(column.JoinId), out var place))
                    throw new SalesforceException($"The query refers to a join ({column.JoinId}) that is not in its joins (table '{Table}').");
                return Column(place, column.Name);
            }

            /// <summary>主表の Id の列。</summary>
            public SoqlColumn Id => Column(_places[MainUnit], SalesforceTableDefinition.IdColumn);

            SoqlColumn Column(Place place, string name)
            {
                CheckNotFiles(place.Definition, name);
                var definition = place.Definition.FindColumn(name) ?? throw new SalesforceException($"Salesforce object '{place.Definition.Name}' has no field '{name}' in the metadata (or its type is not supported).");
                var path = place.Prefix.Length == 0 ? name : place.Prefix + "." + name;
                if (!_columns.TryGetValue((place.Unit, path), out var found))
                {
                    found = new SoqlColumn(place.Unit, path, definition, place.Parents);
                    _columns[(place.Unit, path)] = found;
                }
                return found;
            }

            internal static Scope Create(ConnectorRowSource source, Func<string, SalesforceTableDefinition> getDefinition)
            {
                var scope = new Scope { Table = source.TableName, Definition = getDefinition(source.TableName) };
                scope._places[MainUnit] = new Place { Definition = scope.Definition };
                foreach (var join in source.Joins)
                {
                    var alias = Alias(join.JoinId);
                    if (scope._places.ContainsKey(alias)) throw new SalesforceException($"The query has two joins with the same number ({join.JoinId}).");
                    //結合の元は主表か、先に並んだ結合
                    var fromPlace = scope._places.TryGetValue(Alias(join.FromColumn.JoinId), out var p) ? p
                        : throw new SalesforceException($"The query refers to a join ({join.FromColumn.JoinId}) that is not in its joins (table '{scope.Table}').");
                    var from = scope.Column(fromPlace, join.FromColumn.Name);
                    var definition = getDefinition(join.TableName);
                    CheckNotFiles(definition, join.ToColumnName);
                    var destination = definition.FindColumn(join.ToColumnName) ?? throw new SalesforceException($"Salesforce object '{definition.Name}' has no field '{join.ToColumnName}' in the metadata (or its type is not supported).");

                    //親への関係で書ける結合: 結合元が参照の列で、参照先がちょうどこの表 1 つ・結合先の列が Id・関係名がある・値のままの比較・5 段まで・1 つの照会に 55 個まで
                    var relationship = from.Definition.RelationshipName;
                    if (from.Definition.SingleReferenceTo == join.TableName && join.ToColumnName == SalesforceTableDefinition.IdColumn && !join.CompareAsText &&
                        !string.IsNullOrEmpty(relationship) && fromPlace.Parents.Count < MaxRelationshipDepth)
                    {
                        var prefix = fromPlace.Prefix.Length == 0 ? relationship : fromPlace.Prefix + "." + relationship;
                        if (!scope._relationships.TryGetValue(fromPlace.Unit, out var used)) scope._relationships[fromPlace.Unit] = used = new(StringComparer.Ordinal);
                        if (used.Contains(prefix) || used.Count < MaxRelationships)
                        {
                            used.Add(prefix);
                            scope._places[alias] = new Place { Unit = fromPlace.Unit, Prefix = prefix, Definition = definition, Parents = fromPlace.Parents.Append(from).ToList() };
                            continue;
                        }
                    }

                    //それ以外 (参照でない列どうし・多態の参照・Id 以外への結合・文字にして比べる結合・段数と数の上限を超える分) は、別に読んでメモリで突き合わせる
                    var place = new Place { Unit = alias, Definition = definition };
                    scope._places[alias] = place;
                    CheckFilterable(from);
                    ColumnMatch.Check(from, scope.Column(place, join.ToColumnName));
                    scope.Joins.Add(new SoqlJoin { Table = join.TableName, Alias = alias, Source = from, Destination = scope.Column(place, join.ToColumnName), Definition = definition });
                    CheckFilterable(scope.Joins[^1].Destination);
                }
                return scope;
            }
        }

        //ファイルの疑似の列 (Files) は Salesforce の項目ではない。照会に入れられない (主表の読む列だけは、照会の前に SalesforceConnector が外して別に読む)
        static void CheckNotFiles(SalesforceTableDefinition definition, string name)
        {
            if (definition.HasFilesColumn && name == SalesforceFiles.ColumnName)
                throw NotSupported($"Using the files ('{SalesforceFiles.ColumnName}') of Salesforce object '{definition.Name}' in a condition, a sort, an aggregate, a join or a column of a joined table");
        }

        static SalesforceException NotSupported(string what)
            => new($"{what} is not supported for a Salesforce data source.");

        //条件に使えない列 (長いテキストエリア・暗号化など)
        static void CheckFilterable(SoqlColumn column)
        {
            if (!column.Definition.Filterable)
                throw new SalesforceException($"The Salesforce field '{column.Path}' cannot be used in a condition (it is not filterable: long text area, encrypted text and so on).");
        }

        // ---------------------------------------------------------------- 読み出し

        /// <summary>
        /// 読み出しの計画。条件にはメモリで突き合わせる結合先の列の比較と exists (一覧をまたぐ条件) を含められる。並びにもその列を含められる (メモリで並べる)。
        /// </summary>
        internal static SoqlRead Select(ConnectorSelectQuery query, Func<string, SalesforceTableDefinition> getDefinition)
        {
            var scope = Scope.Create(query.Source, getDefinition);
            var read = new SoqlRead
            {
                Table = scope.Table,
                Definition = scope.Definition,
                Id = scope.Id,
                Limit = query.Limit,
                Offset = query.Offset,
                IncludeTotalCount = query.IncludeTotalCount,
            };
            read.Joins.AddRange(scope.Joins);

            foreach (var column in query.Columns) read.Columns.Add(scope.Resolve(column));
            foreach (var order in query.OrderBy)
            {
                var column = scope.Resolve(order.Column);
                //複数選択リスト・長いテキストエリアなどは並べられない
                if (!column.Definition.Sortable)
                    throw new SalesforceException($"The Salesforce field '{column.Path}' cannot be used for sorting (it is not sortable: multi-select picklist, long text area and so on).");
                read.Order.Add(new SoqlOrder(column, order.IsDescending));
            }

            //照会ごとに読む列: 結果の列・並びの列・その単位を元にする結合の元の列・(結合の単位は) 結合先の列
            void Add(SoqlColumn column)
            {
                if (column.Unit == MainUnit)
                {
                    if (!read.SelectColumns.Contains(column)) read.SelectColumns.Add(column);
                }
                else
                {
                    scope.Join(column.Unit).AddSelectColumn(column);
                }
            }
            foreach (var join in scope.Joins)
            {
                Add(join.Destination);
                Add(join.Source);
            }
            foreach (var column in read.Columns) Add(column);
            //メモリで突き合わせる結合の列での並びは、結合してからメモリで並べるので、その列も読む
            foreach (var order in read.Order.Where(e => e.Column.Unit != MainUnit)) Add(order.Column);

            var where = Where(query.Source.Where, scope, getDefinition);
            if (where is ConstNode constant)
            {
                if (!constant.Value) read.IsEmpty = true;
            }
            else
            {
                read.Where = where;
            }
            return read;
        }

        // ---------------------------------------------------------------- 条件

        /// <summary>条件を畳んだ構文木にする。条件なしは真の定数。副照会で書ける exists は、書ける位置にあるものを副照会の条件にしてある。</summary>
        internal static FilterNode Where(ConnectorCondition? condition, Scope scope, Func<string, SalesforceTableDefinition> getDefinition)
            => condition == null ? new ConstNode(true) : Soql.Fold(Soql.AssignSemiJoins(Soql.Fold(Condition(condition, scope, null, getDefinition))));

        //outer: exists の中なら 1 つ外側 (結び付きの列を確かめる)
        static FilterNode Condition(ConnectorCondition condition, Scope scope, Scope? outer, Func<string, SalesforceTableDefinition> getDefinition)
        {
            switch (condition)
            {
                case ConnectorNoRowsCondition:
                    return new ConstNode(false);
                case ConnectorAndCondition and:
                    return new AndNode(and.Conditions.Select(e => Condition(e, scope, outer, getDefinition)).ToList());
                case ConnectorOrCondition or:
                    return new OrNode(or.Conditions.Select(e => Condition(e, scope, outer, getDefinition)).ToList());
                case ConnectorCompareCondition compare:
                    {
                        var column = scope.Resolve(compare.Column);
                        CheckFilterable(column);
                        return Lift(scope, column.Unit, Compare(column, compare.Comparison, compare.Value));
                    }
                case ConnectorIsNullCondition isNull:
                    {
                        var column = scope.Resolve(isNull.Column);
                        CheckFilterable(column);
                        if (column.Unit == MainUnit) return Soql.Empty(column, !isNull.IsNot);
                        //メモリで突き合わせる結合先の行が無ければ結合先の列は空: 「空でない結合先がある」の否定が「空」(結合の元が空の行・相手が無い行も空)
                        var hasValue = (InSetNode)Lift(scope, column.Unit, Soql.Empty(column, false));
                        return isNull.IsNot ? hasValue : hasValue with { Negated = true };
                    }
                case ConnectorInCondition @in:
                    {
                        var column = scope.Resolve(@in.Column);
                        CheckFilterable(column);
                        return Lift(scope, column.Unit, In(column, @in.Values, @in.IsNot));
                    }
                case ConnectorContainsCondition contains:
                    {
                        var column = scope.Resolve(contains.Column);
                        CheckFilterable(column);
                        //部分一致 (LIKE) は文字の項目だけ。選択リストは API 値との一致だけ・複数選択リストの INCLUDES は意味が違うので使わない
                        if (column.Kind != SalesforceColumnKind.String)
                            throw new SalesforceException($"A partial match is not supported for the Salesforce field '{column.Path}' ({column.Definition.Type}). Only text fields can be searched by a part of the text.");
                        var like = $"{column.Path} LIKE {Soql.LikeLiteral(contains.Text)}";
                        //否定は前置きの NOT (後置の NOT LIKE は書かない)。空の行は合わない (本体の約束) ので、空でないことを一緒に書く
                        return Lift(scope, column.Unit, new TermNode(contains.IsNot ? $"({string.Join(" AND ", Soql.NotEmptyTerms(column))} AND (NOT {like}))" : like));
                    }
                case ConnectorExistsCondition exists:
                    return Exists(exists, scope, outer == null, getDefinition);
                case ConnectorOuterColumnCondition link:
                    {
                        //子の主表の列 = 1 つ外側の主表の列 だけを結び付きとして受け付ける
                        if (outer == null) throw NotSupported("A comparison with a column of the outer query outside a condition across a list");
                        if (link.Comparison != ConnectorComparison.Equal) throw NotSupported("A condition across a list other than 'child column = parent column'");
                        if (link.Column.JoinId != null || link.OuterColumn.JoinId != null) throw NotSupported("A condition across a list that is linked through a joined table");
                        var inner = scope.Resolve(link.Column);
                        var outerColumn = outer.Resolve(link.OuterColumn);
                        CheckFilterable(inner);
                        CheckFilterable(outerColumn);
                        ColumnMatch.Check(inner, outerColumn);
                        return new CorrelationNode(inner, outerColumn);
                    }
                default:
                    throw NotSupported($"The condition '{condition.GetType().Name}'");
            }
        }

        //比較 1 つ。空の行は合わない (本体の約束) ので、空の行を返すかが不明な比較 (!=) には、空でないこと (Soql.NotEmptyTerms) を一緒に書く
        static FilterNode Term(SoqlColumn column, string op, string literal)
        {
            var text = $"{column.Path} {op} {literal}";
            //親の項目のチェックボックスは、親が無い行で false と比べて合うかもしれない (SOQL は空のチェックボックスを false として扱う)。親があることを一緒に書く
            if (op != "!=" && !(column.Kind == SalesforceColumnKind.Boolean && column.Parents.Count != 0)) return new TermNode(text);
            var guards = Soql.NotEmptyTerms(column);
            return new TermNode(guards.Count == 0 ? text : $"({string.Join(" AND ", guards)} AND {text})");
        }

        static string Operator(ConnectorComparison comparison) => comparison switch
        {
            ConnectorComparison.Equal => "=",
            ConnectorComparison.NotEqual => "!=",
            ConnectorComparison.LessThan => "<",
            ConnectorComparison.LessThanOrEqual => "<=",
            ConnectorComparison.GreaterThan => ">",
            ConnectorComparison.GreaterThanOrEqual => ">=",
            _ => throw NotSupported($"The comparison '{comparison}'"),
        };

        static bool IsEquality(ConnectorComparison comparison) => comparison is ConnectorComparison.Equal or ConnectorComparison.NotEqual;

        static SalesforceException InvalidValue(SoqlColumn column, object value)
            => new($"A value of '{value.GetType().Name}' cannot be compared with the Salesforce field '{column.Path}' ({column.Definition.Type}).", SalesforceErrorKind.InvalidRequest);

        //列と値の比較。値は列の型で来る (本体の約束)
        static FilterNode Compare(SoqlColumn column, ConnectorComparison comparison, object value)
        {
            var op = Operator(comparison);
            FilterNode NotEmptyNode() => Soql.Empty(column, false);
            switch (column.Kind)
            {
                case SalesforceColumnKind.Boolean:
                    {
                        if (!IsEquality(comparison)) throw NotSupported($"The comparison '{comparison}' with the checkbox field '{column.Path}'");
                        if (value is not bool b) throw InvalidValue(column, value);
                        return Term(column, op, b ? "true" : "false");
                    }
                case SalesforceColumnKind.String:
                case SalesforceColumnKind.Id:
                case SalesforceColumnKind.Reference:
                case SalesforceColumnKind.Picklist:
                case SalesforceColumnKind.MultiPicklist:
                    {
                        //選択リストは API 値との一致だけ (大小は設定の順とも文字の順とも決められない)。複数選択リストは a;b の文字のままの一致だけ
                        if (column.Kind is SalesforceColumnKind.Picklist or SalesforceColumnKind.MultiPicklist && !IsEquality(comparison))
                            throw NotSupported($"The comparison '{comparison}' with the picklist field '{column.Path}'");
                        var text = Soql.KeyText(value);
                        //長さ 0 の文字は空の値 (Salesforce は長さ 0 の文字と空を区別しない)。空はどの文字よりも小さい
                        if (text.Length == 0)
                        {
                            return comparison switch
                            {
                                ConnectorComparison.Equal or ConnectorComparison.LessThanOrEqual => Soql.Empty(column, true),
                                ConnectorComparison.NotEqual or ConnectorComparison.GreaterThan => NotEmptyNode(),
                                ConnectorComparison.GreaterThanOrEqual => new ConstNode(true),
                                _ => new ConstNode(false),
                            };
                        }
                        //Id の形でない値は、どの行の Id・参照とも等しくない (SOQL に書くと Salesforce はエラーにする)
                        if (column.Kind is SalesforceColumnKind.Id or SalesforceColumnKind.Reference && IsEquality(comparison) && !Soql.IsIdText(text))
                            return comparison == ConnectorComparison.Equal ? new ConstNode(false) : NotEmptyNode();
                        return Term(column, op, Soql.StringLiteral(text));
                    }
                case SalesforceColumnKind.Integer:
                case SalesforceColumnKind.Number:
                    return Term(column, op, Soql.FormatNumber(Soql.ToDecimal(value)));
                case SalesforceColumnKind.Date:
                    {
                        var normalized = Soql.NormalizeFor(SalesforceColumnKind.Date, value);
                        if (normalized is DateOnly date) return Term(column, op, Soql.FormatDate(date));
                        if (normalized != null) throw InvalidValue(column, value);
                        //日付の列と時刻のある日時の値: 日付を 0:00 の日時として比べる (等しくならない・より大きいは翌日から・より小さいはその日まで)
                        var day = Soql.FormatDate(DateOnly.FromDateTime(value is DateTimeOffset offset ? offset.DateTime : (DateTime)value));
                        return comparison switch
                        {
                            ConnectorComparison.Equal => new ConstNode(false),
                            ConnectorComparison.NotEqual => NotEmptyNode(),
                            ConnectorComparison.GreaterThan or ConnectorComparison.GreaterThanOrEqual => Term(column, ">", day),
                            _ => Term(column, "<=", day),
                        };
                    }
                case SalesforceColumnKind.DateTime:
                    {
                        if (Soql.NormalizeFor(SalesforceColumnKind.DateTime, value) is not DateTime utc) throw InvalidValue(column, value);
                        var second = Soql.TruncateToSecond(utc);
                        var literal = Soql.FormatDateTimeLiteral(second);
                        if (utc == second) return Term(column, op, literal);
                        //Salesforce の日時は秒まで。秒未満のある値との比較は、同じ意味の秒の比較に直す (小数秒のリテラルは書かない)
                        return comparison switch
                        {
                            ConnectorComparison.Equal => new ConstNode(false),
                            ConnectorComparison.NotEqual => NotEmptyNode(),
                            ConnectorComparison.GreaterThan or ConnectorComparison.GreaterThanOrEqual => Term(column, ">", literal),
                            _ => Term(column, "<=", literal),
                        };
                    }
                case SalesforceColumnKind.Time:
                    {
                        if (Soql.NormalizeFor(SalesforceColumnKind.Time, value) is not TimeOnly time) throw InvalidValue(column, value);
                        return Term(column, op, Soql.FormatTime(time));
                    }
                default:
                    throw NotSupported($"A comparison with the field '{column.Path}'");
            }
        }

        //値の並びとの一致。値が多い・長いときに照会を分けられるよう、値の並びの葉 (ValuesNode) にする
        static FilterNode In(SoqlColumn column, List<object> values, bool isNot)
        {
            if (column.Kind == SalesforceColumnKind.MultiPicklist)
                throw NotSupported($"A match with a list of values for the multi-select picklist field '{column.Path}'");
            if (column.Kind == SalesforceColumnKind.Boolean)
            {
                //チェックボックスは値ごとの比較にする (空の判定をチェックボックスの列に書かない)
                var terms = values.Select(e => Compare(column, isNot ? ConnectorComparison.NotEqual : ConnectorComparison.Equal, e)).ToList();
                return isNot ? new AndNode(terms) : new OrNode(terms);
            }

            var literals = new List<KeyLiteral>();
            var seen = new HashSet<string>(column.Definition.TextComparer);
            var hasEmpty = false;
            foreach (var value in values)
            {
                //長さ 0 の文字は空の値
                if (value is string { Length: 0 })
                {
                    hasEmpty = true;
                    continue;
                }
                //文字の値は長すぎればエラー (黙って外さない)。ほかの、列の種類で書けない値 (日付の列に時刻のある日時・秒未満のある日時・Id の形でない値) はどの行とも等しくない
                if (column.Kind is SalesforceColumnKind.String or SalesforceColumnKind.Picklist && value is string text) Soql.StringLiteral(text);
                var literal = Soql.LiteralFor(column.Definition, value);
                if (literal == null) continue;
                var key = Soql.Key(column.Definition, value);
                if (seen.Add(key)) literals.Add(new KeyLiteral(key, literal));
            }
            if (isNot)
            {
                //空の行は合わない (本体の約束)。空の値との不一致はその中に含まれる
                return literals.Count == 0 ? Soql.Empty(column, false) : new ValuesNode(column, literals, ValuesMode.NotInNotNull);
            }
            var any = new List<FilterNode>();
            if (literals.Count != 0) any.Add(new ValuesNode(column, literals, ValuesMode.In));
            if (hasEmpty) any.Add(Soql.Empty(column, true));
            return any.Count == 0 ? new ConstNode(false) : any.Count == 1 ? any[0] : new OrNode(any);
        }

        /// <summary>
        /// メモリで突き合わせる結合先の表の条件 (その表の行が合う条件) を、主表の条件に持ち上げる。
        /// 結合ごとに「結合先の表を条件で読んで結合先の列の値を集め、結合元の列がそのどれかに一致」に置き換える (多段は主表までくり返す)。
        /// 結合先の行が無い行 (結合元が空・相手が無い) は合わない。
        /// </summary>
        static FilterNode Lift(Scope scope, string unit, FilterNode filter)
        {
            while (unit != MainUnit)
            {
                var join = scope.Join(unit);
                filter = new InSetNode(join.Source, new KeySource { Table = join.Table, Definition = join.Definition, Filter = filter, Column = join.Destination }, false);
                unit = join.Source.Unit;
            }
            return filter;
        }

        //副照会 (半結合・反結合) の FROM に書けないオブジェクト (Salesforce の制限)
        static readonly HashSet<string> NoSemiJoinObjects = new(StringComparer.OrdinalIgnoreCase) { "Task", "Event", "Attachment", "Note", "ActivityHistory", "OpenActivity", "EventAttendee" };

        //副照会の条件を 1 つの条件として書く長さの上限 (URL での長さ)。副照会は分けて読めないので、長いものは値を集める
        const int MaxSemiJoinLength = 3000;

        //exists (子の表 where 子.列 = 親.列 and ...) → 子の表を残りの条件で読んで子の列の値を集め、親の列がそのどれかに一致。
        //親の列が空なら合わない (not exists は合う)。SOQL の副照会で書ける形なら、その書き方も添える
        static FilterNode Exists(ConnectorExistsCondition exists, Scope scope, bool isTopLevel, Func<string, SalesforceTableDefinition> getDefinition)
        {
            var child = Scope.Create(exists.Source, getDefinition);
            if (exists.Source.Where == null) throw NotSupported("A condition across a list without a link to the parent");
            var tree = Condition(exists.Source.Where, child, scope, getDefinition);
            CorrelationNode? correlation = null;
            tree = ExtractCorrelation(tree, ref correlation);
            if (correlation == null) throw NotSupported("A condition across a list without a link to the parent");

            var outer = correlation.Outer;
            var inner = correlation.Inner;
            var rest = Soql.Fold(tree);
            return new InSetNode(outer, new KeySource { Table = child.Table, Definition = child.Definition, Filter = tree, Column = inner }, exists.IsNot,
                isTopLevel ? SemiJoin(scope, child, exists, outer, inner, rest) : null);
        }

        /// <summary>
        /// exists を SOQL の副照会 (外の列 IN (SELECT 子の列 FROM 子 WHERE ...)) で書けるなら、副照会の文字。書けなければ null (値を集める)。
        /// Salesforce の制限: 入れ子にできない・主照会と副照会が同じオブジェクトは不可・左辺は自分の表の Id か参照の列 (ドット記法は不可)・
        /// 副照会の SELECT もドットなしの Id か参照の列で、左辺と指すオブジェクトが合うこと・副照会のオブジェクトが Task / Event / EventAttendee / Attachment / Note / ActivityHistory / OpenActivity / タグは不可。
        /// 否定 (反結合) は外の列が Id のときだけ使う (NOT IN (副照会) が左辺の空の行を返すかは不明。Id は空にならない)。
        /// 副照会にはいつも「子の列 != null」を入れる (右辺に空が混ざったときの挙動に頼らない)。
        /// or の下に書けない・1 つの照会に 2 つまで、は木の中の位置で決める (<see cref="Soql.AssignSemiJoins"/>)。
        /// </summary>
        static string? SemiJoin(Scope scope, Scope child, ConnectorExistsCondition exists, SoqlColumn outer, SoqlColumn inner, FilterNode rest)
        {
            static string? Target(SoqlColumn column, string table)
                => column.Kind == SalesforceColumnKind.Id ? table : column.Definition.SingleReferenceTo;

            if (outer.Unit != MainUnit || outer.Parents.Count != 0 || inner.Unit != MainUnit || inner.Parents.Count != 0) return null;
            //子の中に結合が無い (副照会の条件は子の主表の列だけにする)・exists の入れ子・値を集める条件が無い
            if (exists.Source.Joins.Count != 0 || Soql.HasInSet(rest)) return null;
            if (exists.IsNot && outer.Kind != SalesforceColumnKind.Id) return null;
            var target = Target(outer, scope.Table);
            if (target == null || target != Target(inner, child.Table)) return null;
            if (string.Equals(scope.Table, child.Table, StringComparison.OrdinalIgnoreCase)) return null;
            if (NoSemiJoinObjects.Contains(child.Table) || child.Table.EndsWith("Tag", StringComparison.OrdinalIgnoreCase)) return null;
            //残りの条件が必ず偽なら子の行は無い (値を集める側が要求を送らずに偽にする)
            if (rest is ConstNode { Value: false }) return null;

            var text = $"SELECT {inner.Path} FROM {child.Table} WHERE {inner.Path} != null" + (rest is ConstNode ? string.Empty : " AND " + Soql.Render(rest, false));
            return Soql.Encoded(text) <= MaxSemiJoinLength ? text : null;
        }

        //結び付きは and でつながる位置に 1 つだけ (or の中は断る)。取り除いて「真」にする
        static FilterNode ExtractCorrelation(FilterNode node, ref CorrelationNode? found)
        {
            switch (node)
            {
                case CorrelationNode correlation:
                    if (found != null) throw NotSupported("A condition across a list with more than one link column");
                    found = correlation;
                    return new ConstNode(true);
                case AndNode and:
                    {
                        var children = new List<FilterNode>();
                        foreach (var child in and.Children) children.Add(ExtractCorrelation(child, ref found));
                        return new AndNode(children);
                    }
                default:
                    if (HasCorrelation(node)) throw NotSupported("A condition across a list whose link is inside or");
                    return node;
            }
        }

        static bool HasCorrelation(FilterNode node) => node switch
        {
            CorrelationNode => true,
            AndNode and => and.Children.Any(HasCorrelation),
            OrNode or => or.Children.Any(HasCorrelation),
            //結合先の列・入れ子の exists の中 (集める表の条件) は別の階層
            _ => false,
        };

        // ---------------------------------------------------------------- 集計

        /// <summary>
        /// 集計の計画。軸は列か、日付を期間に丸めた列 (丸める列は日付か日時の列だけ)。
        /// 行を選ぶ集計 (WithinGroupsOf) は同じ表の集計だけで、入れ子は断る。
        /// </summary>
        internal static SoqlAggregate Aggregate(ConnectorAggregateQuery query, Func<string, SalesforceTableDefinition> getDefinition)
            => Aggregate(query, getDefinition, true);

        static SoqlAggregate Aggregate(ConnectorAggregateQuery query, Func<string, SalesforceTableDefinition> getDefinition, bool allowWithin)
        {
            var scope = Scope.Create(query.Source, getDefinition);
            var plan = new SoqlAggregate
            {
                Table = scope.Table,
                Definition = scope.Definition,
                Id = scope.Id,
                Limit = query.Limit,
            };
            plan.Joins.AddRange(scope.Joins);

            foreach (var group in query.Groups)
            {
                plan.Groups.Add(GroupColumn(scope, group));
                plan.Displays.Add(group.DisplayColumn == null ? null : new AggregateColumn(scope.Resolve(group.DisplayColumn)));
            }
            foreach (var measure in query.Measures)
            {
                if (measure.Function == AggregateFunction.Count || measure.Column == null)
                {
                    if (measure.Function != AggregateFunction.Count) throw NotSupported($"The aggregate function '{measure.Function}' without a column");
                    plan.Measures.Add(new AggregateValue(AggregateFunction.Count, null));
                    continue;
                }
                var column = scope.Resolve(measure.Column);
                if (measure.Function is AggregateFunction.Sum or AggregateFunction.Avg && column.Kind is not (SalesforceColumnKind.Integer or SalesforceColumnKind.Number))
                    throw new SalesforceException($"Only a number field can be summed or averaged (Salesforce field '{column.Path}').");
                plan.Measures.Add(new AggregateValue(measure.Function, new AggregateColumn(column)));
            }
            foreach (var having in query.Having)
            {
                if (having.MeasureIndex < 0 || plan.Measures.Count <= having.MeasureIndex) throw new SalesforceException("The aggregation refers to a value that is not in its values (having).");
                plan.Having.Add(having);
            }
            foreach (var order in query.OrderBy)
            {
                var (index, count) = order switch
                {
                    ConnectorMeasureOrder e => (e.MeasureIndex, plan.Measures.Count),
                    ConnectorGroupValueOrder e => (e.GroupIndex, plan.Groups.Count),
                    ConnectorGroupDisplayOrder e => (e.GroupIndex, plan.Groups.Count),
                    ConnectorGroupEmptyLastOrder e => (e.GroupIndex, plan.Groups.Count),
                    ConnectorGroupListOrder e => (e.GroupIndex, plan.Groups.Count),
                    _ => throw NotSupported($"The sort '{order.GetType().Name}'"),
                };
                if (index < 0 || count <= index) throw new SalesforceException("The aggregation refers to a group or a value that is not in it (sort).");
                plan.OrderBy.Add(order);
            }

            //行を選ぶ集計: 選ぶ側の軸を、この集計の行の上でも同じ列で読む (結合の番号はこの集計の結合と同じ)
            if (query.WithinGroupsOf != null)
            {
                if (!allowWithin || query.WithinGroupsOf.WithinGroupsOf != null) throw NotSupported("Nested aggregation within the groups of another aggregation");
                if (query.WithinGroupsOf.Source.TableName != query.Source.TableName) throw NotSupported("Aggregation within the groups of another table");
                plan.Within = Aggregate(query.WithinGroupsOf, getDefinition, false);
                foreach (var group in query.WithinGroupsOf.Groups) plan.WithinColumns.Add(GroupColumn(scope, group));
            }

            //メモリで突き合わせる結合で読む列: 結合先の列・この結合の列を使う項目・この結合を元にする結合の元の列
            var columns = plan.Groups.Concat(plan.Displays.OfType<AggregateColumn>()).Concat(plan.Measures.Where(e => e.Column != null).Select(e => e.Column!))
                .Concat(plan.WithinColumns).Select(e => e.Column).ToList();
            foreach (var join in plan.Joins)
            {
                join.AddSelectColumn(join.Destination);
                foreach (var column in columns.Where(e => e.Unit == join.Alias)) join.AddSelectColumn(column);
                foreach (var child in plan.Joins.Where(e => e.Source.Unit == join.Alias)) join.AddSelectColumn(child.Source);
            }

            var where = Where(query.Source.Where, scope, getDefinition);
            if (where is ConstNode constant)
            {
                if (!constant.Value) plan.IsEmpty = true;
            }
            else
            {
                plan.Where = where;
            }
            return plan;
        }

        //軸の列。日付の区切りは丸める前に足す時差と、年度の開始月までのずれ (年と四半期だけ) にする
        static AggregateColumn GroupColumn(Scope scope, ConnectorAggregateGroup group)
        {
            var column = scope.Resolve(group.Column);
            if (group.Bucket == null) return new AggregateColumn(column);
            if (column.Kind is not (SalesforceColumnKind.Date or SalesforceColumnKind.DateTime))
                throw new SalesforceException($"Only a date or date/time field can be grouped by a period of a date (Salesforce field '{column.Path}').");
            var fiscal = 0;
            if (group.Bucket is DateBucket.Year or DateBucket.Quarter)
            {
                if (group.FiscalYearStartMonth is < 1 or > 12) throw new SalesforceException($"The first month of the fiscal year must be 1 to 12 ({group.FiscalYearStartMonth}).");
                fiscal = group.FiscalYearStartMonth - 1;
            }
            return new AggregateColumn(column, new DateBucketSpec(group.Bucket.Value, group.UtcOffsetMinutes, fiscal));
        }
    }
}
