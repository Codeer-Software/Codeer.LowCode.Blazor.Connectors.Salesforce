using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.DataIO.Db.Definition;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Server
{
    /// <summary>
    /// Salesforce のデータソース 1 つを受け持つコネクター。本体が渡す問い合わせを Salesforce の REST API (SOQL の照会・sObject の作成 / 更新 / 削除) の要求にする。
    /// ホストは本体に渡す IDbAccessor のコネクターにする: <c>new DbAccessor(dataSources) { Connectors = connections.Select(e => new SalesforceConnector(e, metadataFile)).ToArray() }</c>。
    /// 表の定義はメタ情報のファイルから読む (動いている間に Salesforce の describe を呼ばない。ファイルに無い表は無い)。
    /// Salesforce への書き込みはトランザクションに入らない (1 件ごとに確定し、ロールバックで戻らない)。
    /// ExecuteSqlField のストアドプロシージャは、フロー・呼び出し可能 Apex の実行にする (<see cref="CallProcedureAsync"/>)。
    /// </summary>
    public class SalesforceConnector : IDataSourceProcedureConnector
    {
        //Salesforce が進める版の列 (最終更新日時)。楽観ロックの版に使える
        const string LastModifiedDate = "LastModifiedDate";
        const string SystemModstamp = "SystemModstamp";

        readonly SalesforceConnection _connection;
        readonly SalesforceMetadataFile _metadataFile;

        /// <param name="connection">Salesforce への接続 (<see cref="SalesforceConnection.FromDataSources"/>)。</param>
        /// <param name="metadataFile">
        /// 表の定義の出所。デザイナは <see cref="SalesforceMetadataFile.FromProject"/>、Web アプリは <see cref="SalesforceMetadataFile.FromDeployedDesign"/>。
        /// </param>
        public SalesforceConnector(SalesforceConnection connection, SalesforceMetadataFile metadataFile)
        {
            _connection = connection;
            _metadataFile = metadataFile;
        }

        public string DataSourceName => _connection.Settings.Name;

        internal SalesforceConnection Connection => _connection;

        //表の定義 (無ければ null)。ファイルのダウンロードの確かめ用
        internal SalesforceTableDefinition? FindDefinition(string table) => _metadataFile.Find(DataSourceName, table);

        // ---------------------------------------------------------------- 定義

        //表の定義。表の定義を引くのはここだけ。無いときは理由 (メタ情報の更新が要る) を伝える例外
        SalesforceTableDefinition GetDefinition(string table)
            => _metadataFile.Find(DataSourceName, table) ?? throw _metadataFile.TableNotFound(DataSourceName, table);

        public Task<List<DbTableDefinition>> GetTableDefinitionsAsync()
            => Task.FromResult(_metadataFile.Load(DataSourceName).Select(e => e.ToTableDefinition()).ToList());

        public Task<DbTableDefinition?> GetTableDefinitionAsync(string tableName)
            => Task.FromResult<DbTableDefinition?>(GetDefinition(tableName).ToTableDefinition(tableName));

        // ---------------------------------------------------------------- 読み出し

        public async Task<ConnectorSelectResult> SelectAsync(ConnectorSelectQuery query)
        {
            //ファイルの疑似の列 (主表の Files) は照会に入れない。読む列から外して行の Id を足し、読んだ行の Id でまとめて読んだファイルの一覧を差し込む
            bool IsFiles(ConnectorColumnRef column) => column.JoinId == null && column.Name == SalesforceFiles.ColumnName;
            if (!query.Columns.Any(IsFiles) || !GetDefinition(query.Source.TableName).HasFilesColumn)
                return await SoqlExecutor.ReadAsync(_connection, SoqlBuilder.Select(query, GetDefinition));

            var columns = query.Columns.Where(e => !IsFiles(e)).ToList();
            columns.Add(new ConnectorColumnRef { Name = SalesforceTableDefinition.IdColumn });
            var result = await SoqlExecutor.ReadAsync(_connection, SoqlBuilder.Select(new ConnectorSelectQuery
            {
                Source = query.Source,
                Columns = columns,
                OrderBy = query.OrderBy,
                Limit = query.Limit,
                Offset = query.Offset,
                IncludeTotalCount = query.IncludeTotalCount,
            }, GetDefinition));

            static string? RowId(object?[] row) => row[^1] is { } id ? Soql.ToLongId(Soql.KeyText(id)) : null;
            var files = await SalesforceFiles.ReadAsync(_connection, result.Rows.Select(RowId).Where(e => e != null).Select(e => e!));
            for (var r = 0; r < result.Rows.Count; r++)
            {
                var source = result.Rows[r];
                var value = RowId(source) is { } id && files.TryGetValue(id, out var entries) ? SalesforceFiles.Format(entries) : SalesforceFiles.EmptyValue;
                var row = new object?[query.Columns.Count];
                for (int i = 0, s = 0; i < row.Length; i++) row[i] = IsFiles(query.Columns[i]) ? value : source[s++];
                result.Rows[r] = row;
            }
            return result;
        }

        public async Task<ConnectorAggregateResult> AggregateAsync(ConnectorAggregateQuery query)
            => await SoqlExecutor.AggregateAsync(_connection, SoqlBuilder.Aggregate(query, GetDefinition));

        // ---------------------------------------------------------------- 書き込み

        public async Task<ConnectorInsertResult> InsertAsync(ConnectorInsertCommand command)
        {
            var definition = GetDefinition(command.TableName);
            if (command.KeyColumnNames.Count != 1 || command.KeyColumnNames[0] != SalesforceTableDefinition.IdColumn) throw IdNotKey(definition);

            SalesforceFiles.Changes? files = null;
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var item in command.Values)
                {
                    if (IsFilesColumn(definition, item.ColumnName))
                    {
                        files = SalesforceFiles.ParseChanges(definition.Name, item.Value);
                        //新しい行に外すファイルは無い
                        if (files is { Remove.Count: > 0 })
                            throw new SalesforceException($"A new record of Salesforce object '{definition.Name}' has no files to remove (Remove of '{SalesforceFiles.ColumnName}').", SalesforceErrorKind.InvalidRequest);
                        continue;
                    }
                    var column = FindColumn(definition, item.ColumnName);
                    var value = Normalize(item.Value);
                    //Id は Salesforce が付ける。作成で値を入れられない項目 (数式・自動採番・監査項目など) と空の値は送らない (新しい行なので送らなければ空・既定値のまま)
                    if (column.Name == SalesforceTableDefinition.IdColumn || !column.Createable || value == null) continue;
                    writer.WritePropertyName(column.Name);
                    WriteValue(writer, column, value);
                }
                writer.WriteEndObject();
            }
            var id = await _connection.CreateAsync(definition.Name, stream.ToArray());
            //ファイルは行を作った後に足す (失敗したら例外。行は作られている)
            if (files != null) await SalesforceFiles.ApplyAsync(_connection, definition.Name, id, files);
            return new ConnectorInsertResult { KeyValues = new object[] { id } };
        }

        public async Task<ConnectorUpdateResult> UpdateAsync(ConnectorUpdateCommand command)
        {
            var definition = GetDefinition(command.TableName);
            var id = GetId(definition, command.Key);
            //Id の形でないキーの行は無い
            if (id == null) return new ConnectorUpdateResult { IsUpdated = false };

            var hasValues = false;
            SalesforceFiles.Changes? files = null;
            //更新できない項目に入っていた値 (今の値と同じなら送らない。違えば下で例外)
            var fixedValues = new List<(SalesforceColumnDefinition Column, object? Value)>();
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var item in command.Values)
                {
                    if (IsFilesColumn(definition, item.ColumnName))
                    {
                        files = SalesforceFiles.ParseChanges(definition.Name, item.Value);
                        continue;
                    }
                    var column = FindColumn(definition, item.ColumnName);
                    var value = Normalize(item.Value);
                    //版の列は Salesforce が進める (値が入っていても送らない)。キーと同じ値の Id も送らない
                    if (column.Name is LastModifiedDate or SystemModstamp) continue;
                    if (column.Name == SalesforceTableDefinition.IdColumn && value != null && Soql.KeyText(value) == id) continue;
                    if (!column.Updateable)
                    {
                        //作成でしか書けない項目 (主従の親の参照など)・数式・自動採番など。本体は一覧の行の更新にも親の値を入れて送るので、今の値と同じなら書かずに通す
                        fixedValues.Add((column, value));
                        continue;
                    }
                    writer.WritePropertyName(column.Name);
                    WriteValue(writer, column, value);
                    hasValues = true;
                }
                writer.WriteEndObject();
            }

            //版・条件のある更新と、送る列の無い更新は、先に照会で行を確かめる (確かめてから書くまでの間の別の更新は、最終更新日時の版のときだけ Salesforce が見つける)
            DateTimeOffset? ifUnmodifiedSince = null;
            var version = command.ExpectedVersion;
            if (version != null || command.Where != null || !hasValues || fixedValues.Count > 0)
            {
                var versionColumn = version == null ? null : FindColumn(definition, version.ColumnName);
                var isTimestamp = versionColumn is { Name: LastModifiedDate or SystemModstamp, Kind: SalesforceColumnKind.DateTime };

                var conditions = new List<ConnectorCondition>
                {
                    new ConnectorCompareCondition { Column = new() { Name = SalesforceTableDefinition.IdColumn }, Comparison = ConnectorComparison.Equal, Value = id },
                };
                if (version != null && !isTimestamp)
                {
                    //版の値が null なら「その列が空であること」
                    var column = new ConnectorColumnRef { Name = version.ColumnName };
                    var value = Normalize(version.Value);
                    conditions.Add(value == null
                        ? new ConnectorIsNullCondition { Column = column }
                        : new ConnectorCompareCondition { Column = column, Comparison = ConnectorComparison.Equal, Value = value });
                }
                if (command.Where != null) conditions.Add(command.Where);

                var scope = SoqlBuilder.Scope.Create(new ConnectorRowSource { TableName = command.TableName }, GetDefinition);
                var filter = await SoqlExecutor.ResolveAsync(_connection,
                    SoqlBuilder.Where(conditions.Count == 1 ? conditions[0] : new ConnectorAndCondition { Conditions = conditions }, scope, GetDefinition));
                if (filter is ConstNode { Value: false }) return new ConnectorUpdateResult { IsUpdated = false };

                //最終更新日時は両方読む (Salesforce が If-Unmodified-Since と比べるのがどちらでも、読んだ後の更新だけが弾かれるように、遅いほうを送る)
                var stamps = new[] { LastModifiedDate, SystemModstamp }.Select(definition.FindColumn)
                    .Where(e => e != null && e.Kind == SalesforceColumnKind.DateTime).Select(e => e!).ToList();
                var select = new List<string> { SalesforceTableDefinition.IdColumn };
                if (isTimestamp) select.AddRange(stamps.Select(e => e.Name));
                select.AddRange(fixedValues.Select(e => e.Column.Name).Where(e => !select.Contains(e, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase));
                var page = await _connection.QueryAsync("SELECT " + string.Join(", ", select) + " FROM " + definition.Name + Soql.WhereClause(filter));
                if (page.Records.Count == 0) return new ConnectorUpdateResult { IsUpdated = false };

                if (isTimestamp)
                {
                    var record = page.Records[0];
                    DateTime? Read(SalesforceColumnDefinition column)
                        => record.TryGetProperty(column.Name, out var element) && Soql.ConvertResult(column, element) is DateTime value ? Soql.TruncateToSecond(value) : null;
                    //版は秒まで比べる (Salesforce の日時は秒まで)
                    var current = Read(versionColumn!);
                    var expected = Normalize(version!.Value) is { } expectedValue && Soql.NormalizeFor(SalesforceColumnKind.DateTime, expectedValue) is DateTime utc
                        ? Soql.TruncateToSecond(utc) : (DateTime?)null;
                    if (current == null || expected == null || current.Value != expected.Value) return new ConnectorUpdateResult { IsUpdated = false };
                    var latest = stamps.Select(Read).Where(e => e != null).Select(e => e!.Value).DefaultIfEmpty(current.Value).Max();
                    ifUnmodifiedSince = new DateTimeOffset(DateTime.SpecifyKind(latest, DateTimeKind.Utc));
                }

                foreach (var (column, value) in fixedValues)
                {
                    var current = page.Records[0].TryGetProperty(column.Name, out var element) ? Normalize(Soql.ConvertResult(column, element)) : null;
                    if (!IsSameValue(column, current, value)) throw NotUpdateable(definition, column);
                }
            }

            //送る列が無い更新は書かない (条件に合う行があることは上で確かめた)。行が無い (404)・読んだ後に更新されていた (412) は「書けなかった」
            if (hasValues && !await _connection.UpdateAsync(definition.Name, id, stream.ToArray(), ifUnmodifiedSince)) return new ConnectorUpdateResult { IsUpdated = false };
            //ファイルは行を書けた後に変える (失敗したら例外。行は書けている)
            if (files != null) await SalesforceFiles.ApplyAsync(_connection, definition.Name, id, files);
            return new ConnectorUpdateResult { IsUpdated = true };
        }

        static SalesforceException NotUpdateable(SalesforceTableDefinition definition, SalesforceColumnDefinition column)
            => new($"Field '{column.Name}' of Salesforce object '{definition.Name}' cannot be updated (formula, auto number, system field, create-only field and so on).", SalesforceErrorKind.InvalidRequest);

        //更新できない項目の今の値と書く値が同じか (列の種類に寄せて比べる。Id・参照は 15 桁と 18 桁を同じに、チェックボックスの空は false)
        static bool IsSameValue(SalesforceColumnDefinition column, object? current, object? value)
        {
            if (column.Kind == SalesforceColumnKind.Boolean)
            {
                current ??= false;
                value ??= false;
            }
            if (current == null || value == null) return current == null && value == null;
            return column.TextComparer.Equals(Soql.Key(column, current), Soql.Key(column, value));
        }

        //ファイルの疑似の列 (書く値は SalesforceFiles が読み解く)
        static bool IsFilesColumn(SalesforceTableDefinition definition, string name) => definition.HasFilesColumn && name == SalesforceFiles.ColumnName;

        public async Task<ConnectorDeleteResult> DeleteAsync(ConnectorDeleteCommand command)
        {
            var definition = GetDefinition(command.TableName);
            //無い行 (Id の形でないキー・削除済み) の削除は何もしない
            if (GetId(definition, command.Key) is { } id) await _connection.DeleteAsync(definition.Name, id);
            return new ConnectorDeleteResult();
        }

        static SalesforceException IdNotKey(SalesforceTableDefinition definition)
            => new($"A record of Salesforce object '{definition.Name}' can only be written by its Id. Bind the Id field to the column '{SalesforceTableDefinition.IdColumn}'.");

        static SalesforceColumnDefinition FindColumn(SalesforceTableDefinition definition, string name)
            => definition.FindColumn(name) ?? throw new SalesforceException($"Salesforce object '{definition.Name}' has no field '{name}' in the metadata (or its type is not supported).");

        //キーは Id 1 つ。Id の形でない値 (空も) の行は無いので null
        static string? GetId(SalesforceTableDefinition definition, List<ConnectorColumnValue> key)
        {
            if (key.Count != 1 || key[0].ColumnName != SalesforceTableDefinition.IdColumn) throw IdNotKey(definition);
            var value = Normalize(key[0].Value);
            var text = value == null ? string.Empty : Soql.KeyText(value);
            return Soql.IsIdText(text) ? text : null;
        }

        //空の値: null・DBNull・長さ 0 の文字 (Salesforce は長さ 0 の文字と空を区別しない)
        static object? Normalize(object? value) => value is null or DBNull or string { Length: 0 } ? null : value;

        static SalesforceException InvalidValue(SalesforceColumnDefinition column, object value)
            => new($"A value of '{value.GetType().Name}' cannot be written to the Salesforce field '{column.Name}' ({column.Type}).", SalesforceErrorKind.InvalidRequest);

        /// <summary>
        /// 要求の本文の値。空は JSON の null (項目を空にする)。チェックボックスは空にできないので false。
        /// 数は JSON の数・日付は yyyy-MM-dd・日時は UTC・時刻は HH:mm:ss.fffZ・ほかは文字。
        /// </summary>
        static void WriteValue(Utf8JsonWriter writer, SalesforceColumnDefinition column, object? value)
        {
            if (value == null)
            {
                if (column.Kind == SalesforceColumnKind.Boolean) writer.WriteBooleanValue(false);
                else writer.WriteNullValue();
                return;
            }
            switch (column.Kind)
            {
                case SalesforceColumnKind.Boolean:
                    writer.WriteBooleanValue(value switch
                    {
                        bool b => b,
                        string s when bool.TryParse(s, out var parsed) => parsed,
                        sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal => Soql.ToDecimal(value) != 0,
                        _ => throw InvalidValue(column, value),
                    });
                    break;
                case SalesforceColumnKind.Integer:
                case SalesforceColumnKind.Number:
                    {
                        var number = value switch
                        {
                            string s => decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed
                                : throw new SalesforceException($"'{s}' is not a number (Salesforce field '{column.Name}').", SalesforceErrorKind.InvalidRequest),
                            sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal or bool => Soql.ToDecimal(value),
                            _ => throw InvalidValue(column, value),
                        };
                        //末尾の 0 を落とす (12.50 → 12.5)
                        writer.WriteNumberValue(number / 1.000000000000000000000000000000000m);
                        break;
                    }
                case SalesforceColumnKind.Date:
                    writer.WriteStringValue(value switch
                    {
                        DateOnly date => Soql.FormatDate(date),
                        DateTime dateTime => Soql.FormatDate(DateOnly.FromDateTime(dateTime)),
                        DateTimeOffset offset => Soql.FormatDate(DateOnly.FromDateTime(offset.DateTime)),
                        string s => s,
                        _ => throw InvalidValue(column, value),
                    });
                    break;
                case SalesforceColumnKind.DateTime:
                    writer.WriteStringValue(value switch
                    {
                        DateTime dateTime => Soql.FormatDateTimeValue(Soql.ToUtc(dateTime)),
                        DateTimeOffset offset => Soql.FormatDateTimeValue(offset.UtcDateTime),
                        DateOnly date => Soql.FormatDateTimeValue(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)),
                        string s => s,
                        _ => throw InvalidValue(column, value),
                    });
                    break;
                case SalesforceColumnKind.Time:
                    writer.WriteStringValue(value switch
                    {
                        TimeOnly time => Soql.FormatTime(time),
                        TimeSpan span when TimeSpan.Zero <= span && span < TimeSpan.FromDays(1) => Soql.FormatTime(TimeOnly.FromTimeSpan(span)),
                        DateTime dateTime => Soql.FormatTime(TimeOnly.FromDateTime(dateTime)),
                        string s => s,
                        _ => throw InvalidValue(column, value),
                    });
                    break;
                default:
                    writer.WriteStringValue(value switch
                    {
                        string s => s,
                        bool or DateOnly or TimeOnly or DateTime or DateTimeOffset or decimal => Soql.KeyText(value),
                        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
                    });
                    break;
            }
        }

        // ---------------------------------------------------------------- フロー・呼び出し可能 Apex

        //処理の名前: flow/<フローの API 名> か apex/<クラス名>。名前は英数字と _ だけ (名前空間の ns__Name も)
        static readonly Regex ProcedureName = new(@"^(flow|apex)/([A-Za-z0-9_]+)\z", RegexOptions.CultureInvariant);

        /// <summary>
        /// 名前で呼ぶ処理 (ExecuteSqlField のストアドプロシージャ) を、フロー (flow/API 名) か呼び出し可能 Apex (apex/クラス名) として実行する
        /// (POST actions/custom/flow/{名前}・actions/custom/apex/{名前})。ほかの形の名前は送らずに断る。
        /// 引数は名前 → 値の 1 つの入力 ({"inputs":[{...}]})。値は書き込みと同じ書き方 (空は null・日付は yyyy-MM-dd・日時は UTC・数は数)。
        /// 出力は outputValues の同じ名前の値 (無ければ null)、戻り値は outputValues の output (無ければ null)。送り直さない。
        /// </summary>
        public async Task<ConnectorProcedureResult> CallProcedureAsync(ConnectorProcedureCall call)
        {
            var match = ProcedureName.Match(call.Name);
            if (!match.Success)
                throw new SalesforceException($"'{call.Name}' cannot be run on Salesforce. Write the name as flow/<flow API name> or apex/<invocable Apex class name> (letters, digits and _ only).",
                    SalesforceErrorKind.InvalidRequest);

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteStartArray("inputs");
                writer.WriteStartObject();
                foreach (var argument in call.Arguments)
                {
                    writer.WritePropertyName(argument.Name);
                    WriteArgument(writer, Normalize(argument.Value));
                }
                writer.WriteEndObject();
                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            var outputs = await _connection.InvokeActionAsync(match.Groups[1].Value, match.Groups[2].Value, stream.ToArray());
            object? Output(string name) => outputs is { } values && values.TryGetProperty(name, out var value) ? ReadOutput(value) : null;
            return new ConnectorProcedureResult { ReturnValue = Output("output"), OutputValues = call.OutputNames.Select(Output).ToArray() };
        }

        //引数の値 (列の型が無いので値の型で書く。書き方は WriteValue と同じ)
        static void WriteArgument(Utf8JsonWriter writer, object? value)
        {
            switch (value)
            {
                case null:
                    writer.WriteNullValue();
                    break;
                case string s:
                    writer.WriteStringValue(s);
                    break;
                case bool b:
                    writer.WriteBooleanValue(b);
                    break;
                case sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal:
                    //末尾の 0 を落とす (12.50 → 12.5)
                    writer.WriteNumberValue(Soql.ToDecimal(value) / 1.000000000000000000000000000000000m);
                    break;
                case DateOnly date:
                    writer.WriteStringValue(Soql.FormatDate(date));
                    break;
                case DateTime dateTime:
                    writer.WriteStringValue(Soql.FormatDateTimeValue(Soql.ToUtc(dateTime)));
                    break;
                case DateTimeOffset offset:
                    writer.WriteStringValue(Soql.FormatDateTimeValue(offset.UtcDateTime));
                    break;
                case TimeOnly time:
                    writer.WriteStringValue(Soql.FormatTime(time));
                    break;
                default:
                    writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                    break;
            }
        }

        //出力の値は JSON の型のまま (文字・整数は long・ほかの数は decimal・bool・null)。オブジェクトと配列は JSON の文字
        static object? ReadOutput(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.TryGetInt64(out var integer) ? (object)integer : Soql.TryReadNumber(value, out var number) ? (object)number : value.GetRawText(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => value.GetRawText(),
        };
    }
}
