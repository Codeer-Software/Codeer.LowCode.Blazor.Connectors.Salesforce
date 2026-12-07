using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Salesforce.Mock
{
    /// <summary>
    /// Salesforce の REST API のモック。オブジェクトの定義・行 (メモリ)・設定・発行したトークン・受けた要求の記録・仕込んだ障害を持つ。
    /// HTTP への結び付けは <see cref="MockSalesforceEndpoints.MapMockSalesforce"/>。インスタンスごとに独立している (テストごとに作る)。
    /// 応える要求と実物との違いは Docs/SalesforceMock.md。
    /// </summary>
    public sealed partial class MockSalesforce
    {
        /// <summary>既定のクライアント ID (架空の値)。</summary>
        public const string DefaultClientId = "mock-client-id";

        /// <summary>既定のクライアントシークレット (架空の値)。</summary>
        public const string DefaultClientSecret = "mock-client-secret";

        /// <summary>受け付ける URI (パス + クエリ・エンコード後) の長さ。超えると 414。URI とヘッダーの合計がこれを超えると 431 (実物の上限)。</summary>
        public const int MaxUriBytes = 16_384;

        /// <summary>composite/batch の 1 回の要求の数の上限。</summary>
        public const int MaxBatchRequests = 25;

        /// <summary>OFFSET の上限 (超えると 400 NUMBER_OUTSIDE_VALID_RANGE)。</summary>
        public const int MaxOffset = Soql.SoqlEngine.MaxOffset;

        /// <summary>1 つの文字リテラルの長さの上限。</summary>
        public const int MaxStringLiteralLength = Soql.SoqlLexer.MaxStringLiteralLength;

        /// <summary>SOQL の長さの上限 (文字)。</summary>
        public const int MaxSoqlLength = Soql.SoqlEngine.MaxSoqlLength;

        static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        readonly object _lock = new();
        readonly MockStore _store;
        readonly List<MockRecordedRequest> _requests = new();
        readonly HashSet<string> _tokens = new(StringComparer.Ordinal);
        readonly Dictionary<string, Cursor> _cursors = new(StringComparer.Ordinal);
        long _tokenSerial;
        long _cursorSerial;
        long _apiUsage;

        /// <summary>実物の挙動が不明なものの切り替え (作ったあとに差し替えてよい)。</summary>
        public SalesforceMockOptions Options { get; set; } = new();

        /// <summary>応える API の版 (mock-data.json の apiVersion。既定 68.0)。/services/data/v{版} がこれ以外なら 404。</summary>
        public string ApiVersion { get; set; }

        /// <summary>トークンの要求で確かめるクライアント ID。</summary>
        public string ClientId { get; set; }

        /// <summary>トークンの要求で確かめるクライアントシークレット。</summary>
        public string ClientSecret { get; set; }

        /// <summary>トークンの応答の instance_url。null なら要求のホスト (scheme://host[:port])・空文字ならキーごと返さない。</summary>
        public string? InstanceUrl { get; set; }

        /// <summary>今の時刻 (UTC)。作成日時・更新日時に使う (秒までに切る)。テストで固定してよい。</summary>
        public Func<DateTime> Clock
        {
            get => _store.Clock;
            set => _store.Clock = value;
        }

        /// <summary>実行ユーザー (mock-data.json の runAsUser) の Id。CreatedById / LastModifiedById / OwnerId の既定。</summary>
        public string? RunAsUserId => _store.RunAsUserId;

        /// <summary>オブジェクトの定義 (mock-data.json の順)。項目のフラグはテストで変えてよい。</summary>
        public IReadOnlyList<MockObject> Objects => _store.Objects;

        /// <summary>名前でオブジェクトを探す (大文字・小文字は区別しない)。無ければ ArgumentException。</summary>
        public MockObject GetObject(string name) => _store.GetObject(name);

        /// <summary>トークンを発行した回数。</summary>
        public int TokenIssuedCount { get; private set; }

        MockSalesforce(MockStore store, string apiVersion, string clientId, string clientSecret)
        {
            _store = store;
            ApiVersion = apiVersion;
            ClientId = clientId;
            ClientSecret = clientSecret;
        }

        /// <summary>mock-data.json の形の JSON から作る (// のコメント可)。誤りがあれば InvalidDataException。</summary>
        public static MockSalesforce FromJson(string json)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(json, MockValues.JsonOptions);
            }
            catch (JsonException e)
            {
                throw new InvalidDataException("mock data: JSON として読めません: " + e.Message, e);
            }
            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("mock data: いちばん外はオブジェクトにしてください。");
                string? Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                var baseTimeText = Text("baseTime") ?? "2026-01-05T00:00:00Z";
                var baseTime = MockValues.ParseDateTime(baseTimeText) ?? throw new InvalidDataException($"mock data: baseTime '{baseTimeText}' を読めません (例 2026-01-05T00:00:00Z)。");
                var store = MockStore.Load(root, Text("runAsUser"), baseTime);
                var mock = new MockSalesforce(store, Text("apiVersion") ?? "68.0", Text("clientId") ?? DefaultClientId, Text("clientSecret") ?? DefaultClientSecret);
                if (root.TryGetProperty("files", out var files)) mock.LoadFiles(files);
                return mock;
            }
        }

        /// <summary>mock-data.json の形のファイルから作る。</summary>
        public static MockSalesforce FromFile(string path) => FromJson(File.ReadAllText(path));

        /// <summary>mock-data.json の形のオブジェクト (匿名型・Dictionary など。JSON にシリアライズして読む) から作る。</summary>
        public static MockSalesforce FromObject(object data) => FromJson(JsonSerializer.Serialize(data));

        // ---------------------------------------------------------------- トークン

        /// <summary>発行したトークンを全部失効させる (次の要求は 401 INVALID_SESSION_ID)。</summary>
        public void ExpireTokens()
        {
            lock (_lock) _tokens.Clear();
        }

        /// <summary>今有効なトークンの数。</summary>
        public int ActiveTokenCount
        {
            get
            {
                lock (_lock) return _tokens.Count;
            }
        }

        // ---------------------------------------------------------------- 行 (テスト用)

        static InvalidOperationException ToTestError(MockApiException e) => new($"{e.ErrorCode}: {e.Message}");

        List<(MockField, object?)> ConvertForTest(MockObject obj, IReadOnlyDictionary<string, object?> values, bool allowSystem)
        {
            var list = new List<(MockField, object?)>();
            foreach (var (name, value) in values)
            {
                var field = obj.FindField(name);
                if (field == null || field.Calculated || field.Type is MockFieldType.Id or MockFieldType.Address || (field.IsSystem && !allowSystem))
                    throw new InvalidOperationException($"'{name}' is not a writable field of '{obj.Name}'.");
                if (field.IsIdLike && value is string s && s.StartsWith('@'))
                {
                    list.Add((field, _store.Keys.TryGetValue(s[1..], out var id) ? id : throw new InvalidOperationException($"The key '{s}' does not exist.")));
                    continue;
                }
                list.Add((field, MockValues.FromClr(field, value)));
            }
            return list;
        }

        /// <summary>
        /// 行を 1 つ足す。作成と同じ確かめ (型・長さ・必須・一意・選択リスト・参照先) をするが、システム項目 (CreatedDate・LastModifiedDate など) も書ける
        /// (書かなければ今の時刻)。値は .NET の値 (string / bool / 数 / DateOnly / DateTime (UTC) / DateTimeOffset / TimeOnly / null) か API と同じ書き方の文字。
        /// Id・参照の列には "@キー" (mock-data.json の $key) も書ける。戻り値は Id。足せなければ InvalidOperationException。
        /// </summary>
        public string AddRow(string objectName, IReadOnlyDictionary<string, object?> values)
        {
            lock (_lock)
            {
                var obj = _store.GetObject(objectName);
                try
                {
                    return _store.Insert(obj, ConvertForTest(obj, values, allowSystem: true), MockWriteMode.Seed).Id;
                }
                catch (MockApiException e)
                {
                    throw ToTestError(e);
                }
            }
        }

        /// <summary>行をまとめて足す (2,000 行を超えるページのテストなど)。戻り値は Id (足した順)。</summary>
        public IReadOnlyList<string> AddRows(string objectName, IEnumerable<IReadOnlyDictionary<string, object?>> rows)
            => rows.Select(row => AddRow(objectName, row)).ToList();

        /// <summary>
        /// オブジェクトの全部の行 (作った順)。値は string / bool / decimal / DateOnly / DateTime (UTC) / TimeOnly / null。数式の項目も含む。
        /// </summary>
        public IReadOnlyList<IReadOnlyDictionary<string, object?>> GetRows(string objectName)
        {
            lock (_lock)
            {
                var obj = _store.GetObject(objectName);
                return _store.Rows(obj).Select(_store.ToDictionary).ToList();
            }
        }

        /// <summary>Id で 1 行 (15 桁も可)。無ければ null。</summary>
        public IReadOnlyDictionary<string, object?>? GetRow(string objectName, string id)
        {
            lock (_lock)
            {
                var obj = _store.GetObject(objectName);
                var row = MockValues.NormalizeId(id) is { } normalized ? _store.FindRow(normalized) : null;
                return row == null || row.Object != obj ? null : _store.ToDictionary(row);
            }
        }

        /// <summary>mock-data.json の $key の行の Id。無ければ ArgumentException。</summary>
        public string GetId(string key)
        {
            lock (_lock) return _store.Keys.TryGetValue(key, out var id) ? id : throw new ArgumentException($"The key '{key}' does not exist.", nameof(key));
        }

        /// <summary>
        /// 行の値を直接書き換える (型だけ確かめる。システム項目も書け、更新日時は進めない)。
        /// 例: LastModifiedDate と SystemModstamp を違う時刻にする・同じ時刻の行を作る。
        /// </summary>
        public void SetValues(string objectName, string id, IReadOnlyDictionary<string, object?> values)
        {
            lock (_lock)
            {
                var row = FindRowForTest(objectName, id);
                try
                {
                    _store.Update(row, ConvertForTest(row.Object, values, allowSystem: true), MockWriteMode.Direct);
                }
                catch (MockApiException e)
                {
                    throw ToTestError(e);
                }
            }
        }

        /// <summary>行を消す (DELETE と同じく、指している子の参照は空にするか、主従なら子も消す)。消せたら true。</summary>
        public bool DeleteRow(string objectName, string id)
        {
            lock (_lock)
            {
                var obj = _store.GetObject(objectName);
                var row = MockValues.NormalizeId(id) is { } normalized ? _store.FindRow(normalized) : null;
                if (row == null || row.Object != obj) return false;
                _store.Delete(row, checkLock: false);
                return true;
            }
        }

        /// <summary>オブジェクトの行を全部消す。</summary>
        public void ClearRows(string objectName)
        {
            lock (_lock) _store.Clear(_store.GetObject(objectName));
        }

        /// <summary>行をほかの処理が使用中にする。PATCH / DELETE は 400 UNABLE_TO_LOCK_ROW (読み出しは通る)。</summary>
        public void LockRow(string objectName, string id)
        {
            lock (_lock) _store.LockedIds.Add(FindRowForTest(objectName, id).Id);
        }

        /// <summary><see cref="LockRow"/> を解く。</summary>
        public void UnlockRow(string objectName, string id)
        {
            lock (_lock) _store.LockedIds.Remove(FindRowForTest(objectName, id).Id);
        }

        /// <summary>composite/batch のこのオブジェクトの describe を status で失敗させる (null で戻す)。404 = NOT_FOUND・403 = INSUFFICIENT_ACCESS_OR_READONLY・ほか = UNKNOWN_EXCEPTION。</summary>
        public void FailDescribe(string objectName, int? status = 403)
        {
            lock (_lock) _store.GetObject(objectName).DescribeErrorStatus = status;
        }

        MockRow FindRowForTest(string objectName, string id)
        {
            var obj = _store.GetObject(objectName);
            var row = MockValues.NormalizeId(id) is { } normalized ? _store.FindRow(normalized) : null;
            if (row == null || row.Object != obj) throw new ArgumentException($"The row {objectName}/{id} does not exist.", nameof(id));
            return row;
        }

        // ---------------------------------------------------------------- 要求の記録

        /// <summary>受けた要求 (古い順。認証に失敗した要求・障害を仕込んだ要求も含む)。</summary>
        public IReadOnlyList<MockRecordedRequest> Requests
        {
            get
            {
                lock (_lock) return _requests.ToList();
            }
        }

        /// <summary>照会 (GET .../query?q=) の SOQL だけ (古い順・デコード済み)。</summary>
        public IReadOnlyList<string> Queries
        {
            get
            {
                lock (_lock) return _requests.Where(e => e.Soql != null).Select(e => e.Soql!).ToList();
            }
        }

        /// <summary>要求の記録を消す。</summary>
        public void ClearRequests()
        {
            lock (_lock) _requests.Clear();
        }

        void Record(MockRequest request)
        {
            string? soql = null;
            if (request.Path.EndsWith("/query", StringComparison.Ordinal) || request.Path.EndsWith("/query/", StringComparison.Ordinal))
                soql = request.Query.Where(e => e.Key == "q").Select(e => e.Value).FirstOrDefault();
            lock (_lock)
            {
                _requests.Add(new MockRecordedRequest
                {
                    Method = request.Method,
                    PathAndQuery = request.PathAndQuery,
                    Path = request.Path,
                    Soql = soql,
                    Body = string.IsNullOrEmpty(request.Body) ? null : request.Body,
                    Headers = new Dictionary<string, string>(request.Headers, StringComparer.OrdinalIgnoreCase),
                });
            }
        }

        // ---------------------------------------------------------------- 応答の部品

        static string WriteJson(Action<Utf8JsonWriter> write)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, WriterOptions)) write(writer);
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        static MockResponse Json(int status, Action<Utf8JsonWriter> write) => new() { Status = status, Body = WriteJson(write) };

        /// <summary>Salesforce の形のエラー [{"message","errorCode","fields"}]。</summary>
        public static MockResponse Error(int status, string errorCode, string message, params string[] fields)
            => Json(status, w => WriteErrorArray(w, errorCode, message, fields));

        static void WriteErrorArray(Utf8JsonWriter w, string errorCode, string message, IReadOnlyList<string> fields)
        {
            w.WriteStartArray();
            w.WriteStartObject();
            if (fields.Count > 0)
            {
                w.WriteStartArray("fields");
                foreach (var f in fields) w.WriteStringValue(f);
                w.WriteEndArray();
            }
            w.WriteString("message", message);
            w.WriteString("errorCode", errorCode);
            w.WriteEndObject();
            w.WriteEndArray();
        }

        static MockResponse Error(MockApiException e)
        {
            var response = Error(e.Status, e.ErrorCode, e.Message, e.Fields.ToArray());
            if (e.Status == 401) response.Headers["WWW-Authenticate"] = "Token";
            return response;
        }

        static MockResponse NoContent() => new() { Status = 204 };

        static MockResponse MethodNotAllowed(string method, string allowed)
        {
            var response = Error(405, "METHOD_NOT_ALLOWED", $"HTTP Method '{method}' not allowed. Allowed are {allowed}");
            response.Headers["Allow"] = allowed;
            return response;
        }
    }
}
