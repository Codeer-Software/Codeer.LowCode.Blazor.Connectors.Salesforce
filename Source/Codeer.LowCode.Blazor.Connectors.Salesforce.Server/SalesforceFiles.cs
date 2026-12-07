using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataIO.Db;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Server
{
    /// <summary>
    /// ファイル (Salesforce Files) の疑似の列 Files の値 (JSON の文字) の読み解きと、Salesforce への要求。
    /// 読むと、その行に付いているファイルの一覧 [{"LinkId","VersionId","Name","Size"}] (無ければ [])。
    /// 書く値は {"Add":[{"Name","Base64"}],"Remove":["LinkId"]}。それ以外 (読んだ一覧のまま・null・空の文字) は送らない。
    /// ホストのダウンロードの口は <see cref="GetFileAsync"/> を呼ぶ。
    /// </summary>
    public static class SalesforceFiles
    {
        /// <summary>疑似の列の名前。</summary>
        internal const string ColumnName = "Files";

        /// <summary>本体の表の定義 (DbColumnDefinition.RawDbTypeName) での疑似の列の型の名前。</summary>
        internal const string RawTypeName = SalesforceTableDefinition.RawTypePrefix + "files";

        /// <summary>レコードとファイルの関連付けのオブジェクト。</summary>
        internal const string LinkObject = "ContentDocumentLink";

        /// <summary>関連付けの、付いているレコードを指す項目。</summary>
        internal const string LinkedEntityColumn = "LinkedEntityId";

        /// <summary>ファイルの版 (中身) のオブジェクト。</summary>
        internal const string VersionObject = "ContentVersion";

        /// <summary>ファイルのフィールド (クライアント用パッケージの SalesforceFilesFieldDesign) の型の名前。このパッケージはクライアント用パッケージを参照しないので名前で見る。</summary>
        internal const string FilesFieldDesignTypeFullName = "Codeer.LowCode.Blazor.Connectors.Salesforce.SalesforceFilesFieldDesign";

        // ---------------------------------------------------------------- ダウンロード

        /// <summary>
        /// ファイルのフィールドのファイル 1 つを、現在の利用者の権限で読む (ホストのダウンロードの Controller から呼ぶ)。
        /// 手順: モジュールが Salesforce のデータソース (db のコネクターが <see cref="SalesforceConnector"/>) で、フィールドがファイルのフィールド (疑似の列 Files) で、Id のフィールドが Id の列であることを確かめる →
        /// io の通常の読み出し (モジュール・行・フィールドの権限が効く) でそのレコードのそのフィールドを読む (読めないフィールドは本体がデータから外す) →
        /// 読んだ一覧に versionId があるときだけ、一覧の側の Id で Salesforce から中身を読む (クライアントの文字を URL に入れない)。
        /// どれかが満たせなければ null (理由は区別しない。失敗でも例外を投げない)。
        /// </summary>
        /// <param name="db">io に渡したアクセサ (SalesforceConnector をコネクターに持つ IDbAccessor)。</param>
        /// <param name="io">現在の利用者の ModuleDataIO。</param>
        /// <param name="designData">io と同じデザイン。</param>
        /// <param name="versionId">読むファイルの版の Id (フィールドの値の一覧の VersionId)。</param>
        public static async Task<SalesforceFile?> GetFileAsync(IDbAccessor db, ModuleDataIO io, DesignData designData, string? moduleName, string? id, string? fieldName, string? versionId)
        {
            try
            {
                if (string.IsNullOrEmpty(moduleName) || string.IsNullOrEmpty(fieldName) || string.IsNullOrEmpty(id) || string.IsNullOrEmpty(versionId)) return null;
                if (!Soql.IsIdText(versionId)) return null;

                var module = designData.Modules.Find(moduleName);
                if (module == null || string.IsNullOrEmpty(module.DataSourceName)) return null;
                if (db.GetConnector(module.DataSourceName) is not SalesforceConnector connector) return null;
                var field = module.Fields.FirstOrDefault(e => e.Name == fieldName);
                if (field?.TypeFullName != FilesFieldDesignTypeFullName) return null;
                if (field.GetDbColumn("Value") != ColumnName) return null;
                if (connector.FindDefinition(module.DbTable) is not { HasFilesColumn: true }) return null;
                var idField = module.Fields.OfType<IdFieldDesign>().FirstOrDefault();
                if (idField == null || idField.DbColumn != SalesforceTableDefinition.IdColumn) return null;

                var condition = new SearchCondition(moduleName)
                {
                    Condition = MultiMatchCondition.And(new FieldValueMatchCondition
                    {
                        SearchTargetVariable = idField.Name + ".Value",
                        Comparison = MatchComparison.Equal,
                        Value = MultiTypeValue.Create(id),
                    }),
                };
                condition.SelectFields.Add(idField.Name);
                condition.SelectFields.Add(fieldName);
                var rows = (await io.GetListAsync(condition, 0)).Items;
                if (rows.Count != 1 || !rows[0].Fields.TryGetValue(fieldName, out var data) || data is not ValueFieldDataBase<string> value) return null;

                //読むのは、本体が読んだ行の一覧にある版だけ (ほかのレコードのファイル・付いていないファイルの Id は通さない)。URL に入れる Id も一覧の側のもの
                var wanted = Soql.ToLongId(versionId);
                var entry = ParseEntries(value.Value).FirstOrDefault(e => Soql.IsIdText(e.VersionId) && Soql.ToLongId(e.VersionId) == wanted);
                if (entry == null) return null;

                var content = await connector.Connection.ReadVersionDataAsync(entry.VersionId);
                return content == null ? null : new SalesforceFile(entry.Name, content);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ---------------------------------------------------------------- 読んだ値

        /// <summary>行に付いているファイル 1 つ。LinkId は関連付け (ContentDocumentLink)、VersionId は最新の版 (ContentVersion) の Id。</summary>
        internal sealed record Entry(string LinkId, string VersionId, string Name, long Size);

        /// <summary>ファイルが無い行の値。</summary>
        internal const string EmptyValue = "[]";

        /// <summary>
        /// 画面に出す名前。Title に拡張子が付いていなければ ".拡張子" を足す (Salesforce の画面から付けたファイルは Title に拡張子が無い)。
        /// </summary>
        internal static string DisplayName(string? title, string? extension)
        {
            title ??= string.Empty;
            if (string.IsNullOrEmpty(extension)) return title;
            return title.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase) ? title : title + "." + extension;
        }

        /// <summary>一覧 → 列の値 (JSON の配列の文字)。順は Name → LinkId。</summary>
        internal static string Format(IEnumerable<Entry> entries)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                writer.WriteStartArray();
                foreach (var entry in entries.OrderBy(e => e.Name, StringComparer.Ordinal).ThenBy(e => e.LinkId, StringComparer.Ordinal))
                {
                    writer.WriteStartObject();
                    writer.WriteString("LinkId", entry.LinkId);
                    writer.WriteString("VersionId", entry.VersionId);
                    writer.WriteString("Name", entry.Name);
                    writer.WriteNumber("Size", entry.Size);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        /// <summary>列の値 (読んだ一覧) → 一覧。配列でない値・読めない値は空。</summary>
        internal static List<Entry> ParseEntries(string? value)
        {
            var list = new List<Entry>();
            if (string.IsNullOrWhiteSpace(value)) return list;
            JsonNode? root;
            try
            {
                root = JsonNode.Parse(value);
            }
            catch (JsonException)
            {
                return list;
            }
            if (root is not JsonArray array) return list;
            foreach (var item in array.OfType<JsonObject>())
            {
                list.Add(new Entry(GetString(item, "LinkId") ?? string.Empty, GetString(item, "VersionId") ?? string.Empty, GetString(item, "Name") ?? string.Empty,
                    item["Size"] is JsonValue s && s.TryGetValue<long>(out var size) ? size : 0));
            }
            return list;
        }

        const string SelectLinks =
            "SELECT Id, LinkedEntityId, ContentDocument.Title, ContentDocument.FileExtension, ContentDocument.ContentSize, ContentDocument.LatestPublishedVersionId FROM " +
            LinkObject + " WHERE " + LinkedEntityColumn + " IN (";

        /// <summary>
        /// 行 (Id) に付いているファイルを、まとめて 1 種類の照会で読む (行ごとに照会しない。Id が 1 回の照会の URL に収まらなければ組に分ける)。
        /// 戻り値のキーは 18 桁の Id。ファイルの無い行はキーが無い。読む関連付けは MaxRows まで (超えたらエラー)。
        /// </summary>
        internal static async Task<Dictionary<string, List<Entry>>> ReadAsync(SalesforceConnection connection, IEnumerable<string> ids)
        {
            var result = new Dictionary<string, List<Entry>>(StringComparer.Ordinal);
            var literals = ids.Where(Soql.IsIdText).Select(Soql.ToLongId).Distinct(StringComparer.Ordinal).Select(Soql.StringLiteral).ToList();
            if (literals.Count == 0) return result;

            var maxRows = connection.Settings.MaxRows;
            var count = 0;
            foreach (var batch in Soql.Batches(literals, Soql.ValueCost, Soql.FilterRoom(connection, SelectLinks + ")")))
            {
                foreach (var record in await SoqlExecutor.QueryAllAsync(connection, SelectLinks + string.Join(", ", batch) + ")", null, maxRows))
                {
                    if (maxRows < ++count)
                        throw new SalesforceException($"The records have more than {maxRows} files in total (MaxRows of the Salesforce data source). Narrow the condition or use paging.", SalesforceErrorKind.InvalidRequest);
                    var linkId = SalesforceTableDefinition.GetString(record, "Id");
                    var owner = SalesforceTableDefinition.GetString(record, LinkedEntityColumn);
                    if (string.IsNullOrEmpty(linkId) || string.IsNullOrEmpty(owner)) continue;
                    //親 (ContentDocument) は、キーが無い・null でも「読めない文書」として名前なしで出す (関連付けは外せる)
                    var document = record.TryGetProperty("ContentDocument", out var parent) && parent.ValueKind == JsonValueKind.Object ? parent : (JsonElement?)null;
                    string? Text(string name) => document == null ? null : SalesforceTableDefinition.GetString(document.Value, name);
                    var size = document != null && document.Value.TryGetProperty("ContentSize", out var s) && Soql.TryReadNumber(s, out var number) && 0 <= number && number <= long.MaxValue
                        ? (long)decimal.Truncate(number) : 0;
                    var key = Soql.ToLongId(owner);
                    if (!result.TryGetValue(key, out var list)) result[key] = list = new();
                    list.Add(new Entry(linkId, Text("LatestPublishedVersionId") ?? string.Empty, DisplayName(Text("Title"), Text("FileExtension")), size));
                }
            }
            return result;
        }

        /// <summary>1 つの行に付いている関連付け (ContentDocumentLink) の Id (18 桁にそろえたもの)。外す関連付けがその行のものかを確かめるのに使う。</summary>
        internal static async Task<HashSet<string>> ReadLinkIdsAsync(SalesforceConnection connection, string id)
        {
            var soql = $"SELECT Id FROM {LinkObject} WHERE {LinkedEntityColumn} = {Soql.StringLiteral(id)}";
            var links = new HashSet<string>(StringComparer.Ordinal);
            foreach (var record in await SoqlExecutor.QueryAllAsync(connection, soql, null, connection.Settings.MaxRows))
            {
                if (SalesforceTableDefinition.GetString(record, "Id") is { Length: > 0 } linkId) links.Add(Soql.ToLongId(linkId));
            }
            return links;
        }

        // ---------------------------------------------------------------- 書く値

        /// <summary>足すファイル 1 つ。</summary>
        internal sealed record NewFile(string Name, string Base64);

        /// <summary>書き込みの値の中身。Remove は関連付けの Id (送られた文字のまま・重ねなし)。</summary>
        internal sealed record Changes(List<NewFile> Add, List<string> Remove);

        /// <summary>
        /// 書き込みの値 → 変更。送らない値 (null・空の文字・JSON のオブジェクトでない値 = 読んだ一覧のまま・Add も Remove も無い / 空) は null。
        /// JSON として読めない・Add / Remove が配列でない・Name が空・Base64 が読めない / 空・Remove が Id の形でない は SalesforceException (InvalidRequest)。
        /// </summary>
        internal static Changes? ParseChanges(string table, object? value)
        {
            if (value == null || value is DBNull) return null;
            if (value is not string text) throw Invalid(table, "the value is not text");
            if (string.IsNullOrWhiteSpace(text)) return null;

            JsonNode? root;
            try
            {
                root = JsonNode.Parse(text);
            }
            catch (JsonException e)
            {
                throw new SalesforceException(Message(table, "the value is not JSON"), SalesforceErrorKind.InvalidRequest, e);
            }
            if (root is not JsonObject item) return null;

            var add = new List<NewFile>();
            if (item["Add"] is { } addNode)
            {
                if (addNode is not JsonArray files) throw Invalid(table, "Add is not an array");
                foreach (var file in files)
                {
                    if (file is not JsonObject entry) throw Invalid(table, "an item of Add is not a JSON object");
                    var name = GetString(entry, "Name");
                    if (string.IsNullOrWhiteSpace(name)) throw Invalid(table, "a file to add has no Name");
                    var base64 = GetString(entry, "Base64");
                    if (base64 == null) throw Invalid(table, $"the Base64 of '{name}' is not text");
                    if (base64.Length == 0) throw Invalid(table, $"the file '{name}' is empty");
                    var buffer = new byte[base64.Length / 4 * 3];
                    if (base64.Length % 4 != 0 || !Convert.TryFromBase64String(base64, buffer, out var length)) throw Invalid(table, $"the Base64 of '{name}' cannot be read");
                    if (length == 0) throw Invalid(table, $"the file '{name}' is empty");
                    add.Add(new NewFile(name, base64));
                }
            }

            var remove = new List<string>();
            if (item["Remove"] is { } removeNode)
            {
                if (removeNode is not JsonArray links) throw Invalid(table, "Remove is not an array");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var link in links)
                {
                    var linkId = link is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
                    if (linkId == null || !Soql.IsIdText(linkId)) throw Invalid(table, "an item of Remove is not an Id");
                    if (seen.Add(Soql.ToLongId(linkId))) remove.Add(linkId);
                }
            }
            return add.Count == 0 && remove.Count == 0 ? null : new Changes(add, remove);
        }

        /// <summary>
        /// ファイルを足す要求の本文 (POST sobjects/ContentVersion): Title = 名前から拡張子を除いたもの・PathOnClient = 名前・VersionData = Base64・FirstPublishLocationId = 付ける行の Id。
        /// 名前に拡張子が無い (. が無い・先頭だけ) なら Title も名前のまま。
        /// </summary>
        internal static byte[] CreateVersionBody(NewFile file, string recordId)
        {
            var dot = file.Name.LastIndexOf('.');
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("Title", 0 < dot ? file.Name[..dot] : file.Name);
                writer.WriteString("PathOnClient", file.Name);
                writer.WriteString("VersionData", file.Base64);
                writer.WriteString("FirstPublishLocationId", recordId);
                writer.WriteEndObject();
            }
            return stream.ToArray();
        }

        /// <summary>
        /// 行を書いた後の、ファイルの変更の実行: 外す (関連付けの削除) → 足す (版の作成と関連付け) の順。
        /// 外す関連付けは、先にその行の関連付けを照会で読み、その中にあるものだけを消す。無いもの (もう外れている・ほかの行のもの。照会では区別できない) は飛ばして続ける = ほかの行の関連付けは消さない。
        /// 消すのは関連付けだけ (ファイルそのものは消さない)。もう無い関連付け (404) は外れたものとする。
        /// 途中で失敗したら例外 (行は書けている・済んだ分は戻らない)。送り直さない。例外の種類は、元の種類によらず WriteResultUnknown
        /// (行は保存済みなので「やり直してください」と案内される種類にしない。元の種類とエラーコードは文言と InnerException)。
        /// </summary>
        internal static async Task ApplyAsync(SalesforceConnection connection, string table, string id, Changes changes)
        {
            try
            {
                if (changes.Remove.Count != 0)
                {
                    var owned = await ReadLinkIdsAsync(connection, id);
                    foreach (var linkId in changes.Remove.Where(e => owned.Contains(Soql.ToLongId(e)))) await connection.DeleteAsync(LinkObject, linkId);
                }
                foreach (var file in changes.Add) await connection.CreateAsync(VersionObject, CreateVersionBody(file, id));
            }
            catch (SalesforceException e)
            {
                var code = e.ErrorCode.Length == 0 ? string.Empty : ", " + e.ErrorCode;
                throw new SalesforceException($"The record '{id}' of Salesforce object '{table}' was saved, but its files were not completely saved (files already removed or added stay as they are). " +
                    $"Check the record before saving again. The error ({e.Kind}{code}): {e.Message}",
                    SalesforceErrorKind.WriteResultUnknown, e.StatusCode, e.ErrorCode, e);
            }
        }

        static string? GetString(JsonObject item, string name)
            => item[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

        static string Message(string table, string reason)
            => $"The value of the files ('{ColumnName}') of Salesforce object '{table}' is invalid: {reason}. " +
               "Write a JSON object of the files to add and the links to remove ({\"Add\":[{\"Name\",\"Base64\"}],\"Remove\":[\"<LinkId>\"]}).";

        static SalesforceException Invalid(string table, string reason)
            => new(Message(table, reason), SalesforceErrorKind.InvalidRequest);
    }
}
