using System.Text;
using System.Text.Json;

namespace Salesforce.Mock
{
    /// <summary>テストで足したファイル 1 つの Id (ContentDocument・ContentVersion・ContentDocumentLink)。</summary>
    public sealed record MockFileIds(string DocumentId, string VersionId, string LinkId);

    //ファイル (Salesforce Files): ContentVersion の作成 (ContentDocument と関連付けも作る)・中身の読み出し。
    //ContentDocument / ContentVersion / ContentDocumentLink の定義は mock-data.json のオブジェクト (照会・関連付けの削除はほかのオブジェクトと同じ経路)。中身のバイト列だけここで持つ
    public sealed partial class MockSalesforce
    {
        const string DocumentObject = "ContentDocument";
        const string VersionObject = "ContentVersion";
        const string LinkObject = "ContentDocumentLink";

        //版 (ContentVersion) の Id → 中身
        readonly Dictionary<string, byte[]> _fileContents = new(StringComparer.Ordinal);

        bool HasFileObjects => _store.FindObject(DocumentObject) != null && _store.FindObject(VersionObject) != null && _store.FindObject(LinkObject) != null;

        static (string Title, string? Extension) SplitFileName(string name)
        {
            var slash = name.LastIndexOfAny(new[] { '/', '\\' });
            if (0 <= slash) name = name[(slash + 1)..];
            var dot = name.LastIndexOf('.');
            return 0 < dot && dot < name.Length - 1 ? (name[..dot], name[(dot + 1)..].ToLowerInvariant()) : (name, null);
        }

        //ContentDocument・ContentVersion を作り、recordId があればそのレコードとの関連付けも作る (実行ユーザーとの関連付けも実物と同じく作る)
        (MockRow Document, MockRow Version, MockRow? Link) CreateFile(string title, string pathOnClient, byte[] content, MockRow? record)
        {
            var documents = _store.GetObject(DocumentObject);
            var versions = _store.GetObject(VersionObject);
            var links = _store.GetObject(LinkObject);
            MockField Field(MockObject obj, string name) => obj.FindField(name) ?? throw new InvalidOperationException($"mock data: '{obj.Name}.{name}' がありません。");

            var linked = Field(links, "LinkedEntityId");
            if (record != null && !linked.ReferenceTo.Contains(record.Object.Name, StringComparer.OrdinalIgnoreCase))
                throw new MockApiException(400, "FIELD_INTEGRITY_EXCEPTION", $"FirstPublishLocationId: a file cannot be linked to {record.Object.Name}", "FirstPublishLocationId");

            var extension = SplitFileName(pathOnClient).Extension;
            var document = _store.Insert(documents, new List<(MockField, object?)>
            {
                (Field(documents, "Title"), title),
                (Field(documents, "FileExtension"), extension),
                (Field(documents, "ContentSize"), (decimal)content.LongLength),
            }, MockWriteMode.Seed);
            var version = _store.Insert(versions, new List<(MockField, object?)>
            {
                (Field(versions, "Title"), title),
                (Field(versions, "PathOnClient"), pathOnClient),
                (Field(versions, "ContentDocumentId"), document.Id),
                (Field(versions, "FileExtension"), extension),
                (Field(versions, "ContentSize"), (decimal)content.LongLength),
                (Field(versions, "IsLatest"), true),
            }, MockWriteMode.Seed);
            _store.Update(document, new List<(MockField, object?)> { (Field(documents, "LatestPublishedVersionId"), version.Id) }, MockWriteMode.Direct);
            _fileContents[version.Id] = content;

            MockRow AddLink(string entityId, string shareType) => _store.Insert(links, new List<(MockField, object?)>
            {
                (linked, entityId),
                (Field(links, "ContentDocumentId"), document.Id),
                (Field(links, "ShareType"), shareType),
            }, MockWriteMode.Seed);
            if (RunAsUserId != null && linked.ReferenceTo.Contains("User", StringComparer.OrdinalIgnoreCase) && record?.Id != RunAsUserId) AddLink(RunAsUserId, "I");
            return (document, version, record == null ? null : AddLink(record.Id, "V"));
        }

