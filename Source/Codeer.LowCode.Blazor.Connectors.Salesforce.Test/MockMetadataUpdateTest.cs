using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using Codeer.LowCode.Blazor.DesignLogic;
using Salesforce.Mock;
using System.Text;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>
    /// メタ情報の更新 (<see cref="SalesforceMetadataFile.UpdateAsync"/>): モックのオブジェクトの一覧と describe を読んで、プロジェクトのサーバー専用ファイルに保存する。
    /// 取り込むオブジェクト (既定の絞り込み・Objects の名指し)・describe をまとめて読む数 (composite/batch は 1 回 25 件まで)・失敗したときにファイルを変えないこと。
    /// ファイルを付けられるオブジェクトの印 (Files) は、ContentDocumentLink の describe を 1 回足して読む。
    /// </summary>
    [TestFixture(false)]
    [TestFixture(true)]
    public class MockMetadataUpdateTest
    {
        readonly bool _reversed;
        MockHarness _h = null!;
        string _project = string.Empty;

        public MockMetadataUpdateTest(bool reversed) => _reversed = reversed;

        static readonly string FileName = SalesforceMetadataFile.GetFileName(TestConnections.DataSourceName);

        [SetUp]
        public async Task SetUp()
        {
            _h = await MockHarness.StartAsync(_reversed);
            //プロジェクトのフォルダは一時フォルダ (リポの外) に作って消す
            _project = Path.Combine(Path.GetTempPath(), "clb-sf-meta-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_project);
        }

        [TearDown]
        public async Task TearDown()
        {
            await _h.DisposeAsync();
            try { Directory.Delete(_project, true); } catch (IOException) { }
        }

        SalesforceConnection Connect(MockHarness h, Action<SalesforceConnectionSettings>? edit = null)
        {
            var settings = new SalesforceConnectionSettings { Name = TestConnections.DataSourceName, Url = MockHarness.Url, ClientId = h.Mock.ClientId, ClientSecret = h.Mock.ClientSecret, ApiVersion = h.Mock.ApiVersion };
            edit?.Invoke(settings);
            return h.CreateConnection(settings);
        }

        byte[]? SavedFile => DesignDataFileManager.ReadProjectServerFile(_project, FileName);

        List<string> SavedObjects => SalesforceMetadataFile.FromProject(_project).Load(TestConnections.DataSourceName).Select(e => e.Name).ToList();

        //composite/batch の要求ごとの describe の数
        static List<int> BatchSizes(MockHarness h)
            => h.Mock.Requests.Where(e => e.Method == "POST" && e.Path.EndsWith("/composite/batch", StringComparison.Ordinal))
                .Select(e => JsonDocument.Parse(e.Body!).RootElement.GetProperty("batchRequests").GetArrayLength()).ToList();

        [Test]
        public async Task 既定の絞り込みで選んだオブジェクトを保存する()
        {
            await SalesforceMetadataFile.UpdateAsync(Connect(_h), _project);

            //照会できる・隠されていない・カスタム設定でない・付随オブジェクトでない・カスタムかレイアウトを持つ。名前に History を含むだけのオブジェクトは外さない
            Assert.That(SavedObjects, Is.EquivalentTo(new[] { "User", "Account", "Contact", "Opportunity", "OpportunityLineItem", "Task", "Delivery__c", "ShippingHistory__c" }));
            //選んだ 8 個と、ファイルを付けられるオブジェクトを知るための ContentDocumentLink
            Assert.That(BatchSizes(_h), Is.EqualTo(new[] { 8, 1 }));

            //項目の定義と選択リストの値 (設定の順) が入る。接続の情報は入らない
            var text = Encoding.UTF8.GetString(SavedFile!);
            Assert.That(text, Does.Not.Contain(_h.Mock.ClientSecret).And.Not.Contain(_h.Mock.ClientId).And.Not.Contain("localhost"));
            using var json = JsonDocument.Parse(text);
            Assert.That(json.RootElement.GetProperty("ApiVersion").GetString(), Is.EqualTo(_h.Mock.ApiVersion));
            var opportunity = SalesforceMetadataFile.FromProject(_project).Find(TestConnections.DataSourceName, "Opportunity")!;
            var stage = opportunity.Fields.Single(e => e.Name == "StageName");
            Assert.That(stage.PicklistValues!.Select(e => e.Value), Is.EqualTo(_h.Mock.GetObject("Opportunity").FindField("StageName")!.PicklistValues.Select(e => e.Value)));
            Assert.That(opportunity.Fields.Single(e => e.Name == "AccountId").RelationshipName, Is.EqualTo("Account"));
        }

        [Test]
        public async Task Objects_に名指ししたオブジェクトだけを保存する()
        {
            //名指ししたものは、既定の絞り込みでは外れるオブジェクト (付随オブジェクト) も取り込む
            await SalesforceMetadataFile.UpdateAsync(Connect(_h, e => e.Objects = new() { "Account", "AccountFeed" }), _project);
            Assert.That(SavedObjects, Is.EquivalentTo(new[] { "Account", "AccountFeed" }));
            Assert.That(BatchSizes(_h), Is.EqualTo(new[] { 2, 1 }));
        }

        //メタ情報のファイルで "Files": true が付いているオブジェクト
        List<string> ObjectsWithFiles()
        {
            using var json = JsonDocument.Parse(SavedFile!);
            return json.RootElement.GetProperty("Objects").EnumerateArray()
                .Where(e => e.TryGetProperty("Files", out var files) && files.ValueKind == JsonValueKind.True)
                .Select(e => e.GetProperty("Name").GetString()!).ToList();
        }

        [Test]
        public async Task ファイルを付けられるオブジェクトにだけ_Files_の印を保存する()
        {
            await SalesforceMetadataFile.UpdateAsync(Connect(_h), _project);

            //ContentDocumentLink の LinkedEntityId の referenceTo に入っているオブジェクトだけ (入っていないものにはキーごと書かない)
            Assert.That(ObjectsWithFiles(), Is.EquivalentTo(new[] { "User", "Account", "Contact", "Opportunity", "Delivery__c" }));
            Assert.That(Encoding.UTF8.GetString(SavedFile!).Split("\"Files\"").Length - 1, Is.EqualTo(5));
            var file = SalesforceMetadataFile.FromProject(_project);
            Assert.That(file.Find(TestConnections.DataSourceName, "Account")!.ToTableDefinition().Columns.Select(e => e.Name), Has.Some.EqualTo("Files"));
            Assert.That(file.Find(TestConnections.DataSourceName, "Task")!.ToTableDefinition().Columns.Select(e => e.Name), Has.None.EqualTo("Files"));
            //ContentDocumentLink そのものは取り込まない (名指ししていない)
            Assert.That(SavedObjects, Has.None.EqualTo("ContentDocumentLink"));
        }

        [Test]
        public async Task ContentDocumentLink_を名指ししていれば_describe_は足さない()
        {
            await SalesforceMetadataFile.UpdateAsync(Connect(_h, e => e.Objects = new() { "Account", "Task", "ContentDocumentLink" }), _project);
            Assert.That(BatchSizes(_h), Is.EqualTo(new[] { 3 }));
            Assert.That(ObjectsWithFiles(), Is.EqualTo(new[] { "Account" }));
        }

        [TestCase(404)]
        [TestCase(403)]
        public async Task ContentDocumentLink_を_describe_できなければどのオブジェクトにも付けない(int status)
        {
            _h.Mock.FailDescribe("ContentDocumentLink", status);
            await SalesforceMetadataFile.UpdateAsync(Connect(_h), _project);

            //例外にしない。ほかの定義はいつもどおり保存する
            Assert.That(SavedObjects, Has.Count.EqualTo(8));
            Assert.That(ObjectsWithFiles(), Is.Empty);
            Assert.That(Encoding.UTF8.GetString(SavedFile!), Does.Not.Contain("\"Files\""));
            Assert.That(SalesforceMetadataFile.FromProject(_project).Find(TestConnections.DataSourceName, "Account")!.ToTableDefinition().Columns.Select(e => e.Name), Has.None.EqualTo("Files"));
        }

        [TestCase(500, SalesforceErrorKind.ServiceUnavailable)]
        [TestCase(503, SalesforceErrorKind.ServiceUnavailable)]
        [TestCase(400, SalesforceErrorKind.InvalidRequest)]
        public async Task ContentDocumentLink_の_describe_が_404_と_403_以外で失敗したらエラーでファイルを変えない(int status, SalesforceErrorKind kind)
        {
            await SalesforceMetadataFile.UpdateAsync(Connect(_h), _project);
            var before = SavedFile!;
            Assert.That(ObjectsWithFiles(), Is.Not.Empty);

            //一時的な障害のとき、ファイルの列の無いメタ情報で上書きしない
            _h.Mock.FailDescribe("ContentDocumentLink", status);
            var e = Assert.ThrowsAsync<SalesforceException>(() => SalesforceMetadataFile.UpdateAsync(Connect(_h), _project))!;
            Assert.That(e.Kind, Is.EqualTo(kind));
            Assert.That(e.Message, Does.Contain("ContentDocumentLink"));
            Assert.That(SavedFile, Is.EqualTo(before));
        }

        [Test]
        public async Task Objects_の無い名前はエラーでファイルを変えない()
        {
            await SalesforceMetadataFile.UpdateAsync(Connect(_h, e => e.Objects = new() { "Account" }), _project);
            var before = SavedFile!;

            //組織に無い名前 (大文字小文字の違いも別の名前)
            foreach (var name in new[] { "NoSuchObject__c", "account" })
            {
                _h.Mock.ClearRequests();
                var e = Assert.ThrowsAsync<SalesforceException>(() => SalesforceMetadataFile.UpdateAsync(Connect(_h, s => s.Objects = new() { "Contact", name }), _project));
                Assert.That(e!.Kind, Is.EqualTo(SalesforceErrorKind.NotFound));
                Assert.That(e.Message, Does.Contain(name).And.Contain("Objects"));
                //一覧に無いと分かった時点でやめる (describe は読まない)
                Assert.That(BatchSizes(_h), Is.Empty);
                Assert.That(SavedFile, Is.EqualTo(before));
            }

            //一覧にはあるが describe を読めない (権限が無いなど)
            _h.Mock.FailDescribe("Contact");
            var denied = Assert.ThrowsAsync<SalesforceException>(() => SalesforceMetadataFile.UpdateAsync(Connect(_h, s => s.Objects = new() { "Account", "Contact" }), _project));
            Assert.That(denied!.Message, Does.Contain("'Contact'").And.Contain("INSUFFICIENT_ACCESS_OR_READONLY"));
            Assert.That(SavedFile, Is.EqualTo(before));
            Assert.That(SavedObjects, Is.EqualTo(new[] { "Account" }));
        }

        [Test]
        public async Task 既定の絞り込みで選んだオブジェクトの_describe_が読めなければ外して続ける()
        {
            _h.Mock.FailDescribe("Contact");
            await SalesforceMetadataFile.UpdateAsync(Connect(_h), _project);
            Assert.That(SavedObjects, Has.Count.EqualTo(7).And.None.EqualTo("Contact"));
        }

        [Test]
        public async Task 版が組織の版の一覧に無ければエラーでファイルを変えない()
        {
            await SalesforceMetadataFile.UpdateAsync(Connect(_h, e => e.Objects = new() { "Account" }), _project);
            var before = SavedFile!;
            _h.Mock.ClearRequests();

            var error = Assert.ThrowsAsync<SalesforceException>(() => SalesforceMetadataFile.UpdateAsync(Connect(_h, e => e.ApiVersion = "30.0"), _project));
            Assert.That(error!.Message, Does.Contain("API version 30.0").And.Contain(_h.Mock.ApiVersion));
            //版の一覧だけを読んでやめる (その版のパスには送らない)
            Assert.That(_h.Mock.Requests.Where(e => e.Path.Contains("/v30.0", StringComparison.Ordinal)), Is.Empty);
            Assert.That(_h.Mock.Requests.Select(e => e.Path), Has.Some.EqualTo("/services/data/").Or.Some.EqualTo("/services/data"));
            Assert.That(SavedFile, Is.EqualTo(before));
        }

        [Test]
        public async Task describe_は_25_件ずつまとめて読む()
        {
            //オブジェクトが 60 個の架空の組織 (モックは 26 件以上の composite/batch を断る)
            const int count = 60;
            static string Name(int i) => $"Item{i:D2}__c";
            var mock = MockSalesforce.FromObject(new
            {
                objects = Enumerable.Range(1, count).ToDictionary(Name, i => (object)new
                {
                    label = "品目 " + i,
                    keyPrefix = "b" + i.ToString("D2"),
                    custom = true,
                    fields = new Dictionary<string, object> { ["Name"] = new { type = "string", label = "名前", length = 80, nameField = true, nillable = false } },
                }),
            });
            await using var h = await MockHarness.StartAsync(_reversed, mock: mock);
            h.Mock.ClearRequests();

            await SalesforceMetadataFile.UpdateAsync(Connect(h), _project);
            //最後の 1 件は ContentDocumentLink (この組織には無いので 404 = ファイルの印は付かない)
            Assert.That(BatchSizes(h), Is.EqualTo(new[] { 25, 25, 10, 1 }));
            Assert.That(Encoding.UTF8.GetString(SavedFile!), Does.Not.Contain("\"Files\""));
            Assert.That(SavedObjects, Is.EquivalentTo(Enumerable.Range(1, count).Select(Name)));

            //名指しでも同じ
            h.Mock.ClearRequests();
            var named = Enumerable.Range(1, 26).Select(Name).Reverse().ToList();
            await SalesforceMetadataFile.UpdateAsync(Connect(h, e => e.Objects = named), _project);
            Assert.That(BatchSizes(h), Is.EqualTo(new[] { 25, 1, 1 }));
            Assert.That(SavedObjects, Is.EquivalentTo(named));
        }
    }
}
