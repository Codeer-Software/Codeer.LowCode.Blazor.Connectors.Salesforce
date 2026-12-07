using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Text;
using System.Text.Json.Nodes;
using static Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>
    /// モック + コネクター + 本体の ModuleDataIO で、ファイル (Salesforce Files) のフィールドの読み出し・追加・関連付けを外す・ダウンロード
    /// (<see cref="SalesforceFiles.GetFileAsync"/>) と、権限・ほかのレコードの Id を送ったときの断りを確かめる。
    /// </summary>
    [TestFixture(false)]
    [TestFixture(true)]
    public class MockFilesTest
    {
        readonly bool _reversed;
        MockHarness _h = null!;

        public MockFilesTest(bool reversed) => _reversed = reversed;

        //Account と Contact と OpportunityLocked (楽観ロック) にファイルのフィールドを足す
        static void AddFields(DesignData d)
        {
            foreach (var module in new[] { "Account", "Contact", "OpportunityLocked" })
                d.Modules.Find(module)!.Fields.Add(new SalesforceFilesFieldDesign { Name = "Files", DbColumn = "Files" });
        }

        [SetUp]
        public async Task SetUp() => _h = await MockHarness.StartAsync(_reversed, editDesign: AddFields);

        [TearDown]
        public async Task TearDown() => await _h.DisposeAsync();

        string Acme => _h.Mock.GetId("acme");
        string Logi => _h.Mock.GetId("logi");

        static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

        static string AddJson(params (string Name, byte[] Content)[] files)
        {
            var add = new JsonArray();
            foreach (var (name, content) in files) add.Add(new JsonObject { ["Name"] = name, ["Base64"] = Convert.ToBase64String(content) });
            return new JsonObject { ["Add"] = add }.ToJsonString();
        }

        static string ChangeJson(IEnumerable<(string Name, byte[] Content)> add, IEnumerable<string> remove)
        {
            var root = JsonNode.Parse(AddJson(add.ToArray()))!.AsObject();
            var links = new JsonArray();
            foreach (var link in remove) links.Add(link);
            root["Remove"] = links;
            return root.ToJsonString();
        }

        async Task<List<ModuleData>> ListAsync(string module, MatchConditionBase? condition = null, Action<SearchCondition>? edit = null)
        {
            var search = new SearchCondition(module);
            if (condition != null) search.Condition = MultiMatchCondition.And(condition);
            edit?.Invoke(search);
            return (await _h.IO.GetListAsync(search, 0)).Items;
        }

        async Task<List<SalesforceFiles.Entry>> FilesAsync(string module, string id)
        {
            var row = (await ListAsync(module, Match("Id.Value", MatchComparison.Equal, Text(id)))).Single();
            return SalesforceFiles.ParseEntries(Field<SalesforceFilesFieldData>(row, "Files")!.Value);
        }

        async Task<ModuleSubmitResult> UpdateAsync(string module, string id, string? files, Action<ModuleData>? fill = null)
        {
            var data = new ModuleData { Name = module };
            data.Fields["Id"] = new IdFieldData { Value = id };
            if (files != null) data.Fields["Files"] = new SalesforceFilesFieldData { Value = files };
            fill?.Invoke(data);
            return (await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = module, Id = id, Update = new() { data } } })).Single();
        }

        async Task<ModuleSubmitResult> AddAsync(string module, string? files, Action<ModuleData> fill)
        {
            var tempId = IdFieldData.NewId();
            var data = new ModuleData { Name = module };
            data.Fields["Id"] = tempId;
            if (files != null) data.Fields["Files"] = new SalesforceFilesFieldData { Value = files };
            fill(data);
            return (await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = module, Id = tempId.Value!, Add = new() { data } } })).Single();
        }

        Task<SalesforceFile?> DownloadAsync(string? module, string? id, string? field, string? versionId)
            => SalesforceFiles.GetFileAsync(_h.Accessor, _h.IO, _h.Design, module, id, field, versionId);

        static void AssertSucceeded(ModuleSubmitResult result) => Assert.That(result.ExceptionMessage, Is.Empty, result.ExceptionMessage);

        List<string> LinkQueries => _h.Queries.Where(e => e.Contains("FROM ContentDocumentLink", StringComparison.Ordinal)).ToList();

        List<global::Salesforce.Mock.MockRecordedRequest> ContentRequests => _h.Mock.Requests.Where(e => e.Path.Contains("/VersionData", StringComparison.Ordinal)).ToList();

        //レコードに付いている関連付けの数 (モックの中)
        int LinkCount(string recordId) => _h.Rows("ContentDocumentLink").Count(e => e.Text("LinkedEntityId") == recordId);

        // ---------------------------------------------------------------- 表の定義

        [Test]
        public async Task ファイルを付けられるオブジェクトの表にだけ列_Files_がある()
        {
            var tables = await _h.Connector.GetTableDefinitionsAsync();
            var withFiles = tables.Where(t => t.Columns.Any(c => c.Name == "Files")).Select(t => t.Name).ToList();
            //ContentDocumentLink の LinkedEntityId の referenceTo に入っているオブジェクト
            Assert.That(withFiles, Is.EquivalentTo(new[] { "User", "Account", "Contact", "Opportunity", "Delivery__c" }));
            var column = tables.Single(e => e.Name == "Account").Columns.Single(e => e.Name == "Files");
            Assert.That((column.RawDbTypeName, column.NetTypeFullName, column.IsNullable), Is.EqualTo(("salesforce_files", typeof(string).FullName, true)));
            //動いている間は describe を読まない
            Assert.That(_h.Mock.Requests.Where(e => e.Path.Contains("/composite/")), Is.Empty);
        }

        // ---------------------------------------------------------------- 読む

        [Test]
        public async Task 付いているファイルを名前の順の一覧で読む()
        {
            var files = await FilesAsync("Account", Acme);
            Assert.That(files.Select(e => (e.Name, e.Size)), Is.EqualTo(new[]
            {
                ("打ち合わせメモ.txt", (long)Bytes("次回の打ち合わせは月末 (サンプル)").Length),
                ("提案書.txt", (long)Bytes("株式会社サンプル商事 御中\n基幹システム更改のご提案 (サンプル)").Length),
            }));
            //関連付けと最新の版の Id
            var links = _h.Rows("ContentDocumentLink").Where(e => e.Text("LinkedEntityId") == Acme).Select(e => e.Text("Id")).ToList();
            Assert.That(files.Select(e => e.LinkId), Is.EquivalentTo(links));
            Assert.That(files.Select(e => e.VersionId), Is.EquivalentTo(_h.Rows("ContentVersion").Select(e => e.Text("Id"))));

            //ファイルの無い行は空の一覧
            var logi = (await ListAsync("Account", Match("Id.Value", MatchComparison.Equal, Text(Logi)))).Single();
            Assert.That(Field<SalesforceFilesFieldData>(logi, "Files")!.Value, Is.EqualTo("[]"));
        }

        [Test]
        public async Task Title_に拡張子が付いていれば足さない()
        {
            _h.Mock.AddFile(Logi, "photo.PNG", Bytes("x"), title: "photo.png");
            _h.Mock.AddFile(Logi, "README", Bytes("yy"));
            _h.Mock.AddFile(Logi, "archive.tar.gz", Bytes("zzz"));
            Assert.That((await FilesAsync("Account", Logi)).Select(e => e.Name), Is.EqualTo(new[] { "README", "archive.tar.gz", "photo.png" }));
        }

        [Test]
        public async Task 一覧の読み出しでファイルの照会は_1_回()
        {
            //何行にもファイルがある (逆の切り替えでは 1 回の応答が 5 行なので、照会の続きもたどる)
            var expected = new Dictionary<string, List<string>>();
            foreach (var row in _h.Rows("Account"))
            {
                var id = row.Text("Id")!;
                expected[id] = id == Acme ? new() { "打ち合わせメモ.txt", "提案書.txt" } : new();
                for (var i = 0; i < 2 && id != Logi; i++)
                {
                    var name = $"f{i}-{id[^6..]}.txt";
                    _h.Mock.AddFile(id, name, Bytes(name));
                    expected[id].Add(name);
                }
                expected[id].Sort(StringComparer.Ordinal);
            }
            _h.Mock.ClearRequests();

            var rows = await ListAsync("Account");
            Assert.That(rows, Has.Count.EqualTo(expected.Count));
            foreach (var row in rows)
                Assert.That(SalesforceFiles.ParseEntries(Field<SalesforceFilesFieldData>(row, "Files")!.Value).Select(e => e.Name), Is.EqualTo(expected[Id(row)]), Id(row));
            Assert.That(LinkQueries, Has.Count.EqualTo(1));
            Assert.That(LinkQueries[0], Does.StartWith("SELECT Id, LinkedEntityId, ContentDocument.Title, ContentDocument.FileExtension, ContentDocument.ContentSize, ContentDocument.LatestPublishedVersionId FROM ContentDocumentLink WHERE LinkedEntityId IN ("));
            //主表の照会に Files は入らない
            Assert.That(_h.Queries.Where(e => !e.Contains("ContentDocumentLink")), Has.All.Not.Contain("Files"));
        }

        [Test]
        public async Task Files_を読む列に入れなければファイルを照会しない()
        {
            var rows = await ListAsync("Account", edit: e => e.SelectFields.AddRange(new[] { "Id", "Name" }));
            Assert.That(rows, Is.Not.Empty);
            Assert.That(rows.Select(e => e.Fields.ContainsKey("Files")), Has.All.False);
            Assert.That(LinkQueries, Is.Empty);
        }

        [Test]
        public async Task 子の一覧の行のファイルも読める()
        {
            var contact = _h.Mock.GetId("c1");
            _h.Mock.AddFile(contact, "名刺.png", Bytes("png"));
            Assert.That((await FilesAsync("Contact", contact)).Select(e => e.Name), Is.EqualTo(new[] { "名刺.png" }));
            //同じファイルをほかのレコードにも付けると、両方の一覧に出る (関連付けは別)
            var document = _h.Rows("ContentDocument").Single(e => e.Text("Title") == "名刺").Text("Id")!;
            var shared = _h.Mock.LinkFile(document, Logi);
            var onLogi = (await FilesAsync("Account", Logi)).Single();
            Assert.That((onLogi.Name, onLogi.LinkId), Is.EqualTo(("名刺.png", shared)));
        }

        [Test]
        public void Files_を条件や並びに使うと断る()
        {
            var e = Assert.CatchAsync(() => ListAsync("Account", Match("Files.Value", MatchComparison.Equal, Text("[]"))))!;
            Assert.That(FindSalesforceException(e)?.Kind, Is.EqualTo(SalesforceErrorKind.NotSupported), e.ToString());
            Assert.That(FindSalesforceException(e)!.Message, Does.Contain("'Files'"));

            e = Assert.CatchAsync(() => ListAsync("Account", edit: s => s.SortConditions.Add(new SortCondition { Variable = "Files.Value" })))!;
            Assert.That(FindSalesforceException(e)?.Kind, Is.EqualTo(SalesforceErrorKind.NotSupported), e.ToString());
            //Salesforce には何も送らない
            Assert.That(_h.Queries, Is.Empty);
        }

        static SalesforceException? FindSalesforceException(Exception? e)
        {
            for (; e != null; e = e.InnerException) if (e is SalesforceException sf) return sf;
            return null;
        }

        // ---------------------------------------------------------------- 追加・ダウンロード・外す

        [Test]
        public async Task 追加して読んでダウンロードして外す()
        {
            var content = Enumerable.Range(0, 3000).Select(i => (byte)(i * 7)).ToArray();
            AssertSucceeded(await UpdateAsync("Account", Logi, AddJson(("report.pdf", content), ("メモ", Bytes("memo")))));

            var files = await FilesAsync("Account", Logi);
            Assert.That(files.Select(e => (e.Name, e.Size)), Is.EqualTo(new[] { ("report.pdf", 3000L), ("メモ", 4L) }));
            //Salesforce の側: Title は拡張子を除いた名前・PathOnClient は名前のまま
            var version = _h.Rows("ContentVersion").Single(e => e.Text("Id") == files[0].VersionId);
            Assert.That((version.Text("Title"), version.Text("PathOnClient"), version.Text("FileExtension")), Is.EqualTo(("report", "report.pdf", "pdf")));

            var file = (await DownloadAsync("Account", Logi, "Files", files[0].VersionId))!;
            Assert.That(file.FileName, Is.EqualTo("report.pdf"));
            Assert.That(file.Content, Is.EqualTo(content));
            Assert.That(ContentRequests.Select(e => e.Path), Is.EqualTo(new[] { $"/services/data/v{_h.Mock.ApiVersion}/sobjects/ContentVersion/{files[0].VersionId}/VersionData" }));
            //15 桁の Id でも同じファイル
            Assert.That((await DownloadAsync("Account", Logi[..15], "Files", files[0].VersionId[..15]))!.Content, Is.EqualTo(content));

            //外す: 関連付けだけが消える (ファイルそのものは残る)
            var documents = _h.Rows("ContentDocument").Count;
            AssertSucceeded(await UpdateAsync("Account", Logi, ChangeJson(Array.Empty<(string, byte[])>(), new[] { files[0].LinkId })));
            Assert.That((await FilesAsync("Account", Logi)).Select(e => e.Name), Is.EqualTo(new[] { "メモ" }));
            Assert.That(_h.Rows("ContentDocument"), Has.Count.EqualTo(documents));
            Assert.That(_h.Mock.GetFileContent(files[0].VersionId), Is.EqualTo(content));
            //外したファイルはこのレコードからはもう読めない
            Assert.That(await DownloadAsync("Account", Logi, "Files", files[0].VersionId), Is.Null);
        }

        [Test]
        public async Task 外すのと足すのを同時に送ると外してから足す()
        {
            var before = await FilesAsync("Account", Acme);
            _h.Mock.ClearRequests();
            AssertSucceeded(await UpdateAsync("Account", Acme, ChangeJson(new[] { ("new.txt", Bytes("new")) }, new[] { before[0].LinkId }),
                e => e.Fields["Name"] = new TextFieldData { Value = "名前も変える" }));

            Assert.That((await FilesAsync("Account", Acme)).Select(e => e.Name), Is.EqualTo(new[] { "new.txt", before[1].Name }));
            Assert.That(_h.Rows("Account").Single(e => e.Text("Id") == Acme).Text("Name"), Is.EqualTo("名前も変える"));
            var writes = _h.Mock.Requests.Where(e => e.Method != "GET" && e.Path.Contains("/sobjects/")).Select(e => $"{e.Method} {e.Path[(e.Path.IndexOf("/sobjects/") + 10)..]}").ToList();
            Assert.That(writes, Is.EqualTo(new[] { $"PATCH Account/{Acme}", $"DELETE ContentDocumentLink/{before[0].LinkId}", "POST ContentVersion" }));
        }

        [Test]
        public async Task 作成と同時にファイルを足す()
        {
            var result = await AddAsync("Account", AddJson(("a.txt", Bytes("aaa")), ("b.txt", Bytes("b"))), e => e.Fields["Name"] = new TextFieldData { Value = "ファイル付きの新規" });
            AssertSucceeded(result);
            var id = result.DestinationId;
            Assert.That(_h.Rows("Account").Single(e => e.Text("Id") == id).Text("Name"), Is.EqualTo("ファイル付きの新規"));
            Assert.That((await FilesAsync("Account", id)).Select(e => (e.Name, e.Size)), Is.EqualTo(new[] { ("a.txt", 3L), ("b.txt", 1L) }));
            Assert.That(LinkCount(id), Is.EqualTo(2));
        }

        [Test]
        public async Task 作成で外す関連付けを送ると行も作らない()
        {
            var accounts = _h.Rows("Account").Count;
            var link = (await FilesAsync("Account", Acme))[0].LinkId;
            _h.Mock.ClearRequests();
            var result = await AddAsync("Account", ChangeJson(new[] { ("a.txt", Bytes("aaa")) }, new[] { link }), e => e.Fields["Name"] = new TextFieldData { Value = "新規" });
            Assert.That(result.ExceptionMessage, Is.Not.Empty);
            Assert.That(_h.Rows("Account"), Has.Count.EqualTo(accounts));
            Assert.That(LinkCount(Acme), Is.EqualTo(2));
            Assert.That(_h.WriteRequests, Is.Empty);
        }

        [Test]
        public async Task 読んだ一覧のままの値は送らない()
        {
            var row = (await ListAsync("Account", Match("Id.Value", MatchComparison.Equal, Text(Acme)))).Single();
            var read = Field<SalesforceFilesFieldData>(row, "Files")!.Value;
            _h.Mock.ClearRequests();
            AssertSucceeded(await UpdateAsync("Account", Acme, read, e => e.Fields["Phone"] = new TextFieldData { Value = "03-0000-0000" }));
            Assert.That(_h.WriteRequests.Select(e => e.Method), Is.EqualTo(new[] { "PATCH" }));
            Assert.That(_h.WriteRequests[0].Body, Does.Not.Contain("Files"));
            Assert.That(LinkCount(Acme), Is.EqualTo(2));
        }

        [Test]
        public async Task ファイルだけの更新は行を書かない()
        {
            var before = _h.Rows("Account").Single(e => e.Text("Id") == Logi);
            _h.Mock.Clock = () => new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
            AssertSucceeded(await UpdateAsync("Account", Logi, AddJson(("a.txt", Bytes("aaa")))));
            Assert.That(_h.WriteRequests.Select(e => e.Method), Is.EqualTo(new[] { "POST" }));
            Assert.That(_h.Rows("Account").Single(e => e.Text("Id") == Logi)["LastModifiedDate"], Is.EqualTo(before["LastModifiedDate"]));
            Assert.That(LinkCount(Logi), Is.EqualTo(1));

            //無い行にはファイルを足さない
            _h.Mock.ClearRequests();
            var missing = Logi[..12] + "999" + Logi[15..];
            var result = await UpdateAsync("Account", missing, AddJson(("a.txt", Bytes("aaa"))));
            Assert.That(result.ExceptionMessage, Is.Not.Empty);
            Assert.That(_h.WriteRequests, Is.Empty);
        }

        [Test]
        public async Task 形が不正な値は何も送らずに失敗する()
        {
            foreach (var value in new[] { """{"Add":[{"Name":"","Base64":"YQ=="}]}""", """{"Add":[{"Name":"a.txt","Base64":""}]}""", """{"Add":[{"Name":"a.txt","Base64":"***"}]}""", """{"Remove":["x"]}""", "not json" })
            {
                _h.Mock.ClearRequests();
                var result = await UpdateAsync("Account", Acme, value, e => e.Fields["Phone"] = new TextFieldData { Value = "03-0000-0000" });
                Assert.That(result.ExceptionMessage, Is.Not.Empty, value);
                Assert.That(_h.WriteRequests, Is.Empty, value);
                Assert.That(LinkQueries, Is.Empty, value);
            }
            Assert.That(_h.Rows("Account").Single(e => e.Text("Id") == Acme).Text("Phone"), Is.EqualTo("03-1234-5678"));
        }

        [Test]
        public async Task 楽観ロックで書けなければファイルを変えない()
        {
            var id = _h.Mock.GetId("o1");
            var row = (await ListAsync("OpportunityLocked", Match("Id.Value", MatchComparison.Equal, Text(id)))).Single();
            var locking = Field<OptimisticLockingFieldData>(row, SystemFieldNames.OptimisticLocking)!;
            //読んだ後にほかの人が更新した
            _h.Mock.Clock = () => new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
            _h.Mock.SetValues("Opportunity", id, new Dictionary<string, object?> { ["LastModifiedDate"] = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), ["SystemModstamp"] = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc) });
            _h.Mock.ClearRequests();

            var stale = await UpdateAsync("OpportunityLocked", id, AddJson(("a.txt", Bytes("aaa"))), e =>
            {
                e.Fields["Name"] = new TextFieldData { Value = "衝突" };
                e.Fields[SystemFieldNames.OptimisticLocking] = locking;
            });
            Assert.That(stale.ExceptionMessage, Is.Not.Empty);
            Assert.That(_h.WriteRequests, Is.Empty);
            Assert.That(LinkCount(id), Is.EqualTo(0));

            //ファイルだけの更新でも版を確かめる
            stale = await UpdateAsync("OpportunityLocked", id, AddJson(("a.txt", Bytes("aaa"))), e => e.Fields[SystemFieldNames.OptimisticLocking] = locking);
            Assert.That(stale.ExceptionMessage, Is.Not.Empty);
            Assert.That(LinkCount(id), Is.EqualTo(0));

            //読み直した版なら通る
            row = (await ListAsync("OpportunityLocked", Match("Id.Value", MatchComparison.Equal, Text(id)))).Single();
            AssertSucceeded(await UpdateAsync("OpportunityLocked", id, AddJson(("a.txt", Bytes("aaa"))), e => e.Fields[SystemFieldNames.OptimisticLocking] = Field<OptimisticLockingFieldData>(row, SystemFieldNames.OptimisticLocking)!));
            Assert.That(LinkCount(id), Is.EqualTo(1));
        }

        [Test]
        public async Task ほかの行の関連付けは飛ばして消さず残りは実行する()
        {
            var other = _h.Mock.AddFile(Logi, "logi.txt", Bytes("logi"));
            var own = (await FilesAsync("Account", Acme))[0].LinkId;
            _h.Mock.ClearRequests();

            //自分のものと、ほかの行のものを混ぜて送る: エラーにせず、自分のものだけ外してファイルを足す
            AssertSucceeded(await UpdateAsync("Account", Acme, ChangeJson(new[] { ("new.txt", Bytes("new")) }, new[] { other.LinkId, own })));
            Assert.That(_h.WriteRequests.Select(e => e.Method), Is.EqualTo(new[] { "DELETE", "POST" }));
            Assert.That(_h.WriteRequests[0].Path, Does.EndWith("/sobjects/ContentDocumentLink/" + own));
            Assert.That(LinkCount(Logi), Is.EqualTo(1));
            Assert.That((await FilesAsync("Account", Logi)).Select(e => e.LinkId), Is.EqualTo(new[] { other.LinkId }));
            var files = await FilesAsync("Account", Acme);
            Assert.That(files.Select(e => e.LinkId), Has.None.EqualTo(own));
            Assert.That(files.Select(e => e.Name), Is.EquivalentTo(new[] { "new.txt", "提案書.txt" }));
            Assert.That(LinkQueries[0], Is.EqualTo($"SELECT Id FROM ContentDocumentLink WHERE LinkedEntityId = '{Acme}'"));

            //関連付けでない Id (ほかのオブジェクトの行の Id) も飛ばすだけ
            _h.Mock.ClearRequests();
            AssertSucceeded(await UpdateAsync("Account", Acme, ChangeJson(Array.Empty<(string, byte[])>(), new[] { Logi })));
            Assert.That(_h.Rows("Account").Any(e => e.Text("Id") == Logi), Is.True);
            Assert.That(_h.WriteRequests, Is.Empty);
        }

        [Test]
        public async Task 外した後に追加で失敗しても同じ値の再保存が通る()
        {
            var own = (await FilesAsync("Account", Acme))[0].LinkId;
            var value = ChangeJson(new[] { ("new.txt", Bytes("new")) }, new[] { own });
            _h.Mock.FailNext(503, method: "POST", pathContains: "/sobjects/ContentVersion");
            _h.Mock.ClearRequests();

            //1 回目: 外すのは済み、足すのは失敗
            var result = await UpdateAsync("Account", Acme, value);
            Assert.That(result.ExceptionMessage, Is.Not.Empty);
            Assert.That(_h.WriteRequests.Select(e => e.Method), Is.EqualTo(new[] { "DELETE", "POST" }));
            Assert.That(LinkCount(Acme), Is.EqualTo(1));

            //2 回目 (同じ値): もう外れている関連付けは飛ばし、ファイルを足す
            _h.Mock.ClearRequests();
            AssertSucceeded(await UpdateAsync("Account", Acme, value));
            Assert.That(_h.WriteRequests.Select(e => e.Method), Is.EqualTo(new[] { "POST" }));
            Assert.That((await FilesAsync("Account", Acme)).Select(e => e.Name), Is.EquivalentTo(new[] { "new.txt", "提案書.txt" }));
        }

        [Test]
        public async Task ファイルの追加が失敗したら行は書けていて送り直さない()
        {
            _h.Mock.FailNext(400, errorCode: "STORAGE_LIMIT_EXCEEDED", message: "storage limit exceeded", method: "POST", pathContains: "/sobjects/ContentVersion");
            var result = await UpdateAsync("Account", Logi, AddJson(("a.txt", Bytes("aaa")), ("b.txt", Bytes("bbb"))), e => e.Fields["Phone"] = new TextFieldData { Value = "03-0000-0000" });
            Assert.That(result.ExceptionMessage, Is.Not.Empty);
            Assert.That(_h.Rows("Account").Single(e => e.Text("Id") == Logi).Text("Phone"), Is.EqualTo("03-0000-0000"));
            Assert.That(_h.WriteRequests.Select(e => e.Method), Is.EqualTo(new[] { "PATCH", "POST" }));
            Assert.That(LinkCount(Logi), Is.EqualTo(0));

            //書いた後に接続が切れても送り直さない (ファイルは 1 つだけ付いている)
            _h.Mock.ClearRequests();
            _h.Mock.DisconnectAfterWrite(method: "POST");
            result = await UpdateAsync("Account", Logi, AddJson(("a.txt", Bytes("aaa"))));
            Assert.That(result.ExceptionMessage, Is.Not.Empty);
            Assert.That(_h.WriteRequests.Select(e => e.Method), Is.EqualTo(new[] { "POST" }));
            Assert.That(LinkCount(Logi), Is.EqualTo(1));
        }

        [Test]
        public async Task 行の削除はファイルに何もしない()
        {
            var documents = _h.Rows("ContentDocument").Count;
            var result = (await _h.IO.SubmitWithTransactionAsync(new()
            {
                new ModuleSubmitData { ModuleName = "Contact", Id = _h.Mock.GetId("c4"), Delete = new() { new ModuleDeleteInfo { ModuleName = "Contact", Id = _h.Mock.GetId("c4") } } },
            })).Single();
            AssertSucceeded(result);
            Assert.That(_h.WriteRequests.Select(e => e.Method), Is.EqualTo(new[] { "DELETE" }));
            Assert.That(_h.WriteRequests[0].Path, Does.EndWith("/sobjects/Contact/" + _h.Mock.GetId("c4")));
            Assert.That(LinkQueries, Is.Empty);
            Assert.That(_h.Rows("ContentDocument"), Has.Count.EqualTo(documents));
        }

        // ---------------------------------------------------------------- モック (ContentDocumentLink の照会の制限)

        [Test]
        public async Task モックは_LinkedEntityId_か_ContentDocumentId_の条件が無い_ContentDocumentLink_の照会を断る()
        {
            foreach (var soql in new[]
            {
                "SELECT Id FROM ContentDocumentLink",
                "SELECT Id FROM ContentDocumentLink WHERE ShareType = 'V'",
                $"SELECT Id FROM ContentDocumentLink WHERE LinkedEntityId != '{Acme}'",
                $"SELECT Id FROM ContentDocumentLink WHERE LinkedEntityId = '{Acme}' OR ShareType = 'V'",
                $"SELECT Id FROM ContentDocumentLink WHERE LinkedEntityId NOT IN ('{Acme}')",
                "SELECT COUNT() FROM ContentDocumentLink",
            })
            {
                var e = Assert.ThrowsAsync<SalesforceException>(() => _h.Connection.QueryAsync(soql), soql)!;
                Assert.That(e.ErrorCode, Is.EqualTo("MALFORMED_QUERY"), soql);
                Assert.That(e.Message, Does.Contain("ContentDocumentLink requires a filter"), soql);
            }
            var document = _h.Rows("ContentDocument")[0].Text("Id")!;
            foreach (var soql in new[]
            {
                $"SELECT Id FROM ContentDocumentLink WHERE LinkedEntityId = '{Acme}'",
                $"SELECT Id FROM ContentDocumentLink WHERE LinkedEntityId IN ('{Acme}', '{Logi}') AND ShareType = 'V'",
                $"SELECT Id, LinkedEntityId FROM ContentDocumentLink WHERE ContentDocumentId = '{document}'",
            })
            {
                Assert.That((await _h.Connection.QueryAsync(soql)).Records, Is.Not.Empty, soql);
            }
        }

        // ---------------------------------------------------------------- ダウンロードの断り

        [Test]
        public async Task ほかの行のファイルや無いファイルはダウンロードできない()
        {
            var own = (await FilesAsync("Account", Acme))[0];
            var other = _h.Mock.AddFile(Logi, "logi.txt", Bytes("logi"));
            _h.Mock.ClearRequests();

            //ほかの行のファイルの版・無い版・Id の形でない文字
            Assert.That(await DownloadAsync("Account", Acme, "Files", other.VersionId), Is.Null);
            Assert.That(await DownloadAsync("Account", Acme, "Files", "068000000000999AAA"), Is.Null);
            Assert.That(await DownloadAsync("Account", Acme, "Files", "../../Account"), Is.Null);
            Assert.That(await DownloadAsync("Account", Acme, "Files", own.LinkId), Is.Null);
            //ほかの行・無い行・Id の形でない行
            Assert.That(await DownloadAsync("Account", Logi, "Files", own.VersionId), Is.Null);
            Assert.That(await DownloadAsync("Account", "001000000000999AAA", "Files", own.VersionId), Is.Null);
            Assert.That(await DownloadAsync("Account", "x' OR Name != '", "Files", own.VersionId), Is.Null);
            //ファイルのフィールドでないフィールド・無いフィールド・無いモジュール・ファイルのフィールドの無いモジュール・空
            Assert.That(await DownloadAsync("Account", Acme, "Name", own.VersionId), Is.Null);
            Assert.That(await DownloadAsync("Account", Acme, "NoSuchField", own.VersionId), Is.Null);
            Assert.That(await DownloadAsync("NoSuchModule", Acme, "Files", own.VersionId), Is.Null);
            Assert.That(await DownloadAsync("Opportunity", Acme, "Files", own.VersionId), Is.Null);
            Assert.That(await DownloadAsync(null, Acme, "Files", own.VersionId), Is.Null);
            Assert.That(await DownloadAsync("Account", null, "Files", own.VersionId), Is.Null);
            Assert.That(await DownloadAsync("Account", Acme, null, own.VersionId), Is.Null);
            Assert.That(await DownloadAsync("Account", Acme, "Files", null), Is.Null);
            //どれも中身を読みに行かない
            Assert.That(ContentRequests, Is.Empty);

            //対照: 自分の行のファイル
            Assert.That((await DownloadAsync("Account", Acme, "Files", own.VersionId))!.Content, Is.EqualTo(_h.Mock.GetFileContent(own.VersionId)));
            //ほかの行と共有したファイルは、どちらの行からも読める
            var shared = _h.Mock.LinkFile(other.DocumentId, Acme);
            Assert.That(shared, Is.Not.Empty);
            Assert.That((await DownloadAsync("Account", Acme, "Files", other.VersionId))!.FileName, Is.EqualTo("logi.txt"));
        }

        [TestCase("東京ロジスティクス株式会社", false, Description = "行の Name が読み取りの条件に合わない")]
        [TestCase("株式会社サンプル商事", true, Description = "条件に合えば読める (対照)")]
        public async Task フィールドの権限で読めないフィールドはダウンロードできない(string readableName, bool found)
        {
            await _h.DisposeAsync();
            _h = await MockHarness.StartAsync(_reversed, editDesign: d =>
            {
                AddFields(d);
                var permission = new PermissionFieldDesign { Name = "FilesPermission", TargetFields = new() { "Files" } };
                permission.ReadCondition.ModuleName = "Account";
                permission.ReadCondition.Condition = MultiMatchCondition.And(Match("Name.Value", MatchComparison.Equal, Text(readableName)));
                d.Modules.Find("Account")!.Fields.Add(permission);
            });
            var version = _h.Rows("ContentVersion")[0].Text("Id")!;

            var file = await DownloadAsync("Account", Acme, "Files", version);
            Assert.That(file != null, Is.EqualTo(found));
            if (!found) Assert.That(ContentRequests, Is.Empty, "中身を読みに行かない");
        }

        [Test]
        public async Task 行の閲覧条件で読めない行のファイルはダウンロードできない()
        {
            await _h.DisposeAsync();
            _h = await MockHarness.StartAsync(_reversed, editDesign: d =>
            {
                AddFields(d);
                var account = d.Modules.Find("Account")!;
                account.DataReadCondition.ModuleName = "Account";
                account.DataReadCondition.Condition = MultiMatchCondition.And(Match("Industry.Value", MatchComparison.Equal, Text("Logistics")));
            });
            var version = _h.Rows("ContentVersion")[0].Text("Id")!;
            Assert.That(await DownloadAsync("Account", Acme, "Files", version), Is.Null);
            Assert.That(ContentRequests, Is.Empty);

            //読める行のファイルは読める (対照)
            var added = _h.Mock.AddFile(Logi, "logi.txt", Bytes("logi"));
            Assert.That((await DownloadAsync("Account", Logi, "Files", added.VersionId))!.Content, Is.EqualTo(Bytes("logi")));
        }
    }
}
