using Codeer.LowCode.Blazor.DesignLogic;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Server
{
    /// <summary>
    /// オブジェクトと項目の定義 (メタ情報) を保存したファイル (salesforce.&lt;データソース名&gt;.metadata.json)。デザインのプロジェクトのサーバー専用ファイルに置き、
    /// デザインと一緒に配られる (App.zip に入る)。デザイナも Web アプリもこのファイルから表の定義を読む (動いている間に Salesforce の describe を呼ばない)。
    /// 接続の情報 (URL・クライアントの鍵と秘密・トークン) は入らない。表示名と選択リストの値は画面を作るときの手がかり (実行時は選択リストの値の順だけ使う)。
    /// </summary>
    public sealed class SalesforceMetadataFile
    {
        sealed class FileData
        {
            /// <summary>定義を読んだときの API の版。</summary>
            public string? ApiVersion { get; set; }
            public List<SalesforceTableDefinition?>? Objects { get; set; }
        }

        //false・0・null は書かない (項目の数が多いのでファイルを小さくする。読むときは無いキーが false・0・null)
        static readonly JsonSerializerOptions _jsonOptions = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        };

        static readonly ConcurrentDictionary<string, SemaphoreSlim> _updateLocks = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>読んだ定義。作ったあと書き換えない (読む側はロックなしで使える)。</summary>
        sealed class Metadata
        {
            public List<SalesforceTableDefinition> Tables { get; }
            public Dictionary<string, SalesforceTableDefinition> ByName { get; } = new(StringComparer.Ordinal);

            public Metadata(List<SalesforceTableDefinition> tables)
            {
                Tables = tables;
                foreach (var table in tables) ByName.TryAdd(table.Name, table);
            }
        }

        //読んだ定義 (場所とデータソースごと)。中身 (プロジェクト) か App.zip の更新日時と大きさ (配られたデザイン) が変わるまで使い回す。
        //同じ場所を同時に読み直すのは 1 つだけ (Entry のロック)
        sealed class Entry
        {
            public object Sync { get; } = new();
            public (object Stamp, Metadata Metadata)? Loaded { get; set; }
        }

        static readonly ConcurrentDictionary<string, Entry> _cache = new(StringComparer.OrdinalIgnoreCase);

        readonly string _directory;
        readonly bool _isDeployedDesign;
        readonly Metadata? _fixed;

        SalesforceMetadataFile(string directory, bool isDeployedDesign)
        {
            //空は今のフォルダ (本体が App.zip を探す場所と同じ)
            _directory = string.IsNullOrEmpty(directory) ? Directory.GetCurrentDirectory() : Path.GetFullPath(directory);
            _isDeployedDesign = isDeployedDesign;
        }

        SalesforceMetadataFile(Metadata metadata)
        {
            _directory = string.Empty;
            _fixed = metadata;
        }

        /// <summary>デザインのプロジェクトのファイル (デザイナ用)。</summary>
        /// <param name="projectDirectory">デザインのプロジェクトのフォルダ。</param>
        public static SalesforceMetadataFile FromProject(string projectDirectory) => new(projectDirectory, false);

        /// <summary>配られたデザイン (App.zip) の中のファイル (Web アプリ用)。App.zip が差し替わると次の読み出しから新しい内容になる。</summary>
        /// <param name="designFileDirectory">App.zip のあるフォルダ。</param>
        public static SalesforceMetadataFile FromDeployedDesign(string designFileDirectory) => new(designFileDirectory, true);

        /// <summary>ファイルの中身を直接渡す (テスト)。どのデータソース名でもこの内容を返す。</summary>
        internal static SalesforceMetadataFile FromContent(string json) => new(new Metadata(Parse(Encoding.UTF8.GetBytes(json), "(content)")));

        //データソース名の文字 (日本語なども含む)・数字・_・-・. 以外は _ (OS に依らない。Windows のデザイナと Linux の Web アプリで同じ名前になる)
        internal static string GetFileName(string dataSourceName)
            => $"salesforce.{string.Concat(dataSourceName.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_'))}.metadata.json";

        /// <summary>
        /// Salesforce からオブジェクトと項目の定義 (describe) を読み直して、プロジェクトのサーバー専用ファイルに保存する (次のデプロイでデザインと一緒に配られる)。
        /// 取り込むオブジェクトは接続文字列の Objects (空なら既定の絞り込み)。選択リストの値も入る。
        /// 読めなければファイルを変えない。書き終えてから置き換える (途中で失敗しても前のファイルが残る)。同じファイルの更新は直列にする。
        /// </summary>
        /// <param name="connection">Salesforce への接続。</param>
        /// <param name="projectDirectory">デザインのプロジェクトのフォルダ。</param>
        public static async Task UpdateAsync(SalesforceConnection connection, string projectDirectory)
        {
            var fileName = GetFileName(connection.Settings.Name);
            var updateLock = _updateLocks.GetOrAdd(Path.Combine(Path.GetFullPath(projectDirectory), fileName), _ => new SemaphoreSlim(1, 1));
            await updateLock.WaitAsync();
            try
            {
                var tables = await connection.ReadTableDefinitionsAsync();
                var bytes = Serialize(connection.Settings.ApiVersion, tables);
                //書く内容を読み直して、同じ定義になることを確かめてから書く
                var written = Parse(bytes, fileName);
                if (written.Count != tables.Count || written.Sum(e => e.Fields.Count) != tables.Sum(e => e.Fields.Count))
                    throw new SalesforceException($"The Salesforce metadata file '{fileName}' could not be written correctly.");
                DesignDataFileManager.WriteProjectServerFile(projectDirectory, fileName, bytes);
            }
            finally
            {
                updateLock.Release();
            }
        }

        internal static byte[] Serialize(string apiVersion, List<SalesforceTableDefinition> tables)
        {
            var data = new FileData { ApiVersion = apiVersion, Objects = tables.OrderBy(e => e.Name, StringComparer.Ordinal).ToList<SalesforceTableDefinition?>() };
            return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data, _jsonOptions));
        }

        /// <summary>このファイルの表の定義。ファイルが無ければ空。</summary>
        internal List<SalesforceTableDefinition> Load(string dataSourceName) => LoadMetadata(dataSourceName).Tables;

        /// <summary>表 1 つの定義。ファイルに無ければ null。名前は大文字小文字まで一致するものだけ。</summary>
        internal SalesforceTableDefinition? Find(string dataSourceName, string table) => LoadMetadata(dataSourceName).ByName.GetValueOrDefault(table);

        Metadata LoadMetadata(string dataSourceName)
        {
            if (_fixed != null) return _fixed;
            var fileName = GetFileName(dataSourceName);
            var entry = _cache.GetOrAdd((_isDeployedDesign ? "zip|" : "project|") + _directory + "|" + fileName, _ => new Entry());
            lock (entry.Sync)
            {
                if (_isDeployedDesign)
                {
                    //App.zip の更新日時と大きさで差し替えを知る (読む前に取る。読む間に差し替わっても、次の読み出しで日時が違うので読み直す)
                    var stamp = ZipStamp();
                    if (entry.Loaded is { } loaded && loaded.Stamp.Equals(stamp)) return loaded.Metadata;
                    using var stream = DesignDataFileManager.GetServerFile(_directory, fileName);
                    var metadata = new Metadata(stream == null ? new() : Parse(stream.ToArray(), fileName));
                    entry.Loaded = (stamp, metadata);
                    return metadata;
                }
                else
                {
                    //プロジェクトのファイルは中身で比べる (読むのは毎回。解釈は変わったときだけ)
                    var bytes = DesignDataFileManager.ReadProjectServerFile(_directory, fileName);
                    var content = bytes == null ? string.Empty : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) + ":" + bytes.Length;
                    if (entry.Loaded is { } loaded && loaded.Stamp.Equals(content)) return loaded.Metadata;
                    var metadata = new Metadata(bytes == null ? new() : Parse(bytes, fileName));
                    entry.Loaded = (content, metadata);
                    return metadata;
                }
            }
        }

        //App.zip の名前は本体の配置の決まり (DesignDataFileManager が読む <フォルダ>/App.zip)
        (bool Exists, DateTime LastWriteTimeUtc, long Length) ZipStamp()
        {
            var zip = new FileInfo(Path.Combine(_directory, "App.zip"));
            return zip.Exists ? (true, zip.LastWriteTimeUtc, zip.Length) : (false, default, 0);
        }

        /// <summary>表がファイルに無いときのエラー (どこを直せばよいかを入れる)。</summary>
        internal SalesforceException TableNotFound(string dataSourceName, string table)
            => new(_isDeployedDesign
                ? $"Table '{table}' is not in the Salesforce metadata ({GetFileName(dataSourceName)}) of the deployed design. Update the Salesforce metadata in the designer and deploy the design again."
                : $"Table '{table}' is not in the Salesforce metadata ({GetFileName(dataSourceName)}) of the design project. Update the Salesforce metadata (Tools menu of the designer).",
                SalesforceErrorKind.NotFound);

        static List<SalesforceTableDefinition> Parse(byte[] bytes, string fileName)
        {
            FileData? data;
            try
            {
                data = JsonSerializer.Deserialize<FileData>(bytes, _jsonOptions);
            }
            catch (JsonException e)
            {
                throw new SalesforceException($"The Salesforce metadata file '{fileName}' cannot be read. Update the Salesforce metadata again.", SalesforceErrorKind.NotSupported, e);
            }
            var tables = new List<SalesforceTableDefinition>();
            foreach (var table in data?.Objects ?? new())
            {
                //手で直したファイルの null (要素・Fields)・SOQL に書けない名前・列にしない型は無いものとして読む (SOQL に埋める名前は必ずここを通った定義のもの)
                if (table == null || !SalesforceTableDefinition.IsUsableName(table.Name)) continue;
                table.Fields = (table.Fields ?? new()).Where(e => e != null && SalesforceTableDefinition.IsUsableName(e.Name) && SalesforceTableDefinition.GetKind(e.Type ?? string.Empty) != null)
                    .DistinctBy(e => e.Name, StringComparer.Ordinal).ToList();
                foreach (var field in table.Fields)
                {
                    //関係名・参照先も SOQL に書く名前。書けない名前は無いものにする
                    if (!SalesforceTableDefinition.IsUsableName(field.RelationshipName)) field.RelationshipName = null;
                    field.ReferenceTo = field.ReferenceTo?.Where(SalesforceTableDefinition.IsUsableName).ToList();
                    if (field.ReferenceTo is { Count: 0 }) field.ReferenceTo = null;
                    field.PicklistValues?.RemoveAll(e => e == null || e.Value == null);
                }
                if (table.IsUsable() && !tables.Any(e => e.Name == table.Name)) tables.Add(table);
            }
            return tables;
        }
    }
}
