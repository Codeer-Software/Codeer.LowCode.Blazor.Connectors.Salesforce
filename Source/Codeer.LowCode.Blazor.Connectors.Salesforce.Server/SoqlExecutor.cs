using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Globalization;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Server
{
    /// <summary>
    /// 読み出しの計画 (<see cref="SoqlRead"/> / <see cref="SoqlAggregate"/>) を SOQL の照会で実行する。
    /// 別の表を読んで値を集める条件 (メモリで突き合わせる結合先の列の条件・副照会で書けない一覧をまたぐ条件) は、値を集めてから主表の条件 (列 IN (a, b, ...)) に読み替える。
    /// 条件が 1 回の照会の URL に収まらない (<see cref="Fits"/>) ときは照会を分けて全部読み、メモリで重ね・並べ・ページを切る。
    /// どの読み方でも MaxRows を超えたらエラーにする (黙って切り捨てない)。
    /// </summary>
    static class SoqlExecutor
    {
        const string MainUnit = SoqlBuilder.MainUnit;

        // ---------------------------------------------------------------- 照会

        static SalesforceException TooManyRows(int maxRows)
            => new($"The query returned more than {maxRows} rows (MaxRows of the Salesforce data source). Narrow the condition or use paging.", SalesforceErrorKind.InvalidRequest);

        //続き (nextRecordsUrl) をたどって読む。take があればその行数まで、maxRows を超えたらエラー (黙って切り捨てない)。
        //続きがあるかは done だけで決める (行数の少ない応答を最後と見なさない)
        internal static async Task<List<JsonElement>> QueryAllAsync(SalesforceConnection connection, string soql, int? take, int? maxRows)
        {
            var rows = new List<JsonElement>();
            var page = await connection.QueryAsync(soql);
            while (true)
            {
                rows.AddRange(page.Records);
                if (maxRows != null && maxRows < rows.Count) throw TooManyRows(maxRows.Value);
                if (take != null && take <= rows.Count) return rows.Take(take.Value).ToList();
                if (page.Done || page.NextRecordsUrl == null) return rows;
                page = await connection.QueryMoreAsync(page.NextRecordsUrl);
            }
        }

        static async Task<List<Dictionary<string, object?>>> ReadRowsAsync(SalesforceConnection connection, string soql, List<SoqlColumn> columns, int? take, int? maxRows)
            => (await QueryAllAsync(connection, soql, take, maxRows)).Select(e => Soql.ToValues(columns, e)).ToList();

        //表の Id の列 (条件で読む表の行の重ねを除く)
        static SoqlColumn IdColumn(SalesforceTableDefinition definition)
            => new(MainUnit, SalesforceTableDefinition.IdColumn, definition.FindColumn(SalesforceTableDefinition.IdColumn)!, Array.Empty<SoqlColumn>());

        static List<SoqlColumn> Distinct(IEnumerable<SoqlColumn> columns)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            return columns.Where(e => seen.Add(e.Path)).ToList();
        }

        /// <summary>条件に合う行の数 (SELECT COUNT() の totalSize)。条件は 1 回の照会に書けるもの。</summary>
        internal static async Task<int> CountAsync(SalesforceConnection connection, string table, FilterNode? filter)
        {
            if (filter != null) filter = Soql.Fold(filter);
            if (filter is ConstNode { Value: false }) return 0;
            var page = await connection.QueryAsync("SELECT COUNT() FROM " + table + Soql.WhereClause(filter));
            return checked((int)page.TotalSize);
        }

        // ---------------------------------------------------------------- 一覧・件数

        internal static async Task<ConnectorSelectResult> ReadAsync(SalesforceConnection connection, SoqlRead read)
        {
            var result = new ConnectorSelectResult();
            var maxRows = connection.Settings.MaxRows;
            var joins = NeededJoins(read.Joins, read.Columns.Select(e => e.Unit).Concat(read.Order.Select(e => e.Column.Unit)));
            var filter = read.IsEmpty ? new ConstNode(false) : read.Where == null ? null : await ResolveAsync(connection, read.Where);
            if (filter is ConstNode constant)
            {
                if (!constant.Value)
                {
                    if (read.IncludeTotalCount) result.TotalCount = 0;
                    return result;
                }
                filter = null;
            }

            //並び。ページングつきなら最後に Id を足す (ページの境目で順が揺れないように)
            var orders = read.Order.ToList();
            if (read.Limit != null && !orders.Any(e => e.Column == read.Id)) orders.Add(new SoqlOrder(read.Id, false));
            //空の行がありうる親の項目での並び (参照のどこかの段か、項目そのものが空にできる) は、空の位置を Salesforce に任せない。
            //先頭の 1 つだけなら照会を 2 つ (並びの列が空の行・空でない行) に分け、ほかはメモリで並べる
            var missing = orders.Select((e, i) => (e, i)).Where(e => e.e.Column.Unit == MainUnit && e.e.Column.IsParentFieldThatMayBeEmpty).Select(e => e.i).ToList();
            var split = missing.Count == 1 && missing[0] == 0;
            var memorySort = orders.Any(e => e.Column.Unit != MainUnit) || (missing.Count != 0 && !split);

            var select = Distinct(read.SelectColumns.Append(read.Id));
            //WHERE に使える量は、この照会の WHERE 以外の部分 (SELECT・ORDER BY・ページ・2 つに分けるときの条件) を引いた残り
            var outside = Soql.SelectFrom(select, read.Table) + Soql.OrderClause(orders.Where(e => e.Column.Unit == MainUnit)) + " LIMIT 2147483647 OFFSET 2000";
            if (split) outside += " (" + Soql.Render(Soql.Empty(orders[0].Column, false), false) + ") AND ";
            var fits = Fits(filter, Soql.FilterRoom(connection, outside));
            //条件に合う行を全部読む読み方か (照会を分ける・メモリで並べる)。そのときは件数も読んだ行を数える
            var readsAll = !fits || memorySort;

            if (read.IncludeTotalCount && (!readsAll || read.Limit == 0))
            {
                result.TotalCount = fits
                    ? await CountAsync(connection, read.Table, filter)
                    : (await ReadFilteredAsync(connection, read.Table, read.Definition, filter!, new List<SoqlColumn> { read.Id }, maxRows)).Count;
            }
            if (read.Limit == 0) return result;

            List<Dictionary<string, object?>> mainRows;
            Dictionary<string, List<Dictionary<string, object?>?>> rowsByUnit;
            if (!readsAll)
            {
                mainRows = split
                    ? await ReadSplitAsync(connection, read, select, filter, orders, maxRows)
                    : await ReadPageAsync(connection, read.Table, select, filter, orders, read.Offset, read.Limit, maxRows);
                rowsByUnit = await JoinAsync(connection, joins, mainRows);
            }
            else
            {
                //条件に合う行を全部読み (MaxRows まで)、メモリで並べてページを切る
                var columns = Distinct(select.Concat(orders.Where(e => e.Column.Unit == MainUnit).Select(e => e.Column)));
                mainRows = filter == null
                    ? await ReadRowsAsync(connection, Soql.SelectFrom(columns, read.Table), columns, null, maxRows)
                    : await ReadFilteredAsync(connection, read.Table, read.Definition, filter, columns, maxRows);
                if (read.IncludeTotalCount) result.TotalCount = mainRows.Count;
                if (orders.Any(e => e.Column.Unit != MainUnit))
                {
                    rowsByUnit = await JoinAsync(connection, joins, mainRows);
                    var order = Page(SortOrder(read, orders, rowsByUnit, mainRows.Count), read.Offset, read.Limit);
                    mainRows = order.Select(i => mainRows[i]).ToList();
                    rowsByUnit = rowsByUnit.ToDictionary(e => e.Key, e => order.Select(i => e.Value[i]).ToList());
                }
                else
                {
                    var single = new Dictionary<string, List<Dictionary<string, object?>?>> { [MainUnit] = mainRows.Cast<Dictionary<string, object?>?>().ToList() };
                    var order = Page(SortOrder(read, orders, single, mainRows.Count), read.Offset, read.Limit);
                    mainRows = order.Select(i => mainRows[i]).ToList();
                    rowsByUnit = await JoinAsync(connection, joins, mainRows);
                }
            }

            for (var i = 0; i < mainRows.Count; i++)
            {
                var row = new object?[read.Columns.Count];
                for (var c = 0; c < row.Length; c++)
                {
                    object? value = null;
                    rowsByUnit[read.Columns[c].Unit][i]?.TryGetValue(read.Columns[c].Path, out value);
                    row[c] = value;
                }
                result.Rows.Add(row);
            }
            return result;
        }

        //ページ 1 つを読む。OFFSET は 2000 まで (Salesforce の制限)。それより先のページは OFFSET を使わず、先頭から読んで捨てる (MaxRows まで)
        static async Task<List<Dictionary<string, object?>>> ReadPageAsync(SalesforceConnection connection, string table, List<SoqlColumn> select, FilterNode? filter,
            List<SoqlOrder> orders, int offset, int? limit, int maxRows)
        {
            var soql = Soql.SelectFrom(select, table) + Soql.WhereClause(filter) + Soql.OrderClause(orders);
            if (limit == null)
            {
                var all = await ReadRowsAsync(connection, soql, select, null, maxRows);
                return offset == 0 ? all : all.Skip(offset).ToList();
            }
            if (offset <= Soql.MaxOffset)
            {
                soql += " LIMIT " + limit.Value.ToString(CultureInfo.InvariantCulture);
                if (offset != 0) soql += " OFFSET " + offset.ToString(CultureInfo.InvariantCulture);
                return await ReadRowsAsync(connection, soql, select, limit, null);
            }
            var end = (long)offset + limit.Value;
            if (maxRows < end)
                throw new SalesforceException($"The page is beyond {maxRows} rows (MaxRows of the Salesforce data source). Salesforce cannot skip more than {Soql.MaxOffset} rows, so the rows before the page are read too. Narrow the condition.", SalesforceErrorKind.InvalidRequest);
            soql += " LIMIT " + end.ToString(CultureInfo.InvariantCulture);
            return (await ReadRowsAsync(connection, soql, select, (int)end, null)).Skip(offset).ToList();
        }

        static FilterNode And(FilterNode a, FilterNode? b) => b == null ? a : Soql.Fold(new AndNode(new List<FilterNode> { a, b }));

        //先頭の並びが親の項目のとき: 並びの列が空の行 (親の無い行・親の項目が空の行) と空でない行 (Soql.Empty) を別の照会で読んでつなぐ
        //(昇順は空の行が先・降順は後 = メモリで並べるときの空の値の位置と同じ)。ページは先の側の件数から割り当てる
        static async Task<List<Dictionary<string, object?>>> ReadSplitAsync(SalesforceConnection connection, SoqlRead read, List<SoqlColumn> select, FilterNode? filter,
            List<SoqlOrder> orders, int maxRows)
        {
            var key = orders[0];
            var emptyFilter = And(Soql.Empty(key.Column, true), filter);
            var valueFilter = And(Soql.Empty(key.Column, false), filter);
            //空の側の行では先頭の並びの列はどれも空なので、残りの並びだけで並べる
            var emptyOrders = orders.Skip(1).ToList();
            var (firstFilter, firstOrders, secondFilter, secondOrders) = key.Descending
                ? (valueFilter, orders, emptyFilter, emptyOrders)
                : (emptyFilter, emptyOrders, valueFilter, orders);

            if (read.Limit == null)
            {
                var all = await ReadPageAsync(connection, read.Table, select, firstFilter, firstOrders, 0, null, maxRows);
                all.AddRange(await ReadPageAsync(connection, read.Table, select, secondFilter, secondOrders, 0, null, maxRows));
                if (maxRows < all.Count) throw TooManyRows(maxRows);
                return read.Offset == 0 ? all : all.Skip(read.Offset).ToList();
            }

            var limit = read.Limit.Value;
            var firstCount = await CountAsync(connection, read.Table, firstFilter);
            var rows = new List<Dictionary<string, object?>>();
            if (read.Offset < firstCount)
            {
                rows = await ReadPageAsync(connection, read.Table, select, firstFilter, firstOrders, read.Offset, limit, maxRows);
                if (rows.Count < limit)
                    rows.AddRange(await ReadPageAsync(connection, read.Table, select, secondFilter, secondOrders, 0, limit - rows.Count, maxRows));
            }
            else
            {
                rows = await ReadPageAsync(connection, read.Table, select, secondFilter, secondOrders, read.Offset - firstCount, limit, maxRows);
            }
            return rows;
        }

        //主表の行に、メモリで突き合わせる結合先の行を付ける (照会の単位 → 行ごとの値。結合先が無い行は null)
        static async Task<Dictionary<string, List<Dictionary<string, object?>?>>> JoinAsync(SalesforceConnection connection, List<SoqlJoin> joins, List<Dictionary<string, object?>> mainRows)
        {
            var rowsByUnit = new Dictionary<string, List<Dictionary<string, object?>?>> { [MainUnit] = mainRows.Cast<Dictionary<string, object?>?>().ToList() };
            foreach (var join in joins) rowsByUnit[join.Alias] = await ReadJoinAsync(connection, join, rowsByUnit[join.Source.Unit]);
            return rowsByUnit;
        }

        //使う単位とその結合元をたどった結合だけ (結合の元が先の順のまま)。条件だけに使う結合は読まない (条件は値を集めて読み替え済み)
        static List<SoqlJoin> NeededJoins(List<SoqlJoin> joins, IEnumerable<string> units)
        {
            var needed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var unit in units)
            {
                for (var u = unit; u != MainUnit && needed.Add(u);) u = joins.First(e => e.Alias == u).Source.Unit;
            }
            return joins.Where(e => needed.Contains(e.Alias)).ToList();
        }

        /// <summary>
        /// 結合先の行: 結合元の値を集めて URL に収まる数ずつ読み、値で突き合わせる (同じ値の行が複数あれば最初の 1 行)。
        /// 読む行は合わせて MaxRows まで (超えたらエラー)。突き合わせの規則は <see cref="ColumnMatch"/> (結合先の列での条件 = <see cref="ResolveCoreAsync"/> と同じ)。
        /// </summary>
        internal static async Task<List<Dictionary<string, object?>?>> ReadJoinAsync(SalesforceConnection connection, SoqlJoin join, List<Dictionary<string, object?>?> sourceRows)
        {
            var maxRows = connection.Settings.MaxRows;
            var destination = join.Destination;
            var match = new ColumnMatch(join.Source.Definition, destination.Definition);
            string KeyOf(object value) => match.Key(destination.Definition, value);
            var keys = new List<KeyLiteral>();
            var seen = new HashSet<string>(match.Comparer);
            foreach (var row in sourceRows)
            {
                if (row == null || !row.TryGetValue(join.Source.Path, out var value) || value == null) continue;
                var key = KeyOf(value);
                if (!seen.Add(key)) continue;
                //結合先の列のどの行とも等しくない値は、どの行とも結ばれない
                if (match.Literal(destination.Definition, value) is { } literal) keys.Add(literal);
            }

            var select = Distinct(join.SelectColumns.Append(destination));
            var selectFrom = Soql.SelectFrom(select, join.Table);
            var found = new Dictionary<string, Dictionary<string, object?>>(match.Comparer);
            var read = 0;
            var room = Soql.FilterRoom(connection, selectFrom) - Soql.ValuesOverhead(destination);
            foreach (var batch in Soql.Batches(keys, e => Soql.ValueCost(e.Literal), room))
            {
                var rows = await ReadRowsAsync(connection, selectFrom + Soql.WhereClause(new ValuesNode(destination, batch, ValuesMode.In)), select, null, maxRows);
                read += rows.Count;
                if (maxRows < read) throw TooManyRows(maxRows);
                foreach (var values in rows)
                {
                    if (!values.TryGetValue(destination.Path, out var value) || value == null) continue;
                    found.TryAdd(KeyOf(value), values);
                }
            }

            return sourceRows.Select(row =>
            {
                if (row == null || !row.TryGetValue(join.Source.Path, out var value) || value == null) return null;
                return found.TryGetValue(KeyOf(value), out var joined) ? joined : null;
            }).ToList();
        }

        static List<int> Page(List<int> order, int offset, int? limit)
            => order.Skip(offset).Take(limit ?? int.MaxValue).ToList();

        //メモリでの並び。空の値は昇順で先・降順で後 (SOQL に書く ASC NULLS FIRST / DESC NULLS LAST と同じ)。最後は Id (順を決め切る)
        static List<int> SortOrder(SoqlRead read, List<SoqlOrder> orders, Dictionary<string, List<Dictionary<string, object?>?>> rowsByUnit, int count)
        {
            var keys = orders.ToList();
            if (!keys.Any(e => e.Column == read.Id)) keys.Add(new SoqlOrder(read.Id, false));
            object? Value(int row, SoqlColumn column)
            {
                object? value = null;
                rowsByUnit[column.Unit][row]?.TryGetValue(column.Path, out value);
                return value;
            }
            var order = Enumerable.Range(0, count).ToList();
            order.Sort((a, b) =>
            {
                foreach (var key in keys)
                {
                    var x = Value(a, key.Column);
                    var y = Value(b, key.Column);
                    var compare = x == null ? (y == null ? 0 : -1) : y == null ? 1 : Soql.CompareColumnValues(key.Column.Definition, x, y);
                    if (compare != 0) return key.Descending ? -compare : compare;
                }
                return a.CompareTo(b);
            });
            return order;
        }

        // ---------------------------------------------------------------- 条件の読み替え

        /// <summary>
        /// 条件の中の「別の表を読んで集める値との一致」(<see cref="InSetNode"/>) を、値を集めて <see cref="ValuesNode"/> にし、畳み直す。
        /// 集めた値が無ければ偽 (どれにも一致しないほうは真)。
        /// </summary>
        internal static async Task<FilterNode> ResolveAsync(SalesforceConnection connection, FilterNode node)
        {
            var cache = new Dictionary<KeySource, List<object>>(ReferenceEqualityComparer.Instance);
            return Soql.Fold(await ResolveCoreAsync(connection, Soql.Fold(node), cache));
        }

        static async Task<FilterNode> ResolveCoreAsync(SalesforceConnection connection, FilterNode node, Dictionary<KeySource, List<object>> cache)
        {
            switch (node)
            {
                case InSetNode inSet:
                    {
                        if (!cache.TryGetValue(inSet.Source, out var values))
                        {
                            values = await ReadKeysAsync(connection, inSet.Source);
                            cache[inSet.Source] = values;
                        }
                        //集めた値との突き合わせの規則は、結合先の行の突き合わせ (ReadJoinAsync) と同じ ColumnMatch
                        var match = new ColumnMatch(inSet.Column.Definition, inSet.Source.Column.Definition);
                        var literals = new List<KeyLiteral>();
                        var seen = new HashSet<string>(match.Comparer);
                        foreach (var value in values)
                        {
                            //その列のどの行とも等しくない値 (数の列に数の表現でない文字・Id の列に 18 桁の Id でない文字など) は除く
                            if (match.Literal(inSet.Column.Definition, value) is { } literal && seen.Add(literal.Key)) literals.Add(literal);
                        }
                        //メモリでの評価 (ValuesNode.IsMatch) は列の規則でこのキーと比べる: Id・参照の列のキーは 18 桁の Id そのもの、文字の列は区別しない = 同じ規則になる
                        if (literals.Count == 0) return new ConstNode(inSet.Negated);
                        return new ValuesNode(inSet.Column, literals, inSet.Negated ? ValuesMode.NotInOrNull : ValuesMode.In);
                    }
                case AndNode and:
                    {
                        var children = new List<FilterNode>();
                        foreach (var child in and.Children) children.Add(await ResolveCoreAsync(connection, child, cache));
                        return new AndNode(children);
                    }
                case OrNode or:
                    {
                        var children = new List<FilterNode>();
                        foreach (var child in or.Children) children.Add(await ResolveCoreAsync(connection, child, cache));
                        return new OrNode(children);
                    }
                case CorrelationNode:
                    throw new InvalidOperationException();
                default:
                    return node;
            }
        }

        //別の表を条件で読んで、1 つの列の値を集める (同じ値は 1 つ・空は除く)。読む行は MaxRows まで。
        //大文字小文字だけ違う値はここではまとめない (相手の列との突き合わせの規則 = ColumnMatch で、値を使う側がまとめる)
        static async Task<List<object>> ReadKeysAsync(SalesforceConnection connection, KeySource source)
        {
            var filter = await ResolveAsync(connection, source.Filter);
            if (filter is ConstNode { Value: false }) return new();
            var columns = new List<SoqlColumn> { source.Column };
            var rows = filter is ConstNode
                ? await ReadRowsAsync(connection, Soql.SelectFrom(columns, source.Table), columns, null, connection.Settings.MaxRows)
                : await ReadFilteredAsync(connection, source.Table, source.Definition, filter, columns, connection.Settings.MaxRows);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var values = new List<object>();
            foreach (var row in rows)
            {
                if (!row.TryGetValue(source.Column.Path, out var value) || value == null) continue;
                if (seen.Add(Soql.Key(source.Column.Definition, value))) values.Add(value);
            }
            return values;
        }

        /// <summary>条件を 1 回の照会に書けるか (値の並びと比較の量が room (<see cref="Soql.FilterRoom"/>) 以下。値の並びが無い条件は分けられないのでそのまま書く)。</summary>
        internal static bool Fits(FilterNode? filter, int room) => filter == null || !Soql.HasValues(filter) || Atoms(filter) <= room;

        //条件の量 (URL にしたときの WHERE のバイト数の上界)
        static int Atoms(FilterNode node) => node switch
        {
            ValuesNode values => values.Values.Sum(e => Soql.ValueCost(e.Literal)) + Soql.ValuesOverhead(values.Column),
            TermNode term => Soql.TermCost(term.Text),
            AndNode and => and.Children.Sum(Atoms) + and.Children.Count * NestCost,
            OrNode or => or.Children.Sum(Atoms) + or.Children.Count * NestCost,
            _ => 0,
        };

        //and / or の子 1 つごとの括弧と区切り ("(...) AND " の URL での長さ)
        const int NestCost = 18;

        /// <summary>
        /// 条件に合う行を全部読む (順不同・MaxRows まで)。Id の列はいつも読む。
        /// 1 回の照会に書けない条件 (値の並びと比較の量が URL に収まらない = <see cref="Fits"/>) は、and でつながる条件ごとに分けて:
        /// <list type="bullet">
        /// <item>値の並びを含まない条件と、値の並びを含む条件のうち収まるもの (量の少ない順) は照会に書く</item>
        /// <item>残りの条件は読んだ行をメモリで評価する。照会には、その条件の値の並びとの一致を「真」に緩めた条件を書いて読む行を絞る。
        ///   条件の中の比較の真偽は、その比較を足した照会で Id を読んで知る (比較ごとに 1 回。Salesforce の比較の意味のまま)</item>
        /// <item>照会に書いた条件に読む行を絞る一致が無ければ、メモリで評価する条件のうち「値の並びとの一致の or」を 1 つ選び、値を組に分けて照会に書く (組ごとに 1 回)</item>
        /// </list>
        /// 分けた結果は Id で重ねを除き、合わせて MaxRows を超えたらエラー。
        /// </summary>
        internal static async Task<List<Dictionary<string, object?>>> ReadFilteredAsync(
            SalesforceConnection connection, string table, SalesforceTableDefinition definition, FilterNode filter, List<SoqlColumn> columns, int maxRows)
        {
            var id = IdColumn(definition);
            var idOnly = new List<SoqlColumn> { id };
            var select = Distinct(columns.Append(id));
            if (filter is ConstNode constant) return constant.Value ? await ReadRowsAsync(connection, Soql.SelectFrom(select, table), select, null, maxRows) : new();
            //WHERE に使える量。SELECT は、メモリで評価する条件の列を足した一番長い形で見積もる
            var budget = Soql.FilterRoom(connection, Soql.SelectFrom(Distinct(select.Concat(ValueColumns(filter))), table));
            if (Fits(filter, budget)) return await ReadOnceAsync(connection, table, filter, select, maxRows);

            //and でつながる条件ごとに、照会に書くか (inRequest) メモリで評価するかを決める
            var conjuncts = filter is AndNode top ? top.Children : new List<FilterNode> { filter };
            var relaxed = conjuncts.Select(Relax).ToList();
            var inRequest = conjuncts.Select(e => !Soql.HasValues(e)).ToArray();
            var indices = Enumerable.Range(0, conjuncts.Count).ToList();
            //比較の真偽を知る照会 (比較 AND 照会の条件) も 1 回に収まるよう、その比較の分を空けておく
            var allTerms = new Dictionary<string, FilterNode>(StringComparer.Ordinal);
            foreach (var i in indices.Where(i => !inRequest[i])) CollectTerms(conjuncts[i], allTerms);
            var termRoom = allTerms.Values.Select(Atoms).DefaultIfEmpty(0).Max();
            var used = indices.Sum(i => inRequest[i] ? Atoms(conjuncts[i]) : Atoms(relaxed[i]));
            foreach (var i in indices.Where(i => !inRequest[i]).OrderBy(i => Atoms(conjuncts[i])).ToList())
            {
                var extra = Atoms(conjuncts[i]) - Atoms(relaxed[i]);
                if (budget - termRoom < used + extra) continue;
                inRequest[i] = true;
                used += extra;
            }
            var memory = indices.Where(i => !inRequest[i]).ToList();

            //照会に書いた条件に読む行を絞る一致が無ければ、メモリで評価する条件のうち量の少ない「一致の or」を、値を組に分けて照会に書く
            int? driver = null;
            if (!indices.Any(i => inRequest[i] && IsDrivable(conjuncts[i])))
                driver = memory.Where(i => IsDrivable(conjuncts[i])).OrderBy(i => Atoms(conjuncts[i])).Select(i => (int?)i).FirstOrDefault();
            var baseFilter = Soql.Fold(new AndNode(indices.Select(i => inRequest[i] ? conjuncts[i] : relaxed[i]).ToList()));

            //メモリで評価する条件の中の比較 (値の並びを含まない一番外側の部分)。真偽は照会で Id を読んで知る
            var terms = new Dictionary<string, FilterNode>(StringComparer.Ordinal);
            foreach (var i in memory.Where(i => i != driver)) CollectTerms(conjuncts[i], terms);

            var pieces = new List<FilterNode?> { null };
            if (driver != null)
            {
                var room = budget - Atoms(baseFilter) - termRoom - DriverOverhead(conjuncts[driver.Value]);
                if (MinPieceRoom <= room)
                {
                    pieces = DriverPieces(conjuncts[driver.Value], room);
                }
                else
                {
                    //組に分けても 1 回に書けないときは、その条件もメモリで評価する
                    CollectTerms(conjuncts[driver.Value], terms);
                    driver = null;
                }
            }
            var evaluate = memory.Where(i => i != driver).Select(i => conjuncts[i]).ToList();
            var readColumns = Distinct(select.Concat(evaluate.SelectMany(ValueColumns)));

            var result = new List<Dictionary<string, object?>>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var piece in pieces)
            {
                var unit = piece == null ? baseFilter : Soql.Fold(new AndNode(new List<FilterNode> { piece, baseFilter }));
                if (unit is ConstNode { Value: false }) continue;
                var rows = await ReadOnceAsync(connection, table, unit, readColumns, maxRows);

                //比較ごとに、この照会の中でその比較が真の行の Id
                var termKeys = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                if (rows.Count != 0)
                {
                    foreach (var (text, term) in terms)
                    {
                        var termRows = await ReadOnceAsync(connection, table, Soql.Fold(new AndNode(new List<FilterNode> { term, unit })), idOnly, maxRows);
                        termKeys[text] = termRows.Select(RowKey).ToHashSet(StringComparer.Ordinal);
                    }
                }

                foreach (var row in rows)
                {
                    var key = RowKey(row);
                    if (seen.Contains(key)) continue;
                    if (!evaluate.All(e => Evaluate(e, row, term => termKeys[Soql.Render(term, false)].Contains(key)))) continue;
                    seen.Add(key);
                    result.Add(row);
                }
                if (maxRows < result.Count) throw TooManyRows(maxRows);
            }
            return result;
        }

        //値を組に分けて照会に書くのに要る空き (これより狭いと組が細かくなりすぎるので、その条件もメモリで評価する)
        const int MinPieceRoom = 500;

        //1 回の照会で読む (MaxRows まで)。条件が定数なら、真は全部・偽は 0 行
        static async Task<List<Dictionary<string, object?>>> ReadOnceAsync(SalesforceConnection connection, string table, FilterNode filter, List<SoqlColumn> select, int maxRows)
        {
            if (filter is ConstNode { Value: false }) return new();
            return await ReadRowsAsync(connection, Soql.SelectFrom(select, table) + Soql.WhereClause(filter), select, null, maxRows);
        }

        //値の並びとの一致を「真」に緩めた条件 (比較だけが残る。元の条件に合う行はこの条件にも合う)
        static FilterNode Relax(FilterNode node) => Soql.Fold(RelaxCore(node));

        static FilterNode RelaxCore(FilterNode node) => node switch
        {
            ValuesNode => new ConstNode(true),
            AndNode and => new AndNode(and.Children.Select(RelaxCore).ToList()),
            OrNode or => new OrNode(or.Children.Select(RelaxCore).ToList()),
            _ => node,
        };

        static bool IsInValues(FilterNode node) => node is ValuesNode { Mode: ValuesMode.In };

        //値を組に分けて照会に書ける条件: 値の並びとの一致 (どれかに一致) か、その一致と比較の or (一致を 1 つ以上含む)。どれにも一致しない、は分けられない
        static bool IsDrivable(FilterNode node) => node switch
        {
            ValuesNode => IsInValues(node),
            OrNode or => or.Children.Any(IsInValues) && or.Children.All(e => IsInValues(e) || !Soql.HasValues(e)),
            _ => false,
        };

        static int DriverOverhead(FilterNode driver)
            => (driver is OrNode or ? or.Children : new List<FilterNode> { driver }).OfType<ValuesNode>().Select(e => Soql.ValuesOverhead(e.Column)).DefaultIfEmpty(0).Max() + NestCost;

        //値を組に分けた照会の条件: 一致は値を量 room ずつ、比較はまとめて 1 つ。どれかに合う行がその条件に合う行
        static List<FilterNode?> DriverPieces(FilterNode driver, int room)
        {
            var children = driver is OrNode or ? or.Children : new List<FilterNode> { driver };
            var pieces = new List<FilterNode?>();
            foreach (var values in children.OfType<ValuesNode>())
            {
                foreach (var batch in Soql.Batches(values.Values, e => Soql.ValueCost(e.Literal), room))
                    pieces.Add(new ValuesNode(values.Column, batch, ValuesMode.In));
            }
            var others = children.Where(e => e is not ValuesNode).ToList();
            if (others.Count != 0) pieces.Add(others.Count == 1 ? others[0] : new OrNode(others));
            return pieces;
        }

        //値の並びを含まない一番外側の部分 (比較) を集める。キーは WHERE に書く文字
        static void CollectTerms(FilterNode node, Dictionary<string, FilterNode> terms)
        {
            switch (node)
            {
                case ConstNode:
                case ValuesNode:
                    return;
                case AndNode all when Soql.HasValues(all):
                    foreach (var child in all.Children) CollectTerms(child, terms);
                    return;
                case OrNode any when Soql.HasValues(any):
                    foreach (var child in any.Children) CollectTerms(child, terms);
                    return;
                default:
                    terms.TryAdd(Soql.Render(node, false), node);
                    return;
            }
        }

        static IEnumerable<SoqlColumn> ValueColumns(FilterNode node) => node switch
        {
            ValuesNode values => new[] { values.Column },
            AndNode and => and.Children.SelectMany(ValueColumns),
            OrNode or => or.Children.SelectMany(ValueColumns),
            _ => Array.Empty<SoqlColumn>(),
        };

        //メモリでの評価。値の並びとの一致は真か偽 (列が空の行の扱いは一致の種類が決める)。比較の真偽は term で知る
        static bool Evaluate(FilterNode node, Dictionary<string, object?> row, Func<FilterNode, bool> term)
        {
            if (!Soql.HasValues(node)) return node is ConstNode c ? c.Value : term(node);
            return node switch
            {
                ValuesNode values => values.IsMatch(row.GetValueOrDefault(values.Column.Path)),
                AndNode and => and.Children.All(e => Evaluate(e, row, term)),
                OrNode or => or.Children.Any(e => Evaluate(e, row, term)),
                _ => throw new InvalidOperationException(),
            };
        }

        static string RowKey(Dictionary<string, object?> row)
            => row.GetValueOrDefault(SalesforceTableDefinition.IdColumn) is { } value ? Soql.KeyText(value) : "\u0000";

        // ---------------------------------------------------------------- 集計

        //集計の 1 単位。GROUP BY で読んだときは細かいグループ 1 つ (Count = 行数・Measures = その中の集計値)、メモリで集計するときは 1 行 (Count = 1)
        sealed class Member
        {
            public Dictionary<string, Dictionary<string, object?>?> Rows { get; } = new(StringComparer.Ordinal);
            public Dictionary<AggregateValue, object?>? Measures { get; set; }
            public long Count { get; set; } = 1;
        }

        //GROUP BY に書く 1 項目 (主表の照会の列)。DayHour は日時の列を UTC の日と時に分けたもの (DAY_ONLY(列), HOUR_IN_DAY(列))
        sealed record FineItem(SoqlColumn Column, bool DayHour);

        /// <summary>
        /// 集計を実行する。条件・軸・集計値を GROUP BY の照会にして Salesforce で集計し、メモリで突き合わせる結合先の列 (軸・軸の表示名・最小・最大) は
        /// 主表の結合元の列で細かく集計してから結合先を読み、メモリでまとめ直す。日付を期間に丸める軸も、細かく (日付の列はその値・日時の列は UTC の日と時) 分けてからメモリで丸める。
        /// GROUP BY で書けない集計は、行を読んでメモリで集計する (MaxRows まで):
        /// グループにできない列の軸 (groupable でない・丸めない日時・時差が 60 分の倍数でない日時・親の無い行がありうる親のチェックボックス)、Salesforce で集計できない値 (チェックボックス・時刻・複数選択リスト・aggregatable でない列)、
        /// 大文字小文字を区別しない文字の列 (選択リストも) の重複なしの件数・最小・最大 (Salesforce が大文字小文字だけ違う値をどう扱うか分からない)、
        /// 細かく集計した値からまとめ直せない平均・重複なしの件数 (Salesforce が大文字小文字だけ違う軸の値を別のグループで返したときも)、結合先の列の合計・平均・重複なしの件数、軸にした列そのものの集計、1 回の照会に書けない条件、
        /// 1 回の応答に収まらない結果 (GROUP BY の照会は続きを読めない)。
        /// 集計後の絞り込み (having)・並び・上限はメモリで行う。
        /// </summary>
        internal static async Task<ConnectorAggregateResult> AggregateAsync(SalesforceConnection connection, SoqlAggregate plan)
        {
            var maxRows = connection.Settings.MaxRows;
            var filter = plan.IsEmpty ? new ConstNode(false) : plan.Where == null ? null : await ResolveAsync(connection, plan.Where);
            var isEmpty = filter is ConstNode { Value: false };
            if (filter is ConstNode) filter = null;

            //行を選ぶ集計 (WithinGroupsOf): 先にその集計を実行して、選ばれた軸の値の組を集める。1 行も無ければどの行も選ばれない
            HashSet<string>? withinKeys = null;
            var withinColumns = plan.WithinColumns;
            if (plan.Within != null && !isEmpty)
            {
                var selected = await AggregateAsync(connection, plan.Within);
                if (selected.Rows.Count == 0) isEmpty = true;
                withinKeys = selected.Rows.Select(row => TupleKey(row.GroupValues, withinColumns)).ToHashSet(StringComparer.Ordinal);
            }

            //集計する値: 本体が渡した値と、軸の表示名 (軸の値が同じ行では同じ値なので、グループの中の最小で読む)。同じものは 1 回だけ計算する
            var displays = plan.Displays.Select(e => e == null ? null : new AggregateValue(AggregateFunction.Min, e)).ToList();
            var measures = plan.Measures.Concat(displays.OfType<AggregateValue>()).Distinct().ToList();
            var mainMeasures = measures.Where(e => e.Column != null && e.Column.Column.Unit == MainUnit).ToList();

            //細かく集計する項目 (主表の照会): 主表の軸・行を選ぶ集計の軸のうち主表の列・結合先の列の元になる主表の列
            var axes = plan.Groups.Concat(withinColumns).ToList();
            var joinedColumns = axes.Concat(measures.Where(e => e.Column != null).Select(e => e.Column!)).Where(e => e.Column.Unit != MainUnit).ToList();
            var fine = new List<FineItem>();
            var canGroup = true;
            void AddFine(SoqlColumn column, DateBucketSpec? bucket)
            {
                FineItem item;
                if (column.Kind == SalesforceColumnKind.DateTime)
                {
                    //日時の列はそのままではグループにできない。期間に丸める軸で、時差が時間の単位のときだけ、UTC の日と時に分けて読める
                    if (bucket == null || bucket.ShiftMinutes % 60 != 0)
                    {
                        canGroup = false;
                        return;
                    }
                    item = new FineItem(column, true);
                }
                else
                {
                    //親のチェックボックスで親の無い行がありうるとき、Salesforce が親の無い行をどのグループに入れるか (false か空か) 分からないので書かない
                    if (!column.Definition.Groupable || (column.Kind == SalesforceColumnKind.Boolean && column.Parents.Any(e => e.Definition.Nillable)))
                    {
                        canGroup = false;
                        return;
                    }
                    item = new FineItem(column, false);
                }
                if (!fine.Contains(item)) fine.Add(item);
            }
            foreach (var axis in axes.Where(e => e.Column.Unit == MainUnit)) AddFine(axis.Column, axis.Bucket);
            foreach (var column in joinedColumns) AddFine(RootSource(plan, column.Column.Unit), null);

            //軸のグループと細かいグループが違う (まとめ直しが要る) か
            var needMerge = plan.Groups.Any(e => e.Bucket != null || e.Column.Unit != MainUnit) || fine.Count != plan.Groups.Select(e => e.Column).Distinct().Count();
            //結合先の列の合計・平均・重複なしの件数は行ごとに数える (細かく集計した値からは出せない)
            var joinedRowMeasures = measures.Any(e => e.Column != null && e.Column.Column.Unit != MainUnit && e.Function is not (AggregateFunction.Min or AggregateFunction.Max));
            var useGroupBy = canGroup && !joinedRowMeasures &&
                             mainMeasures.All(e => CanAggregate(e, plan.Measures.Contains(e))) &&
                             //軸にした列そのものの集計は書けない (Salesforce は「グループにした項目は集計できない」と断る)。行数は Id で数えるので Id の軸も同じ
                             !fine.Any(f => f.Column == plan.Id || mainMeasures.Any(e => e.Column!.Column == f.Column)) &&
                             !(needMerge && mainMeasures.Any(e => e.Function is AggregateFunction.Avg or AggregateFunction.CountDistinct)) &&
                             Fits(filter, Soql.FilterRoom(connection, GroupBySoql(plan, null, fine, mainMeasures)));

            var members = new List<Member>();
            if (!isEmpty)
            {
                List<Member>? grouped = null;
                if (useGroupBy) grouped = await ReadGroupedAsync(connection, plan, filter, fine, mainMeasures);
                //Salesforce の GROUP BY が文字をどうまとめるか (大文字小文字を区別するか) には頼らない: 読んだ細かいグループは下で自分の規則 (TupleKey) でまとめ直す。
                //まとめ直すと 1 つの軸の組に細かいグループが複数入り、まとめ直せない値 (平均・重複なしの件数) があるときは、行を読んでメモリで集計する
                if (grouped != null && mainMeasures.Any(e => e.Function is AggregateFunction.Avg or AggregateFunction.CountDistinct) && HasSplitGroups(grouped, plan.Groups))
                    grouped = null;
                if (grouped != null)
                {
                    members = grouped;
                }
                else
                {
                    useGroupBy = false;
                    var columns = Distinct(axes.Where(e => e.Column.Unit == MainUnit).Select(e => e.Column)
                        .Concat(joinedColumns.Select(e => RootSource(plan, e.Column.Unit)))
                        .Concat(mainMeasures.Select(e => e.Column!.Column)).Append(plan.Id));
                    var rows = filter == null
                        ? await ReadRowsAsync(connection, Soql.SelectFrom(columns, plan.Table), columns, null, maxRows)
                        : await ReadFilteredAsync(connection, plan.Table, plan.Definition, filter, columns, maxRows);
                    foreach (var row in rows)
                    {
                        var member = new Member();
                        member.Rows[MainUnit] = row;
                        members.Add(member);
                    }
                }
                //結合先 (結合元の値で読み、突き合わせる)
                foreach (var join in NeededJoins(plan.Joins, joinedColumns.Select(e => e.Column.Unit)))
                {
                    var joined = await ReadJoinAsync(connection, join, members.Select(e => e.Rows.GetValueOrDefault(join.Source.Unit)).ToList());
                    for (var i = 0; i < members.Count; i++) members[i].Rows[join.Alias] = joined[i];
                }
                //行を選ぶ集計に合う行 (細かいグループ) だけ残す。細かいグループは突き合わせる列でも分けてあるので、グループの中で値の組は同じ
                if (withinKeys != null && withinColumns.Count != 0)
                    members = members.Where(e => withinKeys.Contains(TupleKey(withinColumns.Select(c => ValueOf(e, c)), withinColumns))).ToList();
            }

            //軸でまとめる (軸なしは 1 グループ。行が無くても 1 行返す)
            var groups = new List<List<Member>>();
            if (plan.Groups.Count == 0)
            {
                groups.Add(members);
            }
            else
            {
                var index = new Dictionary<string, List<Member>>(StringComparer.Ordinal);
                foreach (var member in members)
                {
                    var key = TupleKey(plan.Groups.Select(e => ValueOf(member, e)), plan.Groups);
                    if (!index.TryGetValue(key, out var list))
                    {
                        list = new();
                        index[key] = list;
                        groups.Add(list);
                    }
                    list.Add(member);
                }
            }

            var rowsOut = new List<ConnectorAggregateRow>();
            foreach (var group in groups)
            {
                var values = measures.ToDictionary(e => e, e => Compute(e, group, useGroupBy));
                if (!plan.Having.All(e => IsMatch(values[plan.Measures[e.MeasureIndex]], e.Comparison, e.Value))) continue;
                var first = group.FirstOrDefault();
                rowsOut.Add(new ConnectorAggregateRow
                {
                    GroupValues = plan.Groups.Select(e => first == null ? null : ValueOf(first, e)).ToArray(),
                    GroupDisplayValues = displays.Select(e => e == null ? null : values[e]).ToArray(),
                    MeasureValues = plan.Measures.Select(e => values[e]).ToArray(),
                });
            }

            //並び (本体が渡した段を順に当てる。空の値は昇順で後・降順で先)。同じ順位は元の順のまま
            var ordered = rowsOut.Select((row, i) => (row, i)).ToList();
            ordered.Sort((a, b) =>
            {
                foreach (var order in plan.OrderBy)
                {
                    var compare = CompareBy(order, a.row, b.row);
                    if (compare != 0) return compare;
                }
                return a.i.CompareTo(b.i);
            });
            return new ConnectorAggregateResult
            {
                Rows = ordered.Take(plan.Limit ?? int.MaxValue).Select(e => e.row).ToList(),
                TotalCount = checked((int)members.Sum(e => e.Count)),
                GroupCount = rowsOut.Count,
            };
        }

        //細かいグループを軸の値の組でまとめると、1 つの組に複数入るか (軸は主表の列で丸めなし = まとめ直しが要らないはずの集計で見る)
        static bool HasSplitGroups(List<Member> members, List<AggregateColumn> groups)
        {
            if (groups.Count == 0) return 1 < members.Count;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            return members.Any(e => !seen.Add(TupleKey(groups.Select(c => ValueOf(e, c)), groups)));
        }

        //Salesforce の集計関数で読める値か。isValue: 本体が渡した値 (軸の表示名のためだけの最小ではない)
        internal static bool CanAggregate(AggregateValue measure, bool isValue)
        {
            var column = measure.Column!.Column;
            if (!column.Definition.Aggregatable) return false;
            switch (measure.Function)
            {
                case AggregateFunction.Sum:
                case AggregateFunction.Avg:
                    return column.Kind is SalesforceColumnKind.Integer or SalesforceColumnKind.Number;
                case AggregateFunction.Min:
                case AggregateFunction.Max:
                    //大文字小文字を区別しない文字の列は、Salesforce が大文字小文字だけ違う値のどれを返すか分からない (選択リストは設定の順になる) ので、
                    //値としての最小・最大はメモリで集計する (軸の表示名はグループの中で同じ値なのでどちらでも同じ)
                    if (column.Kind is SalesforceColumnKind.String or SalesforceColumnKind.Picklist && column.Definition.IgnoreCase) return !isValue;
                    return column.Kind is SalesforceColumnKind.Integer or SalesforceColumnKind.Number or SalesforceColumnKind.String or SalesforceColumnKind.Date
                        or SalesforceColumnKind.DateTime or SalesforceColumnKind.Id or SalesforceColumnKind.Reference;
                case AggregateFunction.CountDistinct:
                    //大文字小文字を区別しない文字の列は、Salesforce が大文字小文字だけ違う値をどう数えるか分からないので書かない (行を読んで自分の規則で数える)
                    if (column.Definition.IgnoreCase) return false;
                    return column.Kind is SalesforceColumnKind.Integer or SalesforceColumnKind.Number or SalesforceColumnKind.String or SalesforceColumnKind.Date
                        or SalesforceColumnKind.DateTime or SalesforceColumnKind.Id or SalesforceColumnKind.Reference or SalesforceColumnKind.Picklist;
                default:
                    return false;
            }
        }

        const string CountAlias = "n";
        static string GroupAlias(int index) => "g" + index.ToString(CultureInfo.InvariantCulture);
        static string MeasureAlias(int index) => "m" + index.ToString(CultureInfo.InvariantCulture);

        static string Function(AggregateFunction function) => function switch
        {
            AggregateFunction.Sum => "SUM",
            AggregateFunction.Avg => "AVG",
            AggregateFunction.Min => "MIN",
            AggregateFunction.Max => "MAX",
            AggregateFunction.CountDistinct => "COUNT_DISTINCT",
            _ => throw new InvalidOperationException(),
        };

        //GROUP BY に書く式 (日時の列は 2 つ)
        static IEnumerable<string> GroupExpressions(FineItem item)
            => item.DayHour ? new[] { $"DAY_ONLY({item.Column.Path})", $"HOUR_IN_DAY({item.Column.Path})" } : new[] { item.Column.Path };

        /// <summary>
        /// 集計の照会: SELECT 式 g0, ..., COUNT(Id) n, SUM(列) m0, ... FROM 表 [WHERE 条件] [GROUP BY 式, ...]。
        /// 行数は COUNT(Id) で数える。別名はいつも自分で付ける。HAVING・ORDER BY・LIMIT は書かない (メモリで行う)。
        /// </summary>
        static string GroupBySoql(SoqlAggregate plan, FilterNode? filter, List<FineItem> fineItems, List<AggregateValue> mainMeasures)
        {
            var expressions = fineItems.SelectMany(GroupExpressions).ToList();
            var items = expressions.Select((e, i) => e + " " + GroupAlias(i)).ToList();
            items.Add($"COUNT({plan.Id.Path}) {CountAlias}");
            for (var i = 0; i < mainMeasures.Count; i++)
                items.Add($"{Function(mainMeasures[i].Function)}({mainMeasures[i].Column!.Column.Path}) {MeasureAlias(i)}");
            return "SELECT " + string.Join(", ", items) + " FROM " + plan.Table + Soql.WhereClause(filter) +
                   (expressions.Count == 0 ? string.Empty : " GROUP BY " + string.Join(", ", expressions));
        }

        //GROUP BY の照会で読む。1 回の応答に収まらない (続きがある・Salesforce が断る) ときは null (行を読んでメモリで集計する)
        static async Task<List<Member>?> ReadGroupedAsync(SalesforceConnection connection, SoqlAggregate plan, FilterNode? filter, List<FineItem> fine, List<AggregateValue> mainMeasures)
        {
            SalesforceConnection.QueryPage page;
            try
            {
                page = await connection.QueryAsync(GroupBySoql(plan, filter, fine, mainMeasures));
            }
            catch (SalesforceException e) when (e.ErrorCode == "EXCEEDED_ID_LIMIT" || e.Message.Contains("does not support queryMore", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (!page.Done) return null;

            var members = new List<Member>();
            foreach (var element in page.Records)
            {
                var member = new Member { Measures = new() };
                var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                var g = 0;
                foreach (var item in fine)
                {
                    if (!item.DayHour)
                    {
                        row[item.Column.Path] = element.TryGetProperty(GroupAlias(g++), out var value) ? Soql.ConvertResult(item.Column.Definition, value) : null;
                        continue;
                    }
                    //UTC の日と時 → その時の始まりの日時 (列が空の行は日も時も空)
                    var day = element.TryGetProperty(GroupAlias(g++), out var dayValue) && dayValue.ValueKind == JsonValueKind.String ? dayValue.GetString() : null;
                    var hasHour = element.TryGetProperty(GroupAlias(g++), out var hourValue) && hourValue.ValueKind != JsonValueKind.Null;
                    if (string.IsNullOrEmpty(day) && !hasHour)
                    {
                        row[item.Column.Path] = null;
                        continue;
                    }
                    if (!Soql.TryReadDate(day, out var date) || !Soql.TryReadNumber(hourValue, out var hour) || hour != decimal.Truncate(hour) || hour < 0 || 23 < hour)
                        throw new SalesforceException($"Salesforce returned a day and an hour that cannot be read (field '{item.Column.Path}').", SalesforceErrorKind.Unknown);
                    row[item.Column.Path] = DateTime.SpecifyKind(date.ToDateTime(new TimeOnly((int)hour, 0)), DateTimeKind.Utc);
                }
                member.Rows[MainUnit] = row;
                member.Count = (long)(ReadNumber(element, CountAlias) ?? 0m);
                for (var i = 0; i < mainMeasures.Count; i++)
                {
                    var measure = mainMeasures[i];
                    if (!element.TryGetProperty(MeasureAlias(i), out var value) || value.ValueKind == JsonValueKind.Null)
                    {
                        member.Measures[measure] = measure.Function == AggregateFunction.CountDistinct ? 0L : null;
                        continue;
                    }
                    //最小・最大は列の種類の値 (日付・文字など)、それ以外は数値
                    member.Measures[measure] = measure.Function switch
                    {
                        AggregateFunction.Min or AggregateFunction.Max => Soql.ConvertResult(measure.Column!.Column.Definition, value),
                        AggregateFunction.CountDistinct => (long)(ReadNumber(element, MeasureAlias(i)) ?? 0m),
                        _ => ReadNumber(element, MeasureAlias(i)),
                    };
                }
                //軸なしの集計で行が 0 件のとき、件数 0 の 1 行が返るかもしれない (グループとしては数えない)
                if (member.Count == 0) continue;
                members.Add(member);
            }
            return members;
        }

        static decimal? ReadNumber(JsonElement element, string name)
        {
            if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
            if (Soql.TryReadNumber(value, out var number)) return number;
            throw new SalesforceException($"Salesforce returned an aggregate value that cannot be read as a number ('{name}'): '{value.GetRawText()}'.", SalesforceErrorKind.Unknown);
        }

        //メモリで突き合わせる結合の単位の、いちばん元になる主表の照会の列
        static SoqlColumn RootSource(SoqlAggregate plan, string unit)
        {
            var join = plan.Joins.First(e => e.Alias == unit);
            while (join.Source.Unit != MainUnit) join = plan.Joins.First(e => e.Alias == join.Source.Unit);
            return join.Source;
        }

        //並びの 1 段での比較
        static int CompareBy(ConnectorAggregateOrder order, ConnectorAggregateRow a, ConnectorAggregateRow b)
        {
            switch (order)
            {
                case ConnectorMeasureOrder e:
                    return CompareNullsLast(a.MeasureValues[e.MeasureIndex], b.MeasureValues[e.MeasureIndex], e.IsDescending);
                case ConnectorGroupValueOrder e:
                    return CompareNullsLast(a.GroupValues[e.GroupIndex], b.GroupValues[e.GroupIndex], e.IsDescending);
                case ConnectorGroupDisplayOrder e:
                    return CompareNullsLast(a.GroupDisplayValues[e.GroupIndex], b.GroupDisplayValues[e.GroupIndex], e.IsDescending);
                case ConnectorGroupEmptyLastOrder e:
                    return (a.GroupValues[e.GroupIndex] == null).CompareTo(b.GroupValues[e.GroupIndex] == null);
                case ConnectorGroupListOrder e:
                    {
                        var compare = Rank(e, a.GroupValues[e.GroupIndex]).CompareTo(Rank(e, b.GroupValues[e.GroupIndex]));
                        return e.IsDescending ? -compare : compare;
                    }
                default:
                    throw new InvalidOperationException();
            }
        }

        static int CompareNullsLast(object? x, object? y, bool descending)
        {
            var compare = x == null ? (y == null ? 0 : 1) : y == null ? -1 : Soql.CompareValues(x, y);
            return descending ? -compare : compare;
        }

        //候補の順 (候補に無い値・空の値は候補の数)
        static int Rank(ConnectorGroupListOrder order, object? value)
        {
            if (value == null) return order.Values.Count;
            var text = Soql.KeyText(value);
            for (var i = 0; i < order.Values.Count; i++)
            {
                if (Soql.KeyText(order.Values[i]) == text) return i;
            }
            return order.Values.Count;
        }

        //軸の値の組の突き合わせの文字 (空の値は空の値と一致する。値は KeyText で比べる = 軸でまとめるときと同じ)。
        //大文字小文字を区別しない文字の列は区別せずに 1 つの組にする (Salesforce の GROUP BY と同じ。OrdinalIgnoreCase と同じく大文字にそろえて比べる)
        static string TupleKey(IEnumerable<object?> values, IReadOnlyList<AggregateColumn> columns)
            => string.Join("\u0001", values.Select((e, i) => e is { } value ? "v" + GroupText(columns[i], value) : "\u0000"));

        static string GroupText(AggregateColumn column, object value)
        {
            var text = Soql.KeyText(value);
            return column.Bucket == null && value is string && column.Column.Definition.IgnoreCase ? text.ToUpperInvariant() : text;
        }

        static object? ValueOf(Member member, AggregateColumn column)
        {
            object? value = null;
            member.Rows.GetValueOrDefault(column.Column.Unit)?.TryGetValue(column.Column.Path, out value);
            return column.Bucket == null ? value : Truncate(value, column.Bucket);
        }

        /// <summary>
        /// 日付を期間に丸める (結果は期間の開始の日時。日付の列は 0:00 の日時として丸める)。週は月曜始まり。
        /// 時差は丸める前に足し、足した後の時刻のまま返す。年度の月のずれは、引いてから丸めて足し戻す (月の加減で日が無ければその月の末日)。
        /// </summary>
        internal static DateTime? Truncate(object? value, DateBucketSpec bucket)
        {
            DateTime c;
            switch (value)
            {
                case null: return null;
                case DateTime dateTime: c = DateTime.SpecifyKind(dateTime, DateTimeKind.Unspecified); break;
                case DateOnly date: c = date.ToDateTime(TimeOnly.MinValue); break;
                default: throw new SalesforceException($"A value of '{value.GetType().Name}' cannot be grouped by a period of a date.");
            }
            c = c.AddMinutes(bucket.ShiftMinutes);
            switch (bucket.Unit)
            {
                case DateBucket.Hour: return new DateTime(c.Year, c.Month, c.Day, c.Hour, 0, 0);
                case DateBucket.Day: return c.Date;
                case DateBucket.Week: return c.Date.AddDays(-(((int)c.DayOfWeek + 6) % 7));
                case DateBucket.Month: return new DateTime(c.Year, c.Month, 1);
            }
            var s = c.AddMonths(-bucket.FiscalMonths);
            var start = bucket.Unit == DateBucket.Quarter ? new DateTime(s.Year, (s.Month - 1) / 3 * 3 + 1, 1) : new DateTime(s.Year, 1, 1);
            return start.AddMonths(bucket.FiscalMonths);
        }

        //件数は行数、それ以外は空の値を除いて集計し、値が 1 つも無ければ null
        static object? Compute(AggregateValue call, List<Member> members, bool fromGroupBy)
        {
            if (call.Column == null) return members.Sum(e => e.Count);
            var column = call.Column.Column;
            var direct = fromGroupBy && column.Unit == MainUnit;
            if (direct && call.Function is AggregateFunction.Avg or AggregateFunction.CountDistinct)
            {
                //細かいグループと軸のグループが同じときだけ (まとめ直しが要るとき・読んだグループが 1 つの組に複数入るときはメモリで集計している)
                if (members.Count == 0) return call.Function == AggregateFunction.CountDistinct ? 0L : null;
                if (members.Count != 1) throw new InvalidOperationException();
                return members[0].Measures![call];
            }
            var values = members.Select(e => direct ? e.Measures![call] : ValueOf(e, call.Column)).Where(e => e != null).Select(e => e!).ToList();
            //値としての最小・最大 (選択リストは設定の順でなく文字で比べる)
            var definition = column.Kind == SalesforceColumnKind.Picklist ? null : column.Definition;
            switch (call.Function)
            {
                case AggregateFunction.CountDistinct:
                    return (long)values.Select(e => Soql.Key(column.Definition, e)).Distinct(column.Definition.TextComparer).Count();
                case AggregateFunction.Sum:
                    return values.Count == 0 ? null : values.Sum(Soql.ToDecimal);
                case AggregateFunction.Avg:
                    return values.Count == 0 ? null : values.Sum(Soql.ToDecimal) / values.Count;
                case AggregateFunction.Min:
                    return values.Count == 0 ? null : values.Aggregate((a, b) => Soql.CompareColumnValues(definition, a, b) <= 0 ? a : b);
                case AggregateFunction.Max:
                    return values.Count == 0 ? null : values.Aggregate((a, b) => Soql.CompareColumnValues(definition, a, b) >= 0 ? a : b);
                default:
                    throw new InvalidOperationException();
            }
        }

        static bool IsMatch(object? value, ConnectorComparison comparison, decimal right)
        {
            if (value == null) return false;
            var left = Soql.ToDecimal(value);
            return comparison switch
            {
                ConnectorComparison.Equal => left == right,
                ConnectorComparison.NotEqual => left != right,
                ConnectorComparison.LessThan => left < right,
                ConnectorComparison.LessThanOrEqual => left <= right,
                ConnectorComparison.GreaterThan => left > right,
                ConnectorComparison.GreaterThanOrEqual => left >= right,
                _ => throw new InvalidOperationException(),
            };
        }
    }
}
