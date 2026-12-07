using Codeer.LowCode.Blazor.Connectors.Salesforce.DesignerTest.Drivers;
using Codeer.LowCode.Blazor.Connectors.Salesforce.DesignerTest.Harness;
using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.DesignerTest
{
    /// <summary>
    /// デザイナ (Example/LowCodeApp.Designer) を起動して、Tools &gt; Salesforce のメタ情報を更新 を利用者と同じ流れで通す:
    /// Example/Design の写しを開く → メニューで更新 → メタ情報のファイルがモックの定義どおりに書かれる → 表と列がデザイナに出る → 表からモジュールを作る。
    /// 相手はモック (このプロセスの中で Kestrel に立てる)。
    /// </summary>
    [NonParallelizable]
    public class SalesforceDesignerTest
    {
        const string DataSource = DesignProject.DataSourceName;
        static readonly string[] UpdateMenu = { "Salesforce のメタ情報を更新", "Update Salesforce Metadata" };
        static readonly string[] UpdatedMessage = { "Salesforce のメタ情報を更新しました。", "Salesforce metadata has been updated." };
        //Example/Design のメタ情報のファイルのオブジェクト (Objects を書かない接続文字列で、モックの定義から省略時の選び方で選んだもの。ファイルの中は名前の順)
        static readonly string[] ExampleTables = { "Account", "Contact", "Delivery__c", "Opportunity", "OpportunityLineItem", "ShippingHistory__c", "Task", "User" };
        //Example の Salesforce のモジュール (AppUser は SQLite。一時の SQLite には表が無いのでデザインチェックの対象にしない)
        static readonly string[] ExampleSalesforceModules = { "Account", "Contact", "Opportunity", "OpportunityLineItem", "Delivery", "SalesByAccount", "AccountCountFlow", "SalesforceUser" };
        static readonly TimeSpan LaunchLimit = TimeSpan.FromSeconds(120);
        static readonly TimeSpan Timeout = DesignerDriver.DefaultTimeout;

        MockServer _mock = null!;
        DesignProject _project = null!;
        readonly List<DesignerDriver> _designers = new();

        [SetUp]
        public async Task SetUp()
        {
            _mock = await MockServer.StartAsync();
            _project = new DesignProject();
            _project.WriteConnectionString(DesignProject.MockConnectionString(_mock.Url));
        }

        [TearDown]
        public async Task TearDown()
        {
            //このテストが起動したデザイナだけを止める
            foreach (var designer in _designers) designer.Dispose();
            _designers.Clear();
            await _mock.DisposeAsync();
            _project.Dispose();
            Assert.That(File.Exists(_project.SettingsFile), Is.False, "the settings file of the temporary copy is deleted");
        }

        DesignerDriver Launch()
        {
            _project.CleanIdeState();
            var designer = DesignerDriver.Launch(_project.ProjectFile, LaunchLimit);
            _designers.Add(designer);
            return designer;
        }

        void Close(DesignerDriver designer)
        {
            designer.Dispose();
            _designers.Remove(designer);
        }

        /// <summary>メニューで更新して、成功のトーストを待つ (Salesforce のメタ情報の更新は警告のモーダルを出さない)。</summary>
        static void UpdateMetadata(DesignerDriver designer)
        {
            var previous = designer.CurrentToast;
            designer.ClickExtensionMenu(UpdateMenu);
            var toast = designer.WaitForNewToast(previous, Timeout);
            Assert.That(toast.IsSuccess, Is.True, toast.Message);
            Assert.That(UpdatedMessage, Does.Contain(toast.Message));
        }

        /// <summary>メニューで更新して、エラーの MessageWindow の文言を返す (成功のトーストは出ない)。</summary>
        static string UpdateMetadataExpectingError(DesignerDriver designer, TimeSpan timeout)
        {
            var previous = designer.CurrentToast;
            designer.ClickExtensionMenu(UpdateMenu);
            var message = designer.WaitForMessageWindowAndClose(timeout);
            Assert.That(designer.HasNewToast(previous), Is.False, "no toast (the update did not succeed)");
            return message;
        }

        /// <summary>メインウィンドウとトースト以外のウィンドウが出ていない。MessageWindow が出ていれば、その文言で失敗にする。</summary>
        static void AssertNoOtherWindow(DesignerDriver designer)
        {
            var windows = designer.GetOtherVisibleWindows();
            if (windows.Contains("Codeer.LowCode.Blazor.Designer.Views.Windows.MessageWindow"))
                Assert.Fail("Unexpected MessageWindow: " + designer.WaitForMessageWindowAndClose(Timeout));
            Assert.That(windows, Is.Empty, "no other window");
        }

        /// <summary>デザインチェックの指摘のうち、モジュールに付いたもの ("種類 モジュール名:" か "種類 モジュール名.")。</summary>
        static List<string> ChecksOf(List<string> check, IEnumerable<string> modules)
            => check.Where(e => modules.Any(m => e.Contains($" {m}:") || e.Contains($" {m}."))).ToList();

        static DesignerDriver.TableInfo Table(List<DesignerDriver.TableInfo> tables, string name)
            => tables.Single(e => e.Name == name);

        static DesignerDriver.ColumnInfo Column(DesignerDriver.TableInfo table, string name)
            => table.Columns.Single(e => e.Name == name);

        static JsonNode ReadJson(string path) => JsonNode.Parse(File.ReadAllText(path))!;

        static JsonObject FileTable(JsonNode file, string name)
            => file["Objects"]!.AsArray().Single(e => (string?)e!["Name"] == name)!.AsObject();

        static JsonObject FileColumn(JsonObject table, string name)
            => table["Fields"]!.AsArray().Single(e => (string?)e!["Name"] == name)!.AsObject();

        static List<string> FileColumnNames(JsonObject table)
            => table["Fields"]!.AsArray().Select(e => (string)e!["Name"]!).ToList();

        static List<string?> FileTableNames(JsonNode file)
            => file["Objects"]!.AsArray().Select(e => (string?)e!["Name"]).ToList();

        // ---------------------------------------------------------------- 開く

        [Test]
        public void OpenProject_WithoutMetadataFile_HasNoSalesforceTablesAndSendsNoRequest()
        {
            _project.DeleteMetadataFile();
            var designer = Launch();
            //開いた直後の非同期の処理が落ち着くのを待つ
            Thread.Sleep(2000);

            Assert.That(designer.GetTables(DataSource), Is.Empty);
            Assert.That(_mock.RequestCount, Is.EqualTo(0), "the designer must not call Salesforce when opening a project");
            AssertNoOtherWindow(designer);
            Assert.That(File.Exists(_project.MetadataFile), Is.False);
            Assert.That(designer.GetExtensionMenuHeaders().Intersect(UpdateMenu), Is.Not.Empty);

            //メタ情報が無いことはデザインチェックで知らせる (直し方 = メニューの名前つき)
            var check = designer.RunDesignCheck();
            foreach (var e in check) TestContext.WriteLine("design check: " + e);
            Assert.That(check.Where(e => e.Contains($"'{DataSource}'") && (e.Contains("メタ情報がありません") || e.Contains("There is no Salesforce metadata"))).ToList(), Has.Count.EqualTo(1));
            Assert.That(_mock.RequestCount, Is.EqualTo(0), "the design check does not call Salesforce");
        }

        [Test]
        public void OpenProject_WithMetadataFile_ShowsTablesWithoutRequests()
        {
            var designer = Launch();
            Thread.Sleep(2000);

            var tables = designer.GetTables(DataSource);
            Assert.That(tables.Select(e => e.Name), Is.EquivalentTo(ExampleTables));
            Assert.That(_mock.RequestCount, Is.EqualTo(0), "the designer reads the metadata file, not Salesforce");
            AssertNoOtherWindow(designer);
        }

        // ---------------------------------------------------------------- デザインチェック

        [Test]
        public void DesignCheck_ExampleDesign_HasNoIssuesOnSalesforceModules()
        {
            var designer = Launch();
            Thread.Sleep(2000);

            var check = designer.RunDesignCheck();
            foreach (var e in check) TestContext.WriteLine("design check: " + e);
            //Example の Salesforce のモジュールには指摘が無い (付いているメタ情報のファイルで表と列が解決する)
            Assert.That(ChecksOf(check, ExampleSalesforceModules), Is.Empty);
            //接続文字列・メタ情報の案内も出ない
            Assert.That(check.Where(e => e.Contains("Salesforce")), Is.Empty);
            Assert.That(_mock.RequestCount, Is.EqualTo(0), "the design check does not call Salesforce");
            AssertNoOtherWindow(designer);
        }

        // ---------------------------------------------------------------- 更新

        [Test]
        public void UpdateMetadata_WritesFileAsMockDefinitions_AndShowsTables()
        {
            _project.DeleteMetadataFile();
            var designer = Launch();
            Thread.Sleep(2000);
            Assert.That(designer.GetTables(DataSource), Is.Empty);

            UpdateMetadata(designer);
            Assert.That(_mock.RequestCount, Is.GreaterThan(0));
            Assert.That(File.Exists(_project.MetadataFile), Is.True);
            Thread.Sleep(1000);
            AssertNoOtherWindow(designer);

            var file = ReadJson(_project.MetadataFile);
            //Example/Design のファイルはモックの定義から作ったもの。同じ内容になる
            Assert.That(JsonNode.DeepEquals(file, ReadJson(DesignProject.ExampleMetadataFile)), Is.True,
                "the updated file equals Example/Design/ServerFiles/salesforce.Salesforce.metadata.json");
            Assert.That((string?)file["ApiVersion"], Is.EqualTo("68.0"));
            Assert.That(FileTableNames(file), Is.EqualTo(ExampleTables), "in the order of the names");

            var account = FileTable(file, "Account");
            Assert.That((bool?)account["Files"], Is.True, "Account can have files (ContentDocumentLink.LinkedEntityId)");
            Assert.That(FileColumnNames(account), Does.Contain("Id").And.Contain("Name").And.Contain("Type").And.Contain("AnnualRevenue").And.Contain("NumberOfEmployees").And.Contain("CreatedDate"));
            Assert.That(FileColumnNames(account), Does.Not.Contain("BillingAddress"), "an address field is not a column");
            Assert.That((string?)FileColumn(account, "Type")["Type"], Is.EqualTo("picklist"));
            Assert.That(FileColumn(account, "Type")["PicklistValues"]!.AsArray().Select(e => (string?)e!["Value"]), Does.Contain("Prospect").And.Contain("Customer - Direct"));
            Assert.That((bool?)FileColumn(account, "Name")["NameField"], Is.True);
            Assert.That((bool?)FileTable(file, "OpportunityLineItem")["Files"], Is.Null, "OpportunityLineItem cannot have files");
            Assert.That(FileTableNames(file), Does.Not.Contain("AccountFeed").And.Not.Contain("AccountHistory").And.Not.Contain("AppSetting__c"),
                "related objects and custom settings are not chosen when Objects is omitted");
            //接続の情報は入らない
            var text = File.ReadAllText(_project.MetadataFile);
            Assert.That(text, Does.Not.Contain(DesignProject.MockClientSecret).And.Not.Contain(DesignProject.MockClientId).And.Not.Contain("127.0.0.1"));

            //デザイナに表と列が出る
            var tables = designer.GetTables(DataSource);
            Assert.That(tables.Select(e => e.Name), Is.EquivalentTo(ExampleTables));
            var accountTable = Table(tables, "Account");
            Assert.That(accountTable.Columns.Select(e => e.Name), Is.EqualTo(FileColumnNames(account).Append("Files")), "the pseudo column Files comes last");
            Assert.That(Column(accountTable, "Id").NetTypeFullName, Is.EqualTo(typeof(string).FullName));
            Assert.That(Column(accountTable, "Name").NetTypeFullName, Is.EqualTo(typeof(string).FullName));
            Assert.That(Column(accountTable, "Name").IsNullable, Is.True, "required fields are nullable columns (Salesforce checks them on save)");
            Assert.That(Column(accountTable, "AnnualRevenue").NetTypeFullName, Is.EqualTo(typeof(decimal).FullName));
            Assert.That(Column(accountTable, "NumberOfEmployees").NetTypeFullName, Is.EqualTo(typeof(long).FullName));
            Assert.That(Column(accountTable, "CreatedDate").NetTypeFullName, Is.EqualTo(typeof(DateTime).FullName));
            Assert.That(Column(accountTable, "CreatedDate").IsUtcInstant, Is.True);
            Assert.That(Column(accountTable, "Files").RawDbTypeName, Is.EqualTo("salesforce_files"));
            Assert.That(Column(accountTable, "Type").RawDbTypeName, Is.EqualTo("salesforce_picklist"));
            var delivery = Table(tables, "Delivery__c");
            Assert.That(Column(delivery, "ScheduledDate__c").NetTypeFullName, Is.EqualTo(typeof(DateOnly).FullName));
            Assert.That(Column(delivery, "DeliveryTime__c").NetTypeFullName, Is.EqualTo(typeof(TimeOnly).FullName));
            Assert.That(Column(delivery, "IsUrgent__c").NetTypeFullName, Is.EqualTo(typeof(bool).FullName));
            Assert.That(Column(delivery, "IsUrgent__c").IsNullable, Is.False, "a checkbox is never empty");
            Assert.That(Column(delivery, "Options__c").NetTypeFullName, Is.EqualTo(typeof(string).FullName));
            Assert.That(Table(tables, "OpportunityLineItem").Columns.Select(e => e.Name), Does.Not.Contain("Files"));
        }

        [Test]
        public async Task UpdateMetadata_AfterFieldAdded_FollowsMock()
        {
            var designer = Launch();
            UpdateMetadata(designer);
            Assert.That(Table(designer.GetTables(DataSource), "Account").Columns.Select(e => e.Name), Does.Not.Contain("Email__c"));

            //Salesforce で項目を足した (標準オブジェクトとカスタムオブジェクト。同じ URL で、データを差し替えたモックを立て直す)
            await _mock.RestartAsync(MockServer.DataWithFields(
                ("Account", "Email__c", """{"type": "email", "label": "代表メール"}"""),
                ("Delivery__c", "Weight__c", """{"type": "double", "label": "重量", "precision": 10, "scale": 2}""")));

            //更新するまではファイルの定義のまま
            Assert.That(Table(designer.GetTables(DataSource), "Account").Columns.Select(e => e.Name), Does.Not.Contain("Email__c"));

            UpdateMetadata(designer);
            var file = ReadJson(_project.MetadataFile);
            Assert.That(FileColumnNames(FileTable(file, "Account")), Does.Contain("Email__c"));
            Assert.That((string?)FileColumn(FileTable(file, "Account"), "Email__c")["Type"], Is.EqualTo("email"));
            Assert.That(FileColumnNames(FileTable(file, "Delivery__c")), Does.Contain("Weight__c"));
            Assert.That((string?)FileColumn(FileTable(file, "Delivery__c"), "Weight__c")["Type"], Is.EqualTo("double"));

            var tables = designer.GetTables(DataSource);
            Assert.That(Column(Table(tables, "Account"), "Email__c").NetTypeFullName, Is.EqualTo(typeof(string).FullName));
            Assert.That(Column(Table(tables, "Delivery__c"), "Weight__c").NetTypeFullName, Is.EqualTo(typeof(decimal).FullName));
            AssertNoOtherWindow(designer);
        }

        [Test]
        public async Task UpdateMetadata_AfterFieldRemoved_FollowsMock()
        {
            var designer = Launch();
            UpdateMetadata(designer);
            Assert.That(Table(designer.GetTables(DataSource), "Account").Columns.Select(e => e.Name), Does.Contain("Website"));

            //Salesforce で項目を消した (同じ URL で、データを差し替えたモックを立て直す)
            await _mock.RestartAsync(MockServer.DataWithoutField("Account", "Website"));
            UpdateMetadata(designer);

            Assert.That(FileColumnNames(FileTable(ReadJson(_project.MetadataFile), "Account")), Does.Not.Contain("Website").And.Contain("Phone"));
            Assert.That(Table(designer.GetTables(DataSource), "Account").Columns.Select(e => e.Name), Does.Not.Contain("Website"));
            AssertNoOtherWindow(designer);
        }

        [Test]
        public void UpdateMetadata_WithObjects_WritesOnlyThoseObjects()
        {
            var designer = Launch();
            UpdateMetadata(designer);
            Close(designer);

            //取り込むオブジェクトを Objects で 2 つにする
            _project.WriteConnectionString(DesignProject.MockConnectionString(_mock.Url, objects: "Contact,Account"));
            designer = Launch();
            Thread.Sleep(2000);
            //表の定義はファイルから読む (Objects は更新で取り込むものを決めるだけ)。更新するまではファイルのとおり
            Assert.That(designer.GetTables(DataSource).Select(e => e.Name), Is.EquivalentTo(ExampleTables));

            UpdateMetadata(designer);
            var file = ReadJson(_project.MetadataFile);
            Assert.That(FileTableNames(file), Is.EqualTo(new[] { "Account", "Contact" }));
            //ファイルを付けられるかは Objects に ContentDocumentLink が無くても読む
            Assert.That((bool?)FileTable(file, "Account")["Files"], Is.True);
            Assert.That(designer.GetTables(DataSource).Select(e => e.Name), Is.EquivalentTo(new[] { "Account", "Contact" }));
            AssertNoOtherWindow(designer);
        }

        [Test]
        public async Task UpdateMetadata_WithFieldsNotUsableAsColumns_SkipsThem()
        {
            //列にしない型の項目 (住所)。Salesforce のメタ情報の更新は、列にしない項目を黙って外す (警告のモーダルは出さない)
            await _mock.RestartAsync(MockServer.DataWithFields(
                ("Delivery__c", "DeliveryAddress__c", """{"type": "address", "label": "納品先住所"}""")));

            var designer = Launch();
            UpdateMetadata(designer);
            Thread.Sleep(1000);
            AssertNoOtherWindow(designer);

            var file = ReadJson(_project.MetadataFile);
            Assert.That(FileColumnNames(FileTable(file, "Delivery__c")), Does.Not.Contain("DeliveryAddress__c"));
            Assert.That(FileColumnNames(FileTable(file, "Account")), Does.Not.Contain("BillingAddress"));
            Assert.That(Table(designer.GetTables(DataSource), "Delivery__c").Columns.Select(e => e.Name), Does.Not.Contain("DeliveryAddress__c").And.Contain("DeliveryCode__c"));
        }

        // ---------------------------------------------------------------- エラー

        [Test]
        public async Task UpdateMetadata_WhenUnreachable_ShowsErrorAndKeepsFile()
        {
            var designer = Launch();
            UpdateMetadata(designer);
            var before = File.ReadAllText(_project.MetadataFile);

            await _mock.StopAsync();
            var message = UpdateMetadataExpectingError(designer, TimeSpan.FromSeconds(90));
            TestContext.WriteLine("error message: " + message);
            Assert.That(message, Is.Not.Empty);
            Assert.That(message, Does.Not.Contain(DesignProject.MockClientSecret));

            Assert.That(designer.HasExited, Is.False);
            Assert.That(File.ReadAllText(_project.MetadataFile), Is.EqualTo(before));
            Assert.That(designer.GetTables(DataSource).Select(e => e.Name), Is.EquivalentTo(ExampleTables));
            AssertNoOtherWindow(designer);
        }

        [Test]
        public void UpdateMetadata_WithWrongClientSecret_ShowsErrorAndKeepsFile()
        {
            const string wrongSecret = "mock-client-secret-wrong-0000";
            _project.WriteConnectionString(DesignProject.MockConnectionString(_mock.Url, clientSecret: wrongSecret));
            var before = File.ReadAllText(_project.MetadataFile);
            var designer = Launch();

            var message = UpdateMetadataExpectingError(designer, Timeout);
            TestContext.WriteLine("error message: " + message);
            Assert.That(message, Is.Not.Empty);
            Assert.That(message, Does.Not.Contain(wrongSecret), "the client secret is not in the message");
            Assert.That(_mock.RequestCount, Is.GreaterThan(0));

            Assert.That(designer.HasExited, Is.False);
            Assert.That(File.ReadAllText(_project.MetadataFile), Is.EqualTo(before));
            Assert.That(designer.GetTables(DataSource).Select(e => e.Name), Is.EquivalentTo(ExampleTables));
            AssertNoOtherWindow(designer);
        }

        [Test]
        public void UpdateMetadata_WithUnknownObject_ShowsErrorAndKeepsFile()
        {
            //Objects の 1 つが無いオブジェクト。ほかのオブジェクトが読めてもファイルは変えない
            _project.WriteConnectionString(DesignProject.MockConnectionString(_mock.Url, objects: "Account,Contact,Missing__c"));
            var before = File.ReadAllText(_project.MetadataFile);
            var designer = Launch();

            var message = UpdateMetadataExpectingError(designer, Timeout);
            TestContext.WriteLine("error message: " + message);
            Assert.That(message, Is.Not.Empty);

            Assert.That(designer.HasExited, Is.False);
            Assert.That(File.ReadAllText(_project.MetadataFile), Is.EqualTo(before));
            AssertNoOtherWindow(designer);
        }

        [Test]
        public void UpdateMetadata_WithInvalidConnectionString_ShowsErrorWithoutRequests()
        {
            //必須の ClientSecret が無い
            _project.WriteConnectionString($"Provider=Salesforce;Url={_mock.Url};ClientId={DesignProject.MockClientId};ApiVersion=68.0");
            var before = File.ReadAllText(_project.MetadataFile);
            var designer = Launch();
            Thread.Sleep(2000);
            Assert.That(designer.HasExited, Is.False, "the designer opens the project");
            AssertNoOtherWindow(designer);

            //誤りはデザインチェックに出る (接続は作らずに飛ばす)
            var check = designer.RunDesignCheck();
            foreach (var e in check) TestContext.WriteLine("design check: " + e);
            Assert.That(check.Where(e => e.Contains($"'{DataSource}'") && e.Contains("ClientSecret is required")).ToList(), Has.Count.EqualTo(1));

            var message = UpdateMetadataExpectingError(designer, Timeout);
            TestContext.WriteLine("error message: " + message);
            Assert.That(message, Does.Contain("ClientSecret"));
            Assert.That(designer.HasExited, Is.False);
            Assert.That(File.ReadAllText(_project.MetadataFile), Is.EqualTo(before));
            Assert.That(_mock.RequestCount, Is.EqualTo(0));
            AssertNoOtherWindow(designer);
        }

        // ---------------------------------------------------------------- モジュール

        [Test]
        public async Task CreateModuleFromTable_AfterUpdate_FieldsFollowColumns()
        {
            var designer = Launch();
            designer.SuspendFileWatcher();
            await _mock.RestartAsync(MockServer.DataWithFields(
                ("Account", "Email__c", """{"type": "email", "label": "代表メール"}""")));
            UpdateMetadata(designer);

            designer.CreateModuleFromTable("AccountCopy", DataSource, "Account");
            Assert.That(File.Exists(Path.Combine(_project.Directory, "Modules", "AccountCopy.mod.json")), Is.True);
            using (var module = designer.GetModuleDesign("AccountCopy"))
            {
                var root = module.RootElement;
                Assert.That(root.GetProperty("DataSourceName").GetString(), Is.EqualTo(DataSource));
                Assert.That(root.GetProperty("DbTable").GetString(), Is.EqualTo("Account"));
                var fields = Fields(root);
                foreach (var e in fields) TestContext.WriteLine($"field: {e.Key} {e.Value.Name} {e.Value.Type} SaveAsUtc={e.Value.SaveAsUtc}");
                Assert.That(fields.Keys, Does.Contain("Id").And.Contain("Name").And.Contain("Email__c").And.Contain("AnnualRevenue").And.Contain("NumberOfEmployees").And.Contain("CreatedDate").And.Contain("Files"));
                //Id はシステムの Id、ファイルの疑似の列はファイルのフィールド (コネクターの列の変換)
                Assert.That(fields["Id"], Is.EqualTo(new FieldInfo("Id", "IdFieldDesign", false)));
                Assert.That(fields["Files"].Type, Is.EqualTo("SalesforceFilesFieldDesign"));
                Assert.That(fields["Name"].Type, Is.EqualTo("TextFieldDesign"));
                Assert.That(fields["Email__c"].Type, Is.EqualTo("TextFieldDesign"));
                Assert.That(fields["Type"].Type, Is.EqualTo("TextFieldDesign"), "a picklist is a text column (the API value)");
                Assert.That(fields["AnnualRevenue"].Type, Is.EqualTo("NumberFieldDesign"));
                Assert.That(fields["NumberOfEmployees"].Type, Is.EqualTo("NumberFieldDesign"));
                Assert.That(fields["CreatedDate"].Type, Is.EqualTo("DateTimeFieldDesign"));
                Assert.That(fields["CreatedDate"].SaveAsUtc, Is.True, "Salesforce date-times are UTC instants");
            }

            designer.CreateModuleFromTable("DeliveryCopy", DataSource, "Delivery__c");
            using (var module = designer.GetModuleDesign("DeliveryCopy"))
            {
                var fields = Fields(module.RootElement);
                foreach (var e in fields) TestContext.WriteLine($"field: {e.Key} {e.Value.Name} {e.Value.Type} SaveAsUtc={e.Value.SaveAsUtc}");
                Assert.That(fields["ScheduledDate__c"].Type, Is.EqualTo("DateFieldDesign"));
                Assert.That(fields["DeliveredAt__c"].Type, Is.EqualTo("DateTimeFieldDesign"));
                Assert.That(fields["DeliveredAt__c"].SaveAsUtc, Is.True);
                Assert.That(fields["DeliveryTime__c"].Type, Is.EqualTo("TimeFieldDesign"));
                Assert.That(fields["IsUrgent__c"].Type, Is.EqualTo("BooleanFieldDesign"));
                Assert.That(fields["Quantity__c"].Type, Is.EqualTo("NumberFieldDesign"));
                Assert.That(fields["Options__c"].Type, Is.EqualTo("TextFieldDesign"), "a multi-select picklist is a text column (a;b)");
                Assert.That(fields["Opportunity__c"].Type, Is.EqualTo("TextFieldDesign"), "a reference is a text column (the Id)");
            }

            designer.OpenModule("AccountCopy");
            designer.WaitFor(() => designer.IsModuleEditorOpen("AccountCopy"), Timeout, "module editor opened");

            var check = designer.RunDesignCheck();
            foreach (var e in check) TestContext.WriteLine("design check: " + e);
            //Example の Salesforce のモジュールには指摘が無い (更新したメタ情報で列が解決する)
            Assert.That(ChecksOf(check, ExampleSalesforceModules), Is.Empty);
            //作ったモジュールにも指摘が無い (Id のフィールドがある)
            Assert.That(check.Where(e => e.Contains(" AccountCopy") || e.Contains(" DeliveryCopy")), Is.Empty);
            AssertNoOtherWindow(designer);
        }

        sealed record FieldInfo(string Name, string Type, bool SaveAsUtc);

        //DbColumn → フィールド
        static Dictionary<string, FieldInfo> Fields(JsonElement module)
        {
            var result = new Dictionary<string, FieldInfo>();
            foreach (var field in module.GetProperty("Fields").EnumerateArray())
            {
                if (!field.TryGetProperty("DbColumn", out var dbColumn) || dbColumn.ValueKind != JsonValueKind.String) continue;
                var type = field.GetProperty("TypeFullName").GetString()!.Split('.').Last();
                var saveAsUtc = field.TryGetProperty("SaveAsUtc", out var utc) && utc.ValueKind == JsonValueKind.True;
                result[dbColumn.GetString()!] = new FieldInfo(field.GetProperty("Name").GetString()!, type, saveAsUtc);
            }
            return result;
        }

        // ---------------------------------------------------------------- 実物

        //実物の組織のテスト用のオブジェクト (Docs/RealOrg-TestResults.md・Docs/SalesforceTestMetadata)
        static readonly string[] LiveObjects = { "Account", "Contact", "Opportunity", "OpportunityLineItem", "Delivery__c", "CLBTest__c", "CLBWriteTest__c" };

        /// <summary>
        /// 実物の組織 (SALESFORCE_RUN_LIVE=1 のときだけ)。接続文字列は環境変数 ConnectionStrings__Salesforce から一時コピーの設定に書き (取り込むオブジェクトは Objects をこのテストで決め直す)、
        /// メタ情報を更新するだけ (データは書かない)。接続文字列・URL・鍵・秘密はテストの出力に出さない。
        /// </summary>
        [Test]
        [Category("SalesforceLive")]
        public void Live_UpdateMetadata_WritesLiveObjects()
        {
            if (Environment.GetEnvironmentVariable("SALESFORCE_RUN_LIVE") != "1") Assert.Ignore("SALESFORCE_RUN_LIVE=1 のときだけ実物の組織に接続する。");
            var source = Environment.GetEnvironmentVariable("ConnectionStrings__Salesforce");
            if (string.IsNullOrWhiteSpace(source)) Assert.Fail("設定不足: SALESFORCE_RUN_LIVE=1 なのに環境変数 ConnectionStrings__Salesforce がない。");

            string connectionString;
            var secrets = new List<string>();
            try
            {
                var builder = new DbConnectionStringBuilder { ConnectionString = source };
                if (!builder.TryGetValue("Provider", out var provider) || !string.Equals(provider?.ToString(), "Salesforce", StringComparison.OrdinalIgnoreCase))
                    Assert.Fail("設定不足: ConnectionStrings__Salesforce は Provider=Salesforce の接続文字列にする。");
                foreach (var key in new[] { "Url", "ClientId", "ClientSecret" })
                {
                    if (builder.TryGetValue(key, out var value) && value?.ToString() is { Length: > 0 } secretText) secrets.Add(secretText.Trim().TrimEnd('/'));
                }
                if (builder.TryGetValue("Url", out var url) && Uri.TryCreate(url?.ToString(), UriKind.Absolute, out var uri)) secrets.Add(uri.Host);
                builder["Objects"] = string.Join(",", LiveObjects);
                connectionString = builder.ConnectionString ?? string.Empty;
            }
            catch (ArgumentException)
            {
                //接続文字列の中身を出さない
                Assert.Fail("設定不足: ConnectionStrings__Salesforce を接続文字列として読めない。");
                return;
            }
            //伏せる: 接続文字列の値 (長いものから)・トークンらしい長い文字・Id らしい文字
            string Mask(string text)
            {
                foreach (var secret in secrets.OrderByDescending(e => e.Length)) text = text.Replace(secret, "<secret>", StringComparison.OrdinalIgnoreCase);
                return Regex.Replace(text, @"[A-Za-z0-9!._\-]{40,}", "<masked>");
            }

            _project.WriteConnectionString(connectionString);
            _project.DeleteMetadataFile();
            var designer = Launch();
            var previous = designer.CurrentToast;
            designer.ClickExtensionMenu(UpdateMenu);
            //成功のトーストかエラーの MessageWindow を待つ
            DesignerDriver.Toast? toast = null;
            designer.WaitFor(() =>
            {
                if (designer.HasNewToast(previous))
                {
                    toast = designer.ReadCurrentToast();
                    return true;
                }
                return designer.GetOtherVisibleWindows().Count != 0;
            }, TimeSpan.FromSeconds(120), "toast or message");
            if (toast == null)
            {
                var error = designer.WaitForMessageWindowAndClose(Timeout);
                Assert.Fail("update failed: " + Mask(error));
            }
            Assert.That(toast!.IsSuccess, Is.True, Mask(toast.Message));
            Thread.Sleep(1000);
            AssertNoOtherWindow(designer);

            var text = File.ReadAllText(_project.MetadataFile);
            foreach (var secret in secrets) Assert.That(text.Contains(secret, StringComparison.OrdinalIgnoreCase), Is.False, "no connection information in the metadata file");
            var file = ReadJson(_project.MetadataFile);
            Assert.That(FileTableNames(file), Is.EquivalentTo(LiveObjects));
            foreach (var name in LiveObjects) TestContext.WriteLine($"{name}: " + string.Join(", ", FileTable(file, name)["Fields"]!.AsArray().Select(e => $"{e!["Name"]}:{e["Type"]}")));

            var account = FileTable(file, "Account");
            Assert.That((bool?)account["Files"], Is.True);
            Assert.That(FileColumnNames(account), Does.Contain("Id").And.Contain("Name").And.Contain("SystemModstamp"));
            var test = FileTable(file, "CLBTest__c");
            Assert.That((bool?)test["Custom"], Is.True);
            Assert.That((string?)FileColumn(test, "Text__c")["Type"], Is.EqualTo("string"));
            Assert.That((string?)FileColumn(test, "Num__c")["Type"], Is.EqualTo("double"));
            Assert.That((string?)FileColumn(test, "Date__c")["Type"], Is.EqualTo("date"));
            Assert.That((string?)FileColumn(test, "DateTime__c")["Type"], Is.EqualTo("datetime"));
            Assert.That((string?)FileColumn(test, "Check__c")["Type"], Is.EqualTo("boolean"));
            Assert.That((string?)FileColumn(test, "Multi__c")["Type"], Is.EqualTo("multipicklist"));
            Assert.That((string?)FileColumn(test, "Account__c")["Type"], Is.EqualTo("reference"));
            var delivery = FileTable(file, "Delivery__c");
            Assert.That(FileColumnNames(delivery), Does.Contain("DeliveryCode__c").And.Contain("ScheduledDate__c").And.Contain("DeliveredAt__c").And.Contain("DeliveryTime__c").And.Contain("Status__c"));
            Assert.That(FileColumnNames(FileTable(file, "CLBWriteTest__c")), Does.Contain("Num__c").And.Contain("Required__c").And.Contain("Formula__c"));

            var tables = designer.GetTables(DataSource);
            Assert.That(tables.Select(e => e.Name), Is.EquivalentTo(LiveObjects));
            Assert.That(Column(Table(tables, "CLBTest__c"), "Num__c").NetTypeFullName, Is.EqualTo(typeof(decimal).FullName));
            Assert.That(Column(Table(tables, "CLBTest__c"), "DateTime__c").IsUtcInstant, Is.True);
            Assert.That(Column(Table(tables, "Delivery__c"), "DeliveryTime__c").NetTypeFullName, Is.EqualTo(typeof(TimeOnly).FullName));
            Assert.That(Column(Table(tables, "Account"), "Files").RawDbTypeName, Is.EqualTo("salesforce_files"));
        }
    }
}