        // ---------------------------------------------------------------- API

        //POST sobjects/ContentVersion: 受けるのは Title・PathOnClient・VersionData (Base64)・FirstPublishLocationId だけ
        MockResponse CreateContentVersion(MockRequest request)
        {
            if (!HasFileObjects) throw MockApiException.NotFound();
            CheckJsonContentType(request);
            using var document = ParseBody(request);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new MockApiException(400, "JSON_PARSER_ERROR", "The request body must be a JSON object.");
            string? title = null, path = null, data = null, location = null;
            foreach (var p in root.EnumerateObject())
            {
                if (p.Name is not ("Title" or "PathOnClient" or "VersionData" or "FirstPublishLocationId")) throw MockApiException.NotSent($"the field '{p.Name}' of ContentVersion");
                if (p.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                    throw new MockApiException(400, "JSON_PARSER_ERROR", $"The value of {p.Name} must be a string.");
                var text = p.Value.GetString();
                switch (p.Name)
                {
                    case "Title": title = text; break;
                    case "PathOnClient": path = text; break;
                    case "VersionData": data = text; break;
                    default: location = text; break;
                }
            }
            var missing = new List<string>();
            if (string.IsNullOrEmpty(path)) missing.Add("PathOnClient");
            if (string.IsNullOrEmpty(data)) missing.Add("VersionData");
            if (missing.Count > 0) throw new MockApiException(400, "REQUIRED_FIELD_MISSING", $"Required fields are missing: [{string.Join(", ", missing)}]", missing.ToArray());

            byte[] content;
            try
            {
                content = Convert.FromBase64String(data!);
            }
            catch (FormatException)
            {
                //実物は Base64 でない値を「VersionData が無い」として断った
                throw new MockApiException(400, "REQUIRED_FIELD_MISSING", "Required fields are missing: [VersionData]", "VersionData");
            }
            if (content.Length == 0) throw new MockApiException(400, "REQUIRED_FIELD_MISSING", "Required fields are missing: [VersionData]", "VersionData");

            MockRow? record = null;
            if (!string.IsNullOrEmpty(location))
            {
                var id = MockValues.NormalizeId(location) ?? throw new MockApiException(400, "MALFORMED_ID", $"First Publish Location ID: id value of incorrect type: {location}", "FirstPublishLocationId");
                record = _store.FindRow(id) ?? throw new MockApiException(400, "INVALID_CROSS_REFERENCE_KEY", "invalid cross reference id: FirstPublishLocationId", "FirstPublishLocationId");
            }
            if (string.IsNullOrEmpty(title)) title = SplitFileName(path!).Title;
            var created = CreateFile(title, path!, content, record);
            return Json(201, w =>
            {
                w.WriteStartObject();
                w.WriteString("id", created.Version.Id);
                w.WriteBoolean("success", true);
                w.WriteStartArray("errors");
                w.WriteEndArray();
                w.WriteEndObject();
            });
        }

        //GET sobjects/ContentVersion/{Id}/VersionData: 中身 (application/octetstream)
        MockResponse VersionData(string idText)
        {
            var id = MockValues.NormalizeId(idText) ?? throw MockApiException.NotFound();
            var row = _store.FindRow(id);
            if (row == null || row.Object.Name != VersionObject || !_fileContents.TryGetValue(id, out var content)) throw MockApiException.NotFound();
            //Content-Type は実物と同じ綴り (ハイフンなし)
            return new MockResponse { Status = 200, BodyBytes = content, ContentType = "application/octetstream" };
        }

        // ---------------------------------------------------------------- 初期データ・テスト用

        MockRow FindAnyRowForTest(string id)
            => (MockValues.NormalizeId(id) is { } normalized ? _store.FindRow(normalized) : null) ?? throw new ArgumentException($"The row {id} does not exist.", nameof(id));

        /// <summary>
        /// レコードにファイルを付ける (ContentDocument・ContentVersion・ContentDocumentLink を作る)。
        /// title を省くと fileName から拡張子を除いたもの (Salesforce の画面から付けたファイルと同じ)。付けられないオブジェクトなら InvalidOperationException。
        /// </summary>
        public MockFileIds AddFile(string recordId, string fileName, byte[] content, string? title = null)
        {
            lock (_lock)
            {
                try
                {
                    var created = CreateFile(title ?? SplitFileName(fileName).Title, fileName, content, FindAnyRowForTest(recordId));
                    return new MockFileIds(created.Document.Id, created.Version.Id, created.Link!.Id);
                }
                catch (MockApiException e)
                {
                    throw ToTestError(e);
                }
            }
        }

        /// <summary>もうあるファイル (ContentDocument) を別のレコードにも付ける (共有)。戻り値は関連付けの Id。</summary>
        public string LinkFile(string documentId, string recordId)
        {
            lock (_lock)
            {
                var links = _store.GetObject(LinkObject);
                var document = FindAnyRowForTest(documentId);
                var record = FindAnyRowForTest(recordId);
                try
                {
                    return _store.Insert(links, new List<(MockField, object?)>
                    {
                        (links.FindField("LinkedEntityId")!, record.Id),
                        (links.FindField("ContentDocumentId")!, document.Id),
                        (links.FindField("ShareType")!, "V"),
                    }, MockWriteMode.Seed).Id;
                }
                catch (MockApiException e)
                {
                    throw ToTestError(e);
                }
            }
        }

        /// <summary>版 (ContentVersion) の中身。無ければ null。</summary>
        public byte[]? GetFileContent(string versionId)
        {
            lock (_lock) return MockValues.NormalizeId(versionId) is { } id && _fileContents.TryGetValue(id, out var content) ? content : null;
        }

        //mock-data.json の files: [{"record": "$key", "name": "ファイル名", "text": "中身の文字" | "base64": "..."}]
        void LoadFiles(JsonElement files)
        {
            if (files.ValueKind != JsonValueKind.Array) throw new InvalidDataException("mock data: 'files' は配列にしてください。");
            if (!HasFileObjects) throw new InvalidDataException("mock data: 'files' を書くには objects に ContentDocument・ContentVersion・ContentDocumentLink が要ります。");
            var index = 0;
            foreach (var file in files.EnumerateArray())
            {
                index++;
                string Where() => $"files の {index} 個目";
                if (file.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"mock data: {Where()} はオブジェクトにしてください。");
                string? Text(string name) => file.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                foreach (var p in file.EnumerateObject())
                {
                    if (p.Name is not ("record" or "name" or "title" or "text" or "base64")) throw new InvalidDataException($"mock data: {Where()}: 知らないキー '{p.Name}'。");
                }
                var key = Text("record") ?? throw new InvalidDataException($"mock data: {Where()}: record (付けるレコードの $key) がありません。");
                if (!_store.Keys.TryGetValue(key, out var recordId)) throw new InvalidDataException($"mock data: {Where()}: record の '{key}' は records の $key にありません。");
                var name = Text("name");
                if (string.IsNullOrEmpty(name)) throw new InvalidDataException($"mock data: {Where()}: name (ファイル名) がありません。");
                byte[] content;
                try
                {
                    content = Text("base64") is { } base64 ? Convert.FromBase64String(base64) : Encoding.UTF8.GetBytes(Text("text") ?? string.Empty);
                }
                catch (FormatException)
                {
                    throw new InvalidDataException($"mock data: {Where()}: base64 を読めません。");
                }
                if (content.Length == 0) throw new InvalidDataException($"mock data: {Where()}: 中身 (text か base64) がありません。");
                try
                {
                    CreateFile(Text("title") ?? SplitFileName(name).Title, name, content, _store.FindRow(recordId));
                }
                catch (MockApiException e)
                {
                    throw new InvalidDataException($"mock data: {Where()} を入れられません: {e.ErrorCode}: {e.Message}");
                }
            }
        }
    }
}
