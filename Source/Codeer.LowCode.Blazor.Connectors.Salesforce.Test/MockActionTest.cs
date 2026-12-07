using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>
    /// モックを相手に、本体の ExecuteSqlField (ストアドプロシージャ) からフロー・呼び出し可能 Apex を実行する。
    /// 画面のボタンで Submit したときと同じ経路 (ModuleDataIO.SubmitWithTransactionAsync)。モックのアクションは切り替えの影響を受けないので既定だけで流す。
    /// </summary>
    public class MockActionTest
    {
        MockHarness _h = null!;

        [TearDown]
        public async Task TearDown()
        {
            if (_h != null) await _h.DisposeAsync();
        }

        static ExecuteSqlFieldDesign Exec(string name, ExecuteSqlTiming timing, params DbParameterSetting[] parameters)
        {
            var exec = new ExecuteSqlFieldDesign { Name = "Run", Timing = timing };
            exec.ExecuteSqlSetting.CommandType = ExecuteSqlCommandType.StoredProcedure;
            exec.ExecuteSqlSetting.MethodType = ExecuteSqlMethodType.Scalar;
#pragma warning disable CS0612 //実行時にファイルから読む SQL の入れ物 (処理の名前)。テストでは直接入れる
            exec.ExecuteSqlSetting.SqlText = name;
#pragma warning restore CS0612
            exec.ExecuteSqlSetting.Parameters.AddRange(parameters);
            return exec;
        }

        //表を持たないモジュール。Industry / Name が引数、Count / Note / Result に結果を書き戻す
        static ModuleDesign ActionModule(string name, params DbParameterSetting[] parameters)
        {
            var module = new ModuleDesign { Name = "ActionRunner", DataSourceName = TestConnections.DataSourceName, CanUpdate = true };
            module.Fields.Add(new TextFieldDesign { Name = "Industry", DbColumn = "Industry" });
            module.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "name" });
            module.Fields.Add(new NumberFieldDesign { Name = "Count", DbColumn = "Count" });
            module.Fields.Add(new TextFieldDesign { Name = "Note", DbColumn = "Note" });
            module.Fields.Add(new TextFieldDesign { Name = "Result", DbColumn = "result" });
            module.Fields.Add(Exec(name, ExecuteSqlTiming.Standalone, parameters));
            return module;
        }

        static DbParameterSetting Parameter(string name, DbParameterDirection direction) => new() { Name = name, DbType = "text", DbParameterDirection = direction };

        async Task<(ModuleData Data, ModuleSubmitResult Result)> RunAsync(ModuleDesign module, string? industry = null, string? name = null, string? note = null)
        {
            _h = await MockHarness.StartAsync(editDesign: d => ((IEditableModuleDesign)d.Modules).Add(module));
            _h.Mock.ClearRequests();
            var data = new ModuleData { Name = module.Name };
            data.Fields["Industry"] = new TextFieldData { Value = industry };
            data.Fields["Name"] = new TextFieldData { Value = name };
            data.Fields["Count"] = new NumberFieldData();
            data.Fields["Note"] = new TextFieldData { Value = note };
            data.Fields["Result"] = new TextFieldData();
            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = module.Name, CurrentEditingData = data } });
            return (data, results.Single());
        }

        List<global::Salesforce.Mock.MockRecordedRequest> ActionRequests => _h.Mock.Requests.Where(e => e.Path.Contains("/actions/custom/")).ToList();

        static string? Text(ModuleData data, string name) => ((TextFieldData)data.Fields[name]).Value;

        static SalesforceException? FindSalesforceException(Exception? e)
        {
            for (; e != null; e = e.InnerException) if (e is SalesforceException sf) return sf;
            return null;
        }

        [Test]
        public async Task フローで取引先を数えて出力を項目に戻す()
        {
            var (data, result) = await RunAsync(ActionModule("flow/CountAccounts",
                Parameter("Industry", DbParameterDirection.Input), Parameter("Count", DbParameterDirection.Output)), industry: "retail");

            Assert.That(result.ExceptionMessage, Is.Empty, result.ExceptionMessage);
            //業種が Retail の取引先は 2 件 (大文字小文字を区別しない)
            Assert.That(((NumberFieldData)data.Fields["Count"]).Value, Is.EqualTo(2m));
            var request = ActionRequests.Single();
            Assert.That(request.Method, Is.EqualTo("POST"));
            Assert.That(request.Path, Is.EqualTo("/services/data/v" + _h.Mock.ApiVersion + "/actions/custom/flow/CountAccounts"));
            Assert.That(request.Body, Is.EqualTo("""{"inputs":[{"Industry":"retail"}]}"""));
            //データは変わらない (照会も書き込みもしない)
            Assert.That(_h.Rows("Account"), Has.Count.EqualTo(7));
            Assert.That(_h.Mock.Requests.Where(e => !e.Path.Contains("/actions/custom/")), Is.Empty);
        }

        [Test]
        public async Task 引数が空なら全部を数える()
        {
            var (data, result) = await RunAsync(ActionModule("flow/CountAccounts",
                Parameter("Industry", DbParameterDirection.Input), Parameter("Count", DbParameterDirection.Output)));
            Assert.That(result.ExceptionMessage, Is.Empty, result.ExceptionMessage);
            Assert.That(((NumberFieldData)data.Fields["Count"]).Value, Is.EqualTo(7m));
            Assert.That(ActionRequests.Single().Body, Is.EqualTo("""{"inputs":[{"Industry":null}]}"""));
        }

        [Test]
        public async Task 入出力の引数はフローの出力で書き戻す()
        {
            //Stamp は文字の入力に " (done)" を付けて返す (入力と違う値。書き戻しが無ければ入力のまま)
            var (data, result) = await RunAsync(ActionModule("flow/Stamp",
                Parameter("Note", DbParameterDirection.InputOutput), Parameter("Industry", DbParameterDirection.Input)), industry: "Retail", note: "至急");
            Assert.That(result.ExceptionMessage, Is.Empty, result.ExceptionMessage);
            Assert.That(Text(data, "Note"), Is.EqualTo("至急 (done)"));
            var body = System.Text.Json.Nodes.JsonNode.Parse(ActionRequests.Single().Body!)!["inputs"]![0]!.AsObject();
            Assert.That(body.Select(e => e.Key), Is.EqualTo(new[] { "Note", "Industry" }));
            Assert.That((string?)body["Note"], Is.EqualTo("至急"));
        }

        [Test]
        public async Task Apexのoutputを戻り値で項目に戻す()
        {
            var (data, result) = await RunAsync(ActionModule("apex/Greeting",
                Parameter("name", DbParameterDirection.Input), Parameter("result", DbParameterDirection.MethodReturn)), name: "山田");
            Assert.That(result.ExceptionMessage, Is.Empty, result.ExceptionMessage);
            Assert.That(Text(data, "Result"), Is.EqualTo("Hello, 山田"));
            Assert.That(ActionRequests.Single().Path, Does.EndWith("/actions/custom/apex/Greeting"));
        }

        [Test]
        public async Task 失敗するフローは保存の失敗になる()
        {
            var (_, result) = await RunAsync(ActionModule("flow/Fail", Parameter("Count", DbParameterDirection.Output)));
            Assert.That(result.ExceptionMessage, Does.Contain("flow/Fail").And.Contain("An error occurred at element MyDecision (Decision).").And.Contain("FLOW_ELEMENT_ERROR"));
            var e = FindSalesforceException(result.Exception);
            Assert.That(e, Is.Not.Null);
            Assert.That(e!.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
            Assert.That(e.ErrorCode, Is.EqualTo("FLOW_ELEMENT_ERROR"));
            Assert.That(ActionRequests, Has.Count.EqualTo(1));
        }

        [TestCase("flow/NoSuchFlow")]
        [TestCase("apex/Echo")]
        public async Task 無いフローは保存の失敗になる(string name)
        {
            var (_, result) = await RunAsync(ActionModule(name));
            //実物と同じく 400 の結果 (MISSING_RECORD) が返る
            Assert.That(result.ExceptionMessage, Does.Contain("Action name not found").And.Contain("MISSING_RECORD"));
            Assert.That(FindSalesforceException(result.Exception)!.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
            Assert.That(ActionRequests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 名前の形が違えば送らずに保存の失敗になる()
        {
            var (_, result) = await RunAsync(ActionModule("CountAccounts"));
            Assert.That(result.ExceptionMessage, Does.Contain("flow/<flow API name>"));
            Assert.That(FindSalesforceException(result.Exception)!.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
            Assert.That(_h.Mock.Requests, Is.Empty);
        }

        [Test]
        public async Task 送ったあと切れたら再送しない()
        {
            var module = ActionModule("flow/Echo", Parameter("Note", DbParameterDirection.InputOutput));
            _h = await MockHarness.StartAsync(editDesign: d => ((IEditableModuleDesign)d.Modules).Add(module));
            _h.Mock.DisconnectAfterWrite(method: "POST");
            _h.Mock.ClearRequests();
            var data = new ModuleData { Name = module.Name };
            data.Fields["Note"] = new TextFieldData { Value = "x" };
            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = module.Name, CurrentEditingData = data } });

            Assert.That(results.Single().ExceptionMessage, Does.Contain("unknown"));
            Assert.That(FindSalesforceException(results.Single().Exception)!.Kind, Is.EqualTo(SalesforceErrorKind.WriteResultUnknown));
            Assert.That(ActionRequests, Has.Count.EqualTo(1));
        }

        // ---------------------------------------------------------------- 行の保存と一緒に動かす

        async Task<ModuleSubmitResult> AddAccountWithAsync(string name, ExecuteSqlWithStandardIO withStandardIO)
        {
            _h = await MockHarness.StartAsync(editDesign: d =>
            {
                var exec = Exec(name, ExecuteSqlTiming.Create);
                exec.WithStandardIO = withStandardIO;
                d.Modules.Find("Account")!.Fields.Add(exec);
            });
            _h.Mock.ClearRequests();
            var tempId = IdFieldData.NewId();
            var data = new ModuleData { Name = "Account" };
            data.Fields["Id"] = tempId;
            data.Fields["Name"] = new TextFieldData { Value = "フローと一緒に作る取引先" };
            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Account", Id = tempId.Value!, Add = new() { data }, CurrentEditingData = data } });
            return results.Single();
        }

        [Test]
        public async Task 行を書いた後にフローが失敗したら書いた行が結果に載る()
        {
            var result = await AddAccountWithAsync("flow/Fail", ExecuteSqlWithStandardIO.Before);

            Assert.That(result.ExceptionMessage, Does.Contain("FLOW_ELEMENT_ERROR"));
            //Salesforce への書き込みはトランザクションに入らない (作った取引先は残る)
            Assert.That(_h.Rows("Account"), Has.Count.EqualTo(8));
            var created = _h.Rows("Account").Last();
            Assert.That(created.Text("Name"), Is.EqualTo("フローと一緒に作る取引先"));
            Assert.That(result.UnrevertedRecords.Select(e => (e.ModuleName, (object?)e.Id, e.Kind)), Is.EqualTo(new[] { ("Account", created["Id"], ChangedRecordKind.Add) }));
            //行の作成の後にフローを 1 回
            Assert.That(_h.Mock.Requests.Where(e => e.Method == "POST" && !e.Path.EndsWith("/oauth2/token")).Select(e => e.Path.Contains("/sobjects/") ? "create" : e.Path.Contains("/actions/custom/flow/Fail") ? "flow" : e.Path),
                Is.EqualTo(new[] { "create", "flow" }));
        }

        [Test]
        public async Task 行を書く前にフローが失敗したら行は作らない()
        {
            var result = await AddAccountWithAsync("flow/Fail", ExecuteSqlWithStandardIO.After);

            Assert.That(result.ExceptionMessage, Does.Contain("FLOW_ELEMENT_ERROR"));
            Assert.That(_h.Rows("Account"), Has.Count.EqualTo(7));
            Assert.That(result.UnrevertedRecords, Is.Empty);
            Assert.That(_h.WriteRequests, Is.Empty);
            Assert.That(ActionRequests, Has.Count.EqualTo(1));
        }
    }
}
