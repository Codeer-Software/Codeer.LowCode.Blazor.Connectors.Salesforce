using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Server
{
    /// <summary>
    /// 1 つの照会で読める列。Unit は照会の単位 (主表か、別に読んでメモリで突き合わせる結合の別名)、Path はその照会の SOQL に書く名前
    /// (自分の表の項目 "Name" か、親への関係のドット記法 "Account.Owner.Name")。
    /// 同じ列は同じインスタンス (<see cref="SoqlBuilder.Scope"/> が持つ) なので、参照で比べてよい。
    /// </summary>
    sealed class SoqlColumn
    {
        public string Unit { get; }
        public string Path { get; }
        public SalesforceColumnDefinition Definition { get; }
        /// <summary>ドット記法の各段の参照の列 (手前から: AccountId・Account.OwnerId)。自分の表の項目なら空。</summary>
        public IReadOnlyList<SoqlColumn> Parents { get; }

        public SoqlColumn(string unit, string path, SalesforceColumnDefinition definition, IReadOnlyList<SoqlColumn> parents)
        {
            Unit = unit;
            Path = path;
            Definition = definition;
            Parents = parents;
        }

        public SalesforceColumnKind Kind => Definition.Kind;

        /// <summary>
        /// 親の項目で、空の行がありうるか: どこかの段の参照の列が空にできる (親の無い行ではこの列は空) か、項目そのものが空にできる。
        /// チェックボックスは項目そのものは空にならない。
        /// </summary>
        public bool IsParentFieldThatMayBeEmpty
            => Parents.Count != 0 && (Parents.Any(e => e.Definition.Nillable) || (Kind != SalesforceColumnKind.Boolean && Definition.Nillable));

        public override string ToString() => Unit.Length == 0 ? Path : Unit + ":" + Path;
    }

    /// <summary>結合のうち、SOQL のドット記法で書けないもの (本体の ConnectorJoin)。結合元の値を集めて別に読み、メモリで突き合わせる。</summary>
    sealed class SoqlJoin
    {
        public string Table { get; init; } = string.Empty;
        /// <summary>この結合の照会の単位の名前。</summary>
        public string Alias { get; init; } = string.Empty;
        /// <summary>結合の元の列 (その列の Unit が結合の元の単位)。</summary>
        public SoqlColumn Source { get; init; } = null!;
        /// <summary>結合先の表の列 (この単位の列)。</summary>
        public SoqlColumn Destination { get; init; } = null!;
        public SalesforceTableDefinition Definition { get; init; } = new();
        /// <summary>読む列 (結合先の列・結果の列・並びの列・この結合を元にする結合の元の列)。</summary>
        public List<SoqlColumn> SelectColumns { get; } = new();

        internal void AddSelectColumn(SoqlColumn column)
        {
            if (!SelectColumns.Contains(column)) SelectColumns.Add(column);
        }
    }

    /// <summary>並びの 1 項目。</summary>
    sealed record SoqlOrder(SoqlColumn Column, bool Descending);

    /// <summary>読み出しの計画。</summary>
    sealed class SoqlRead
    {
        public string Table { get; init; } = string.Empty;
        public SalesforceTableDefinition Definition { get; init; } = new();
        /// <summary>主表の Id の列 (ページの順を決める・分けて読んだ行の重ねを除く)。</summary>
        public SoqlColumn Id { get; init; } = null!;
        /// <summary>結果の列 (本体が渡した順)。</summary>
        public List<SoqlColumn> Columns { get; } = new();
        /// <summary>メモリで突き合わせる結合。</summary>
        public List<SoqlJoin> Joins { get; } = new();
        /// <summary>主表の照会の SELECT (結果の列と、メモリで突き合わせる結合の元の列)。</summary>
        public List<SoqlColumn> SelectColumns { get; } = new();
        /// <summary>条件 (畳んだ構文木)。条件なしは null。別の表を読んで値を集める条件 (<see cref="InSetNode"/>) は実行のときに読み替える。</summary>
        public FilterNode? Where { get; set; }
        /// <summary>条件が必ず偽。要求を送らずに 0 行を返す。</summary>
        public bool IsEmpty { get; set; }
        public List<SoqlOrder> Order { get; } = new();
        /// <summary>読む行数 (本体がページングを付けたとき)。null なら全部。</summary>
        public int? Limit { get; set; }
        public int Offset { get; set; }
        /// <summary>条件に合う行の数も返す。</summary>
        public bool IncludeTotalCount { get; set; }
    }

    // ---------------------------------------------------------------- 条件の構文木

    /// <summary>
    /// 条件の構文木 (WHERE にする前)。本体が否定を葉まで押し下げて渡すので、木は and / or と葉だけ (否定は葉の中に書く)。
    /// </summary>
    abstract record FilterNode;
    sealed record ConstNode(bool Value) : FilterNode;
    sealed record AndNode(List<FilterNode> Children) : FilterNode;
    sealed record OrNode(List<FilterNode> Children) : FilterNode;
    /// <summary>そのまま WHERE に書く 1 つの条件 (比較・空の判定・部分一致・副照会との一致)。</summary>
    sealed record TermNode(string Text) : FilterNode;
    /// <summary>
    /// 列の値が、別の表を読んで集める値 (<see cref="KeySource"/>) のどれかに一致する (Negated ならどれにも一致しない)。真か偽: 列が空の行は偽、
    /// Negated では列が空の行も真 (結合先・子の行が無い行を拾うのに使う)。
    /// SemiJoin があれば、値を集めずに SOQL の副照会 (半結合・反結合) で書ける形 (書くかは木の中の位置と数で決める = <see cref="Soql.AssignSemiJoins"/>)。
    /// </summary>
    sealed record InSetNode(SoqlColumn Column, KeySource Source, bool Negated, string? SemiJoin = null) : FilterNode;

    /// <summary>値の並びとの一致の種類。</summary>
    enum ValuesMode
    {
        /// <summary>どれかに一致する。列が空の行は偽。</summary>
        In,
        /// <summary>どれにも一致しない。列が空の行は真 (集めた値との不一致)。</summary>
        NotInOrNull,
        /// <summary>どれにも一致しない。列が空の行は偽 (本体の In の否定)。</summary>
        NotInNotNull,
    }

    /// <summary>列の値が Values のどれかに一致する / しない (本体の In と、<see cref="InSetNode"/> の値を集めたあと)。真か偽。</summary>
    sealed record ValuesNode(SoqlColumn Column, List<KeyLiteral> Values, ValuesMode Mode) : FilterNode
    {
        readonly HashSet<string> _keys = Values.Select(e => e.Key).ToHashSet(Column.Definition.TextComparer);

        /// <summary>行の値がこの条件に合うか (値の文字 = <see cref="Soql.Key"/> で比べる)。</summary>
        public bool IsMatch(object? value)
        {
            if (value == null) return Mode == ValuesMode.NotInOrNull;
            var contains = _keys.Contains(Soql.Key(Column.Definition, value));
            return Mode == ValuesMode.In ? contains : !contains;
        }
    }

    /// <summary>
    /// 2 つの列の値の突き合わせの規則 (メモリで突き合わせる結合・集めた値との一致・一覧をまたぐ条件の結び付き。どれもここを通す):
    /// <list type="bullet">
    /// <item>どちらかが大文字小文字を区別しない文字の列なら、区別しない。両方が区別する列 (Id・参照・caseSensitive) のときだけ区別する</item>
    /// <item>15 桁の Id を 18 桁に直すのは、両方が Id・参照の列のときだけ。文字の列に入れた Id は、18 桁のものだけが Id・参照の列の値と等しい
    ///   (18 桁の Id には大文字小文字だけ違う別の Id が無いので、区別しない比較でも取り違えない)</item>
    /// </list>
    /// Salesforce に書く値 (<see cref="Literal"/>) も同じ規則になるように作る: Id・参照の列には、文字の列の値を 18 桁の正しい Id (大文字小文字は末尾 3 文字から戻す) にして書く。
    /// 文字の列には値をそのまま書く (Salesforce は文字の列を区別せずに比べる)。
    /// </summary>
    sealed class ColumnMatch
    {
        readonly bool _ignoreCase;
        readonly bool _bothId;

        public ColumnMatch(SalesforceColumnDefinition a, SalesforceColumnDefinition b)
        {
            _ignoreCase = a.IgnoreCase || b.IgnoreCase;
            _bothId = Soql.IsIdColumn(a) && Soql.IsIdColumn(b);
        }

        //突き合わせで見る列の種類のまとまり
        enum Family { Text, Number, Date, DateTime, Id, Other }

        static Family FamilyOf(SalesforceColumnDefinition column) => column.Kind switch
        {
            SalesforceColumnKind.String or SalesforceColumnKind.Picklist => Family.Text,
            SalesforceColumnKind.Integer or SalesforceColumnKind.Number => Family.Number,
            SalesforceColumnKind.Date => Family.Date,
            SalesforceColumnKind.DateTime => Family.DateTime,
            SalesforceColumnKind.Id or SalesforceColumnKind.Reference => Family.Id,
            _ => Family.Other,
        };

        /// <summary>
        /// 突き合わせてよい列の組だけを通す (結合・一覧をまたぐ条件の結び付き。計画を作る時点で断る):
        /// 同じ種類どうし (文字と文字・数と数・日付と日付・日時と日時・Id / 参照どうし)、Id / 参照と文字、数と文字。
        /// チェックボックス・時刻・複数選択リストの列は、同じ種類どうしでも突き合わせの列にできない
        /// (チェックボックスは「= null」が false の行に合うので、値の並びとの一致を書けない。複数選択リストは IN を書けない)。
        /// 文字どうしでも、大文字小文字を区別しない列と区別する列 (caseSensitive) は断る
        /// (Salesforce は前者を区別せず・後者を区別して比べるので、どちらの規則でも値を探す向きによって結果が変わる)。
        /// </summary>
        public static void Check(SoqlColumn a, SoqlColumn b)
        {
            var (x, y) = (FamilyOf(a.Definition), FamilyOf(b.Definition));
            var allowed = x != Family.Other && y != Family.Other &&
                          (x == y || (x == Family.Text && y is Family.Id or Family.Number) || (y == Family.Text && x is Family.Id or Family.Number));
            if (!allowed)
                throw new SalesforceException($"Matching the Salesforce field '{a.Definition.Name}' ({a.Definition.Type}) with the field '{b.Definition.Name}' ({b.Definition.Type}) is not supported for a Salesforce data source. " +
                                              "Fields can be matched with a field of the same kind (text, number, date, date/time, Id / reference), an Id / reference with text, or a number with text. Checkbox, time and multi-select picklist fields cannot be matched.");
            if (x == Family.Text && y == Family.Text && a.Definition.IgnoreCase != b.Definition.IgnoreCase)
                throw new SalesforceException($"Matching the Salesforce field '{a.Definition.Name}' with the field '{b.Definition.Name}' is not supported for a Salesforce data source: one is a case-sensitive text field and the other is a case-insensitive text field.");
        }

        public StringComparer Comparer => _ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        /// <summary>突き合わせの文字 (<see cref="Comparer"/> で比べる)。値は列 column の種類に寄せてから文字にする。</summary>
        public string Key(SalesforceColumnDefinition column, object value)
        {
            var text = Soql.KeyText(Soql.NormalizeFor(column.Kind, value) ?? value);
            return _bothId ? Soql.ToLongId(text) : text;
        }

        /// <summary>相手の列の値 value と等しい行を、列 target で探すときの値。その列のどの行とも等しくないと決まる値は null。</summary>
        public KeyLiteral? Literal(SalesforceColumnDefinition target, object value)
        {
            if (Soql.IsIdColumn(target) && !_bothId)
            {
                var id = Soql.LongIdOf(Soql.KeyText(value), _ignoreCase);
                return id == null ? null : new KeyLiteral(id, Soql.StringLiteral(id));
            }
            var literal = Soql.LiteralFor(target, value);
            return literal == null ? null : new KeyLiteral(Key(target, value), literal);
        }
    }

    /// <summary>一覧をまたぐ条件の結び付き (子の列 = 親の列)。exists の中でだけ現れ、読み替えで取り除く。</summary>
    sealed record CorrelationNode(SoqlColumn Inner, SoqlColumn Outer) : FilterNode;

    /// <summary>値の並びの値 1 つ (突き合わせの文字と、SOQL のリテラル)。</summary>
    sealed record KeyLiteral(string Key, string Literal);

    /// <summary>別の表を条件で読んで、1 つの列の値を集める (メモリで突き合わせる結合先の列の条件・一覧をまたぐ条件)。</summary>
    sealed class KeySource
    {
        public string Table { get; init; } = string.Empty;
        public SalesforceTableDefinition Definition { get; init; } = new();
        /// <summary>その表の条件 (畳む前)。</summary>
        public FilterNode Filter { get; init; } = new ConstNode(true);
        /// <summary>集める列 (その表の照会の列)。</summary>
        public SoqlColumn Column { get; init; } = null!;
    }

    // ---------------------------------------------------------------- 集計

    /// <summary>集計に使う列。Bucket があれば日付を期間に丸めた軸。</summary>
    sealed record AggregateColumn(SoqlColumn Column, DateBucketSpec? Bucket = null);

    /// <summary>
    /// 日付を期間に丸める軸。ShiftMinutes は丸める前に足す分 (UTC の日時の時差)、FiscalMonths は年度の開始月までのずれ (年と四半期。暦年は 0)。
    /// </summary>
    sealed record DateBucketSpec(DateBucket Unit, int ShiftMinutes, int FiscalMonths);

    /// <summary>集計する値。Column が null なら行の数。</summary>
    sealed record AggregateValue(AggregateFunction Function, AggregateColumn? Column);

    /// <summary>集計の計画 (本体の ConnectorAggregateQuery)。</summary>
    sealed class SoqlAggregate
    {
        public string Table { get; init; } = string.Empty;
        public SalesforceTableDefinition Definition { get; init; } = new();
        public SoqlColumn Id { get; init; } = null!;
        public List<SoqlJoin> Joins { get; } = new();
        /// <summary>条件 (畳んだもの)。条件なしは null。</summary>
        public FilterNode? Where { get; set; }
        /// <summary>条件が必ず偽。要求を送らない。</summary>
        public bool IsEmpty { get; set; }
        /// <summary>軸。</summary>
        public List<AggregateColumn> Groups { get; } = new();
        /// <summary>軸の表示名の列 (Groups と同じ数。無い軸は null)。軸の値が同じ行では同じ値なので、グループの中の最小で読む。</summary>
        public List<AggregateColumn?> Displays { get; } = new();
        /// <summary>集計する値 (本体が渡した順。同じものが重なることがある)。</summary>
        public List<AggregateValue> Measures { get; } = new();
        public List<ConnectorAggregateHaving> Having { get; } = new();
        public List<ConnectorAggregateOrder> OrderBy { get; } = new();
        public int? Limit { get; set; }
        /// <summary>行を選ぶ集計 (WithinGroupsOf)。無ければ null。</summary>
        public SoqlAggregate? Within { get; set; }
        /// <summary>行を選ぶ集計の軸を、この集計の行の上で読む列 (Within.Groups と同じ数・同じ順)。</summary>
        public List<AggregateColumn> WithinColumns { get; } = new();
    }

    /// <summary>
    /// SOQL の書き方 (値のリテラル・WHERE・並び)、Salesforce が返した値の読み方、条件の構文木の畳み方、メモリでの値の比べ方。
    /// SOQL に書く名前は定義にあるもの (<see cref="SoqlColumn.Path"/>・表の名前) だけ、値は必ずここのリテラルの関数を通す。
    /// </summary>
    static class Soql
    {
        // ---------------------------------------------------------------- URL の長さ

        /// <summary>
        /// 1 回の照会の URL (パスと問い合わせ・URL エンコード後) の長さ (バイト) の上限。Salesforce の上限は URI とヘッダーの合計で 16,384 バイト (超えると 414 / 431)。
        /// アクセストークンなどのヘッダーの分を空けておく。
        /// </summary>
        internal const int MaxUrlBytes = 10000;

        internal const int MinFilterRoom = 1000;

        /// <summary>URL エンコードした後の長さ。</summary>
        internal static int Encoded(string text) => Uri.EscapeDataString(text).Length;

        /// <summary>
        /// WHERE の条件に使える量 (バイト): 上限から、その照会の条件以外の部分 (照会の URL の頭・SELECT・FROM・GROUP BY・ORDER BY・LIMIT) を引いた残り。
        /// 条件以外だけで上限に近い照会 (列の多い SELECT) でも、条件を 1 つずつは送れるだけ残す (そのときは 414 になりうる)。
        /// </summary>
        internal static int FilterRoom(SalesforceConnection connection, string soqlWithoutWhere)
            => Math.Max(MinFilterRoom, MaxUrlBytes - connection.QueryPathPrefix.Length - Encoded(soqlWithoutWhere) - 60);

        /// <summary>値の並びの値 1 つの量 ("値, " の URL での長さ)。</summary>
        internal static int ValueCost(string literal) => Encoded(literal) + 6;

        /// <summary>条件 1 つの量 ("(条件) AND " の URL での長さ)。</summary>
        internal static int TermCost(string text) => Encoded(text) + 18;

        /// <summary>値の並びとの一致の、値以外の量 ("(列 != null AND 列 NOT IN ())" の URL での長さ。親の項目は参照の列の != null も)。</summary>
        internal static int ValuesOverhead(SoqlColumn column) => Encoded(column.Path) + NotEmptyTerms(column).Sum(e => Encoded(e) + 15) + 60;

        /// <summary>値を、量の合計が room 以下の組に分ける (1 つで room を超える値はそれだけの組)。</summary>
        internal static List<List<T>> Batches<T>(IEnumerable<T> items, Func<T, int> cost, int room)
        {
            var batches = new List<List<T>>();
            var batch = new List<T>();
            var used = 0;
            foreach (var item in items)
            {
                var c = cost(item);
                if (batch.Count != 0 && room < used + c)
                {
                    batches.Add(batch);
                    batch = new List<T>();
                    used = 0;
                }
                batch.Add(item);
                used += c;
            }
            if (batch.Count != 0) batches.Add(batch);
            return batches;
        }

        // ---------------------------------------------------------------- リテラル

        /// <summary>WHERE の 1 つの文字のリテラルの長さの上限 (Salesforce の制限)。</summary>
        internal const int MaxStringLength = 4000;

        /// <summary>OFFSET の上限 (超えると Salesforce は NUMBER_OUTSIDE_VALID_RANGE)。</summary>
        internal const int MaxOffset = 2000;

        static string Escape(string text, bool like)
        {
            var builder = new StringBuilder(text.Length + 8);
            foreach (var c in text)
            {
                switch (c)
                {
                    case '\\': builder.Append("\\\\"); break;
                    case '\'': builder.Append("\\'"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    case '\f': builder.Append("\\f"); break;
                    case '%' when like: builder.Append("\\%"); break;
                    case '_' when like: builder.Append("\\_"); break;
                    default: builder.Append(c); break;
                }
            }
            return builder.ToString();
        }

        static void CheckStringLength(int length)
        {
            if (MaxStringLength < length)
                throw new SalesforceException($"A text value in a condition is too long for Salesforce (more than {MaxStringLength} characters).", SalesforceErrorKind.InvalidRequest);
        }

        /// <summary>文字のリテラル ('...')。4,000 文字を超える値は要求を送らずにエラー。</summary>
        internal static string StringLiteral(string text)
        {
            CheckStringLength(text.Length);
            return "'" + Escape(text, false) + "'";
        }

        /// <summary>部分一致 (LIKE) のリテラル ('%文字%')。探す文字の % と _ は文字として探す。</summary>
        internal static string LikeLiteral(string text)
        {
            CheckStringLength(text.Length + 2);
            return "'%" + Escape(text, true) + "%'";
        }

        /// <summary>数値を decimal にする。decimal に入らない値 (桁あふれ・NaN・無限大) は SalesforceException。</summary>
        internal static decimal ToDecimal(object value)
        {
            try
            {
                return value is bool b ? (b ? 1m : 0m) : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            }
            catch (Exception e) when (e is OverflowException or FormatException or InvalidCastException)
            {
                throw new SalesforceException($"'{Convert.ToString(value, CultureInfo.InvariantCulture)}' cannot be used as a Salesforce number.", SalesforceErrorKind.InvalidRequest, e);
            }
        }

        //decimal は指数表記にならない。末尾の 0 は落とす (1.50 → 1.5)
        internal static string FormatNumber(decimal number) => (number / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);

        internal static string FormatDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        /// <summary>条件に書く日時 (UTC・秒まで。小数秒のリテラルを Salesforce が受け付けるかは不明なので書かない)。</summary>
        internal static string FormatDateTimeLiteral(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        /// <summary>書き込みの本文の日時 (UTC)。</summary>
        internal static string FormatDateTimeValue(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        internal static string FormatTime(TimeOnly time) => time.ToString("HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

        /// <summary>日時の値を UTC の時刻にする (Local は換算する。Utc / Unspecified はそのまま UTC の時刻 = 本体の IsUtcInstant の約束)。</summary>
        internal static DateTime ToUtc(DateTime value)
            => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);

        internal static DateTime TruncateToSecond(DateTime value) => new(value.Ticks - value.Ticks % TimeSpan.TicksPerSecond, value.Kind);

        /// <summary>
        /// 列の種類に合わせた値。日付の列には日時の値を日付にし、時刻のある日時は null (どの日付とも等しくない)。
        /// 日時の列には日付の値を 0:00 の日時にし、日時の値は UTC にする。時刻の列の TimeSpan は時刻にする。ほかはそのまま。
        /// </summary>
        internal static object? NormalizeFor(SalesforceColumnKind kind, object value)
        {
            switch (kind)
            {
                case SalesforceColumnKind.Date when value is DateTime or DateTimeOffset:
                    {
                        var dateTime = value is DateTimeOffset offset ? offset.DateTime : (DateTime)value;
                        return dateTime.TimeOfDay == TimeSpan.Zero ? DateOnly.FromDateTime(dateTime) : null;
                    }
                case SalesforceColumnKind.DateTime when value is DateOnly date:
                    return date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                case SalesforceColumnKind.DateTime when value is DateTime dateTime:
                    return ToUtc(dateTime);
                case SalesforceColumnKind.DateTime when value is DateTimeOffset offset:
                    return offset.UtcDateTime;
                case SalesforceColumnKind.Time when value is TimeSpan span && TimeSpan.Zero <= span && span < TimeSpan.FromDays(1):
                    return TimeOnly.FromTimeSpan(span);
                default:
                    return value;
            }
        }

        static readonly Regex IdText = new(@"^([A-Za-z0-9]{15}|[A-Za-z0-9]{18})$", RegexOptions.CultureInvariant);

        /// <summary>レコードの Id の形か (英数字 15 桁か 18 桁)。この形でない値は、どの行の Id・参照とも等しくない (SOQL に書くと Salesforce はエラーにする)。</summary>
        internal static bool IsIdText(string text) => IdText.IsMatch(text);

        const string IdChecksumChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ012345";

        /// <summary>
        /// 15 桁の Id を 18 桁にする (同じレコードを指す 2 つの書き方を、突き合わせで同じにする)。後ろの 3 文字は Salesforce の標準の方式:
        /// 先頭 15 文字を 5 文字ずつに分け、塊ごとに大文字の位置 (i 文字目 = 2 の i 乗) を足した数 (0〜31) を A〜Z・0〜5 の 1 文字にする。
        /// 15 桁の Id の形でない値はそのまま。
        /// </summary>
        internal static string ToLongId(string text)
        {
            if (text.Length != 15 || !IsIdText(text)) return text;
            var suffix = new char[3];
            for (var chunk = 0; chunk < 3; chunk++)
            {
                var bits = 0;
                for (var i = 0; i < 5; i++)
                {
                    var c = text[chunk * 5 + i];
                    if ('A' <= c && c <= 'Z') bits |= 1 << i;
                }
                suffix[chunk] = IdChecksumChars[bits];
            }
            return text + new string(suffix);
        }

        internal static bool IsIdColumn(SalesforceColumnDefinition column) => column.Kind is SalesforceColumnKind.Id or SalesforceColumnKind.Reference;

        /// <summary>
        /// Id・参照の列でない列に入っている文字が指す 18 桁の Id。18 桁の正しい Id (末尾 3 文字が先頭 15 文字の大文字の位置と合う) でなければ null。
        /// ignoreCase なら大文字小文字を見ずに読み、先頭 15 文字の大文字小文字を末尾 3 文字から戻す (末尾 3 文字は大文字の位置を表すので、戻した Id は 1 つに決まる)。
        /// </summary>
        internal static string? LongIdOf(string text, bool ignoreCase)
        {
            if (text.Length != 18 || !IsIdText(text)) return null;
            if (!ignoreCase) return ToLongId(text[..15]) == text ? text : null;
            var head = text[..15].ToCharArray();
            for (var chunk = 0; chunk < 3; chunk++)
            {
                var bits = IdChecksumChars.IndexOf(char.ToUpperInvariant(text[15 + chunk]));
                if (bits < 0) return null;
                for (var i = 0; i < 5; i++)
                {
                    var c = head[chunk * 5 + i];
                    var isUpper = (bits & (1 << i)) != 0;
                    if (char.IsAsciiDigit(c))
                    {
                        if (isUpper) return null;
                        continue;
                    }
                    head[chunk * 5 + i] = isUpper ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c);
                }
            }
            return ToLongId(new string(head));
        }

        /// <summary>
        /// 列の種類に合わせた値のリテラル (本体の In の値・集めた値・結合の突き合わせ)。その列のどの行とも等しくないと決まる値
        /// (数の列に、数の文字の表現でない文字・整数の列に小数・Id の形でない値・秒未満のある日時・長さ 0 の文字・4,000 文字を超える文字など) は null。
        /// </summary>
        internal static string? LiteralFor(SalesforceColumnDefinition column, object value)
        {
            var normalized = NormalizeFor(column.Kind, value);
            if (normalized == null) return null;
            switch (column.Kind)
            {
                case SalesforceColumnKind.Id:
                case SalesforceColumnKind.Reference:
                    {
                        var text = KeyText(normalized);
                        return IsIdText(text) ? StringLiteral(text) : null;
                    }
                case SalesforceColumnKind.String:
                case SalesforceColumnKind.Picklist:
                case SalesforceColumnKind.MultiPicklist:
                    {
                        var text = KeyText(normalized);
                        return text.Length == 0 || MaxStringLength < text.Length ? null : StringLiteral(text);
                    }
                case SalesforceColumnKind.Boolean:
                    return normalized is bool b ? (b ? "true" : "false") : null;
                case SalesforceColumnKind.Integer:
                case SalesforceColumnKind.Number:
                    //文字の値 (文字にして比べる結合の相手の列の値) は、数の文字の表現 (FormatNumber) とちょうど同じものだけがその数と等しい
                    //("1" は 1 と等しい・"01" や "1.0" はどの数とも等しくない = 本体の ConnectorJoin.CompareAsText の約束。結合先の行の突き合わせ (Key) と同じ規則)
                    //整数の列には整数の表現だけ (小数のリテラルを整数の項目に書かない。"1.5" はどの整数とも等しくない)
                    if (normalized is string numberText)
                    {
                        return decimal.TryParse(numberText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && FormatNumber(parsed) == numberText &&
                               (column.Kind == SalesforceColumnKind.Number || parsed == decimal.Truncate(parsed)) ? numberText : null;
                    }
                    if (normalized is not (sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal)) return null;
                    var number = ToDecimal(normalized);
                    return column.Kind == SalesforceColumnKind.Integer && number != decimal.Truncate(number) ? null : FormatNumber(number);
                case SalesforceColumnKind.Date:
                    return normalized is DateOnly date ? FormatDate(date) : null;
                case SalesforceColumnKind.DateTime:
                    return normalized is DateTime dateTime && dateTime == TruncateToSecond(dateTime) ? FormatDateTimeLiteral(dateTime) : null;
                case SalesforceColumnKind.Time:
                    return normalized is TimeOnly time ? FormatTime(time) : null;
                default:
                    return null;
            }
        }

        /// <summary>突き合わせに使う値の文字 (数値は末尾の 0 を落とす: 1.0 と 1 を同じにする)。</summary>
        internal static string KeyText(object value)
        {
            switch (value)
            {
                case string s:
                    return s;
                case bool b:
                    return b ? "true" : "false";
                case decimal d:
                    return FormatNumber(d);
                case sbyte or byte or short or ushort or int or uint or long or ulong or float or double:
                    return FormatNumber(ToDecimal(value));
                case DateOnly date:
                    return FormatDate(date);
                case TimeOnly time:
                    return time.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture);
                case DateTime dateTime:
                    return dateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture);
                case DateTimeOffset offset:
                    return KeyText(offset.UtcDateTime);
                default:
                    return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            }
        }

        /// <summary>
        /// 列の値の突き合わせの文字 (列の種類に寄せてから文字にする。大文字小文字は <see cref="SalesforceColumnDefinition.TextComparer"/> で比べる)。
        /// Id・参照の列は 15 桁の Id を 18 桁にそろえる (Salesforce は 15 桁で比べても 18 桁の値を返す)。
        /// </summary>
        internal static string Key(SalesforceColumnDefinition column, object value)
        {
            var text = KeyText(NormalizeFor(column.Kind, value) ?? value);
            return IsIdColumn(column) ? ToLongId(text) : text;
        }

        // ---------------------------------------------------------------- Salesforce が返した値

        static readonly Regex NumberText = new(@"^[+-]?([0-9]+(\.[0-9]*)?|\.[0-9]+)([eE][+-]?[0-9]+)?$", RegexOptions.CultureInvariant);
        static readonly Regex DateText = new(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}$", RegexOptions.CultureInvariant);
        static readonly Regex TimeText = new(@"^([0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?)Z?$", RegexOptions.CultureInvariant);
        static readonly Regex DateTimeText = new(@"^([0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?)(Z|([+-])([0-9]{2}):?([0-9]{2}))?$", RegexOptions.CultureInvariant);
        static readonly string[] TimeFormats = { "HH:mm:ss", "HH:mm:ss.FFFFFFF" };
        static readonly string[] DateTimeFormats = { "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF" };

        /// <summary>
        /// Salesforce が返した値 → 列の種類の .NET の値。決まった書式だけを受け付け、読めない値は SalesforceException (別の値や文字のままにしない)。
        /// 数 = JSON の数値の字句から (指数表記も。double を経由しない) / 日付 = yyyy-MM-dd / 時刻 = HH:mm:ss[.小数秒][Z] /
        /// 日時 = yyyy-MM-ddTHH:mm:ss[.小数秒] に Z・+0000・+09:00 のどれか (UTC の時刻にする。Kind は Utc)。null と "" は null。
        /// </summary>
        internal static object? ConvertResult(SalesforceColumnDefinition column, JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Null || element.ValueKind == JsonValueKind.Undefined) return null;
            var text = element.ValueKind == JsonValueKind.String ? element.GetString()! : null;
            if (text != null && text.Length == 0) return null;

            switch (column.Kind)
            {
                case SalesforceColumnKind.String:
                case SalesforceColumnKind.Id:
                case SalesforceColumnKind.Reference:
                case SalesforceColumnKind.Picklist:
                case SalesforceColumnKind.MultiPicklist:
                    if (text != null) return text;
                    if (element.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False) return element.GetRawText();
                    break;
                case SalesforceColumnKind.Boolean:
                    if (element.ValueKind == JsonValueKind.True) return true;
                    if (element.ValueKind == JsonValueKind.False) return false;
                    break;
                case SalesforceColumnKind.Integer:
                    if (TryReadNumber(element, out var integer) && integer == decimal.Truncate(integer) && long.MinValue <= integer && integer <= long.MaxValue) return (long)integer;
                    break;
                case SalesforceColumnKind.Number:
                    if (TryReadNumber(element, out var number)) return number;
                    break;
                case SalesforceColumnKind.Date:
                    if (TryReadDate(text, out var date)) return date;
                    break;
                case SalesforceColumnKind.Time:
                    {
                        var match = text == null ? null : TimeText.Match(text);
                        if (match != null && match.Success &&
                            TimeOnly.TryParseExact(match.Groups[1].Value, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) return time;
                        break;
                    }
                case SalesforceColumnKind.DateTime:
                    {
                        var match = text == null ? null : DateTimeText.Match(text);
                        if (match != null && match.Success &&
                            DateTime.TryParseExact(match.Groups[1].Value, DateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateTime))
                        {
                            //時差つきなら UTC に直す。時差の無い値は UTC として読む
                            if (match.Groups[4].Success)
                            {
                                var offset = new TimeSpan(int.Parse(match.Groups[5].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[6].Value, CultureInfo.InvariantCulture), 0);
                                dateTime = match.Groups[4].Value == "-" ? dateTime + offset : dateTime - offset;
                            }
                            return DateTime.SpecifyKind(dateTime, DateTimeKind.Utc);
                        }
                        break;
                    }
            }
            var raw = text ?? element.GetRawText();
            if (100 < raw.Length) raw = raw[..100] + "...";
            var expected = column.Kind switch
            {
                SalesforceColumnKind.Boolean => "true / false",
                SalesforceColumnKind.Integer => "an integer",
                SalesforceColumnKind.Number => "a number",
                SalesforceColumnKind.Date => "a date (yyyy-MM-dd)",
                SalesforceColumnKind.Time => "a time (HH:mm:ss.SSSZ)",
                SalesforceColumnKind.DateTime => "a date and time (yyyy-MM-ddTHH:mm:ss.SSS+0000)",
                _ => "text",
            };
            throw new SalesforceException($"Salesforce returned a value that cannot be read as {expected} (field '{column.Name}'): '{raw}'.", SalesforceErrorKind.Unknown);
        }

        /// <summary>数値 (JSON の数値の字句、または数値の文字) を decimal にする。</summary>
        internal static bool TryReadNumber(JsonElement element, out decimal number)
        {
            number = 0;
            var raw = element.ValueKind == JsonValueKind.Number ? element.GetRawText() : element.ValueKind == JsonValueKind.String ? element.GetString()! : null;
            return raw != null && NumberText.IsMatch(raw) && decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
        }

        internal static bool TryReadDate(string? text, out DateOnly date)
        {
            date = default;
            return text != null && DateText.IsMatch(text) && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        }

        /// <summary>
        /// 照会の行 → 列の Path と .NET の値。親の項目は入れ子 ("Account": {"Name": ...}) をたどる。
        /// 選んだ項目のキーが無い・親が null・親のキーが無い (親なし) は、どれも null。
        /// </summary>
        internal static Dictionary<string, object?> ToValues(IEnumerable<SoqlColumn> columns, JsonElement record)
        {
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var column in columns)
            {
                if (values.ContainsKey(column.Path)) continue;
                var element = record;
                var found = true;
                foreach (var name in column.Path.Split('.'))
                {
                    if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element))
                    {
                        found = false;
                        break;
                    }
                }
                values[column.Path] = found ? ConvertResult(column.Definition, element) : null;
            }
            return values;
        }

        // ---------------------------------------------------------------- メモリでの比較

        /// <summary>
        /// 列の値どうしの比較 (メモリで並べる・最小と最大を選ぶとき)。選択リストは設定の順 (Salesforce の並びと同じ。設定に無い値は後ろ)、
        /// 文字は大文字小文字を区別しない序数 (caseSensitive の列と Id・参照は序数)、数・日付・時刻はその値。実行ユーザーのロケールの規則までは再現しない。
        /// </summary>
        internal static int CompareColumnValues(SalesforceColumnDefinition? column, object a, object b)
        {
            if (column != null && a is string sa && b is string sb)
            {
                if (column.Kind == SalesforceColumnKind.Picklist && column.PicklistValues is { } picklist)
                {
                    int Rank(string value)
                    {
                        var index = picklist.FindIndex(e => e.Value == value);
                        return index < 0 ? int.MaxValue : index;
                    }
                    var compare = Rank(sa).CompareTo(Rank(sb));
                    if (compare != 0) return compare;
                }
                var text = column.TextComparer.Compare(sa, sb);
                //大文字小文字だけが違う値の順も決めておく (同じ読み出しで順が揺れないように)
                return text != 0 ? text : string.CompareOrdinal(sa, sb);
            }
            return CompareValues(a, b);
        }

        /// <summary>値どうしの比較 (数値は数値・日付と時刻はその型・文字は序数)。型が違えば文字にして比べる。</summary>
        internal static int CompareValues(object a, object b)
        {
            if (IsNumber(a) && IsNumber(b)) return ToDecimal(a).CompareTo(ToDecimal(b));
            if (a is string sa && b is string sb) return string.CompareOrdinal(sa, sb);
            if (a.GetType() == b.GetType() && a is IComparable comparable) return comparable.CompareTo(b);
            return string.CompareOrdinal(KeyText(a), KeyText(b));
        }

        static bool IsNumber(object value) => value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;

        // ---------------------------------------------------------------- 条件の構文木

        /// <summary>
        /// 「列が空でない」と言い切るのに書く条件 (and でつなぐ)。親の項目は、空にできる参照の全部の段の「参照の列 != null」も書く
        /// (親の無い行で「親.項目 != null」や「親.項目 != 値」がどう評価されるかに頼らない)。
        /// チェックボックスは空の判定を列に書けない (B != null は true の行だけ・B = null は false の行に合う) ので、参照の段だけ
        /// (親のある行のチェックボックスは空にならない。自分の表のチェックボックスは 1 つも無い = 空にならない)。
        /// </summary>
        internal static List<string> NotEmptyTerms(SoqlColumn column)
        {
            var terms = column.Parents.Where(e => e.Definition.Nillable).Select(e => $"{e.Path} != null").ToList();
            if (column.Kind != SalesforceColumnKind.Boolean) terms.Add($"{column.Path} != null");
            return terms;
        }

        /// <summary>
        /// 列が空の行の条件と、その逆 (空の判定・親の項目の並びを 2 つの照会に分けるときの分け目。メモリで並べるときの「空の値」と同じ行)。
        /// 空の側は「列 = null」(親の無い行も、親はあるが項目が空の行も合う)。空でない側は <see cref="NotEmptyTerms"/>。
        /// チェックボックスは親の有無で書く (どこかの段の参照の列が空なら空)。
        /// </summary>
        internal static FilterNode Empty(SoqlColumn column, bool isEmpty)
        {
            if (!isEmpty) return Fold(new AndNode(NotEmptyTerms(column).Select(e => (FilterNode)new TermNode(e)).ToList()));
            if (column.Kind != SalesforceColumnKind.Boolean) return new TermNode($"{column.Path} = null");
            return Fold(new OrNode(column.Parents.Where(e => e.Definition.Nillable).Select(e => (FilterNode)new TermNode($"{e.Path} = null")).ToList()));
        }

        /// <summary>定数を畳む (and / or の中の真・偽を消す。同じ種類の入れ子は 1 段にする)。</summary>
        internal static FilterNode Fold(FilterNode node)
        {
            switch (node)
            {
                case AndNode and:
                    {
                        var children = new List<FilterNode>();
                        foreach (var child in and.Children.Select(Fold))
                        {
                            if (child is ConstNode c)
                            {
                                if (!c.Value) return new ConstNode(false);
                                continue;
                            }
                            if (child is AndNode inner) children.AddRange(inner.Children);
                            else children.Add(child);
                        }
                        return children.Count == 0 ? new ConstNode(true) : children.Count == 1 ? children[0] : new AndNode(children);
                    }
                case OrNode or:
                    {
                        var children = new List<FilterNode>();
                        foreach (var child in or.Children.Select(Fold))
                        {
                            if (child is ConstNode c)
                            {
                                if (c.Value) return new ConstNode(true);
                                continue;
                            }
                            if (child is OrNode inner) children.AddRange(inner.Children);
                            else children.Add(child);
                        }
                        return children.Count == 0 ? new ConstNode(false) : children.Count == 1 ? children[0] : new OrNode(children);
                    }
                default:
                    return node;
            }
        }

        /// <summary>別の表を読んで値を集める条件を含むか。</summary>
        internal static bool HasInSet(FilterNode node) => node switch
        {
            InSetNode => true,
            AndNode and => and.Children.Any(HasInSet),
            OrNode or => or.Children.Any(HasInSet),
            _ => false,
        };

        /// <summary>値の並びとの一致 (<see cref="ValuesNode"/>) を含むか。</summary>
        internal static bool HasValues(FilterNode node) => node switch
        {
            ValuesNode => true,
            AndNode and => and.Children.Any(HasValues),
            OrNode or => or.Children.Any(HasValues),
            _ => false,
        };

        /// <summary>1 つの照会に書ける半結合・反結合の数 (Salesforce の制限)。</summary>
        internal const int MaxSemiJoins = 2;

        /// <summary>
        /// 副照会で書ける形の条件 (<see cref="InSetNode.SemiJoin"/>) のうち、根から and だけでつながる位置にあるものを、先頭から 2 つまで副照会の条件にする
        /// (Salesforce の制限: or の下には書けない・1 つの照会に 2 つまで)。残りは値を集める条件のまま。
        /// </summary>
        internal static FilterNode AssignSemiJoins(FilterNode node)
        {
            var count = 0;
            FilterNode Visit(FilterNode current)
            {
                switch (current)
                {
                    case InSetNode { SemiJoin: not null } inSet when count < MaxSemiJoins:
                        count++;
                        return new TermNode($"{inSet.Column.Path} {(inSet.Negated ? "NOT IN" : "IN")} ({inSet.SemiJoin})");
                    case AndNode and:
                        return new AndNode(and.Children.Select(Visit).ToList());
                    default:
                        return current;
                }
            }
            return Visit(node);
        }

        /// <summary>
        /// 畳んだ条件 → WHERE に書く文字。値を集める前の条件 (InSetNode) は書けない。
        /// AND と OR はいつも括弧で囲む (括弧なしで混ぜると Salesforce はエラー)。根だけは括弧を付けない。
        /// 否定は、列が空の行の扱いを明示して書く (Salesforce の != / NOT IN が空の行を返すかに頼らない)。
        /// </summary>
        internal static string Render(FilterNode node, bool isRoot = true)
        {
            switch (node)
            {
                case AndNode and:
                    {
                        var text = string.Join(" AND ", and.Children.Select(e => Render(e, false)));
                        return isRoot ? text : "(" + text + ")";
                    }
                case OrNode or:
                    {
                        var text = string.Join(" OR ", or.Children.Select(e => Render(e, false)));
                        return isRoot ? text : "(" + text + ")";
                    }
                case TermNode term:
                    return term.Text;
                case ValuesNode values:
                    {
                        var path = values.Column.Path;
                        var list = string.Join(", ", values.Values.Select(e => e.Literal));
                        return values.Mode switch
                        {
                            ValuesMode.In => $"{path} IN ({list})",
                            ValuesMode.NotInOrNull => $"({path} = null OR {path} NOT IN ({list}))",
                            _ => $"({string.Join(" AND ", NotEmptyTerms(values.Column))} AND {path} NOT IN ({list}))",
                        };
                    }
                default:
                    throw new InvalidOperationException();
            }
        }

        /// <summary>WHERE 句 (" WHERE ..."。条件なしは空)。</summary>
        internal static string WhereClause(FilterNode? filter) => filter == null || filter is ConstNode ? string.Empty : " WHERE " + Render(filter);

        /// <summary>ORDER BY の 1 項目。空の位置をいつも明示する (昇順は先・降順は後 = メモリで並べるときと同じ)。</summary>
        internal static string OrderItem(SoqlOrder order) => order.Column.Path + (order.Descending ? " DESC NULLS LAST" : " ASC NULLS FIRST");

        /// <summary>ORDER BY 句 (" ORDER BY ..."。並びなしは空)。</summary>
        internal static string OrderClause(IEnumerable<SoqlOrder> orders)
        {
            var items = orders.Select(OrderItem).ToList();
            return items.Count == 0 ? string.Empty : " ORDER BY " + string.Join(", ", items);
        }

        /// <summary>SELECT 列, ... FROM 表。</summary>
        internal static string SelectFrom(IEnumerable<SoqlColumn> columns, string table)
            => "SELECT " + string.Join(", ", columns.Select(e => e.Path).Distinct(StringComparer.Ordinal)) + " FROM " + table;
    }
}
