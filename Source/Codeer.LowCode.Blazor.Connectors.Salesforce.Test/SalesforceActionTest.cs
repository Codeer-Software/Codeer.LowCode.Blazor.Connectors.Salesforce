using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using System.Net;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>
    /// ストアドプロシージャ (ExecuteSqlField) をフロー・呼び出し可能 Apex として実行する。
    /// SalesforceConnector.CallProcedureAsync (名前で呼ぶ処理) を偽の HTTP 相手に直接呼ぶ。本体の ExecuteSqlField から呼ばれる経路は MockActionTest。
    /// </summary>
    public class SalesforceActionTest
    {
        FakeSalesforce _fake = null!;
        SalesforceConnector _connector = null!;

        [SetUp]
        public void SetUp()
        {
            _fake = new FakeSalesforce();
            _connector = TestConnections.CreateConnector(_fake);
        }

        [TearDown]
        public void TearDown() => _fake.Dispose();

        static bool IsAction(RecordedRequest e) => e.Path.Contains("/actions/custom/");

        List<RecordedRequest> Actions => _fake.Requests.Where(IsAction).ToList();

        //アクションの結果の配列 (要素 1 つ)
        static HttpResponseMessage Result(HttpStatusCode status, bool isSuccess, JsonObject? outputValues, params (string Code, string Message)[] errors)
        {
            JsonNode? errorArray = null;
            if (errors.Length != 0)
            {
                var array = new JsonArray();
                foreach (var (code, message) in errors) array.Add(new JsonObject { ["statusCode"] = code, ["message"] = message, ["fields"] = new JsonArray() });
                errorArray = array;
            }
            var result = new JsonObject
            {
                ["actionName"] = "A",
                ["errors"] = errorArray,
                ["invocationId"] = null,
                ["isSuccess"] = isSuccess,
                ["outcome"] = null,
                ["outputValues"] = outputValues,
                ["sortOrder"] = -1,
                ["version"] = 1,
            };
            return FakeSalesforce.Status(status, new JsonArray { result }.ToJsonString());
        }

        static HttpResponseMessage Success(JsonObject? outputValues) => Result(HttpStatusCode.OK, true, outputValues);

        static ConnectorProcedureCall Call(string name, IEnumerable<(string Name, object? Value)>? arguments = null, params string[] outputNames)
            => new()
            {
                Name = name,
                Arguments = arguments?.Select(e => new ConnectorProcedureArgument { Name = e.Name, Value = e.Value }).ToList() ?? new(),
                OutputNames = outputNames.ToList(),
            };

        Task<ConnectorProcedureResult> CallAsync(ConnectorProcedureCall call) => _connector.CallProcedureAsync(call);

        // ---------------------------------------------------------------- 要求

        [Test]
        public async Task フローは名前と入力を送り出力を返す()
        {
            _fake.Override(IsAction, _ => Success(new JsonObject { ["CaseId"] = "500000000000001AAA", ["Status"] = "Escalated", ["Flow__InterviewGuid"] = "g" }));
            var result = await CallAsync(Call("flow/Escalate_to_Case", new (string, object?)[] { ("CommentCount", 6m), ("FeedItemId", "0D5000000000001AAA") }, "CaseId", "Status", "Missing"));

            var request = Actions.Single();
            Assert.That(request.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(request.Path, Is.EqualTo(FakeSalesforce.DataPath + "/actions/custom/flow/Escalate_to_Case"));
            Assert.That(request.Url, Does.StartWith(FakeSalesforce.InstanceUrl + "/"));
            Assert.That(request.Header("Content-Type"), Does.StartWith("application/json"));
            Assert.That(request.Header("Authorization"), Is.EqualTo("Bearer token-1"));
            Assert.That(request.Body, Is.EqualTo("""{"inputs":[{"CommentCount":6,"FeedItemId":"0D5000000000001AAA"}]}"""));
            Assert.That(result.OutputValues, Is.EqualTo(new object?[] { "500000000000001AAA", "Escalated", null }));
            //output が無ければ戻り値は null
            Assert.That(result.ReturnValue, Is.Null);
        }

        [Test]
        public async Task Apexはクラス名で送りoutputを戻り値にする()
        {
            _fake.Override(IsAction, _ => Success(new JsonObject { ["output"] = "done" }));
            var result = await CallAsync(Call("apex/ns__Close_Action", new (string, object?)[] { ("recordId", "001000000000001AAA") }, "output"));

            Assert.That(Actions.Single().Path, Is.EqualTo(FakeSalesforce.DataPath + "/actions/custom/apex/ns__Close_Action"));
            Assert.That(Actions.Single().Body, Is.EqualTo("""{"inputs":[{"recordId":"001000000000001AAA"}]}"""));
            Assert.That(result.ReturnValue, Is.EqualTo("done"));
            Assert.That(result.OutputValues, Is.EqualTo(new object?[] { "done" }));
        }

        [Test]
        public async Task 引数なしでも空の入力を1つ送る()
        {
            _fake.Override(IsAction, _ => Success(new JsonObject()));
            var result = await CallAsync(Call("flow/Ping"));
            Assert.That(Actions.Single().Body, Is.EqualTo("""{"inputs":[{}]}"""));
            Assert.That(result.ReturnValue, Is.Null);
            Assert.That(result.OutputValues, Is.Empty);
        }

        [Test]
        public async Task 引数の値は書き込みと同じ書き方()
        {
            _fake.Override(IsAction, _ => Success(new JsonObject()));
            await CallAsync(Call("flow/Types", new (string, object?)[]
            {
                ("flag", true),
                ("off", false),
                ("date", new DateOnly(2026, 1, 2)),
                ("at", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Unspecified)),
                ("utc", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)),
                ("offset", new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.FromHours(9))),
                ("time", new TimeOnly(3, 4, 5)),
                ("n", 12.50m),
                ("i", 3),
                ("none", null),
                ("empty", ""),
                ("text", "日本語 \"x\""),
            }));

            var input = JsonNode.Parse(Actions.Single().Body)!["inputs"]!.AsArray().Single()!.AsObject();
            Assert.That(input.Select(e => e.Key), Is.EqualTo(new[] { "flag", "off", "date", "at", "utc", "offset", "time", "n", "i", "none", "empty", "text" }));
            Assert.That(input["flag"]!.GetValue<bool>(), Is.True);
            Assert.That(input["off"]!.GetValue<bool>(), Is.False);
            Assert.That(input["date"]!.GetValue<string>(), Is.EqualTo("2026-01-02"));
            //日時は UTC (Unspecified は UTC の時刻として扱う = 本体の約束)
            Assert.That(input["at"]!.GetValue<string>(), Is.EqualTo("2026-01-02T03:04:05.000Z"));
            Assert.That(input["utc"]!.GetValue<string>(), Is.EqualTo("2026-01-02T03:04:05.000Z"));
            Assert.That(input["offset"]!.GetValue<string>(), Is.EqualTo("2026-01-02T03:00:00.000Z"));
            Assert.That(input["time"]!.GetValue<string>(), Is.EqualTo("03:04:05.000Z"));
            //数は数 (末尾の 0 は落とす)
            Assert.That(input["n"]!.ToJsonString(), Is.EqualTo("12.5"));
            Assert.That(input["i"]!.ToJsonString(), Is.EqualTo("3"));
            //空 (null・長さ 0 の文字) は null
            Assert.That(input["none"], Is.Null);
            Assert.That(input["empty"], Is.Null);
            Assert.That(input["text"]!.GetValue<string>(), Is.EqualTo("日本語 \"x\""));
        }

        [TestCase("Escalate_to_Case")]
        [TestCase("flow/")]
        [TestCase("flow/a-b")]
        [TestCase("flow/a/b")]
        [TestCase("flow/a.b")]
        [TestCase("flow/a b")]
        [TestCase("flow/名前")]
        [TestCase("flow/A\n")]
        [TestCase("Flow/A")]
        [TestCase("APEX/A")]
        [TestCase("/flow/A")]
        [TestCase("apexrest/A")]
        [TestCase("sobjects/Account")]
        [TestCase("")]
        public void 名前の形が違えば送らずに断る(string name)
        {
            var e = Assert.ThrowsAsync<SalesforceException>(() => CallAsync(Call(name)))!;
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
            Assert.That(e.Message, Does.Contain("flow/").And.Contain("apex/"));
            //トークンも取りに行かない
            Assert.That(_fake.Requests, Is.Empty);
        }

        // ---------------------------------------------------------------- 応答

        [Test]
        public async Task 出力の値はJSONの型のまま()
        {
            _fake.Override(IsAction, _ => FakeSalesforce.Status(HttpStatusCode.OK,
                """[{"actionName":"A","errors":null,"isSuccess":true,"outputValues":{"s":"a","i":42,"d":1.50,"e":1e3,"big":12345678901234567890,"t":true,"f":false,"n":null,"o":{"a":1},"arr":[1,"x"]}}]"""));
            var result = await CallAsync(Call("flow/Values", null, "s", "i", "d", "e", "big", "t", "f", "n", "o", "arr"));

            var values = result.OutputValues;
            Assert.That(values[0], Is.TypeOf<string>().And.EqualTo("a"));
            Assert.That(values[1], Is.TypeOf<long>().And.EqualTo(42L));
            Assert.That(values[2], Is.TypeOf<decimal>().And.EqualTo(1.5m));
            Assert.That(values[3], Is.TypeOf<decimal>().And.EqualTo(1000m));
            Assert.That(values[4], Is.TypeOf<decimal>().And.EqualTo(12345678901234567890m));
            Assert.That(values[5], Is.TypeOf<bool>().And.EqualTo(true));
            Assert.That(values[6], Is.TypeOf<bool>().And.EqualTo(false));
            Assert.That(values[7], Is.Null);
            Assert.That(values[8], Is.EqualTo("""{"a":1}"""));
            Assert.That(values[9], Is.EqualTo("""[1,"x"]"""));
        }

        [Test]
        public async Task outputValuesがnullなら出力も戻り値もnull()
        {
            _fake.Override(IsAction, _ => Success(null));
            var result = await CallAsync(Call("apex/A", null, "output", "x"));
            Assert.That(result.ReturnValue, Is.Null);
            Assert.That(result.OutputValues, Is.EqualTo(new object?[] { null, null }));
        }

        [Test]
        public void isSuccessがfalseの400は失敗()
        {
            _fake.Override(IsAction, _ => Result(HttpStatusCode.BadRequest, false, null,
                ("FLOW_ELEMENT_ERROR", "An error occurred at element MyDecision (Decision)."), ("OTHER_ERROR", "second")));
            var e = Assert.ThrowsAsync<SalesforceException>(() => CallAsync(Call("flow/Fails")))!;
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
            Assert.That(e.ErrorCode, Is.EqualTo("FLOW_ELEMENT_ERROR"));
            Assert.That(e.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(e.Message, Does.Contain("flow/Fails").And.Contain("An error occurred at element MyDecision (Decision). / second").And.Contain("(error FLOW_ELEMENT_ERROR)"));
            //送り直さない
            Assert.That(Actions, Has.Count.EqualTo(1));
        }

        [Test]
        public void 状態が200でもisSuccessがfalseなら失敗()
        {
            _fake.Override(IsAction, _ => Result(HttpStatusCode.OK, false, new JsonObject { ["output"] = "x" }, ("FLOW_ELEMENT_ERROR", "failed")));
            var e = Assert.ThrowsAsync<SalesforceException>(() => CallAsync(Call("flow/Fails")))!;
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
            Assert.That(e.ErrorCode, Is.EqualTo("FLOW_ELEMENT_ERROR"));
            Assert.That(e.Message, Does.Contain("failed"));
        }

        [Test]
        public void errorsの無い失敗は状態を伝える()
        {
            _fake.Override(IsAction, _ => Result(HttpStatusCode.BadRequest, false, null));
            var e = Assert.ThrowsAsync<SalesforceException>(() => CallAsync(Call("flow/Fails")))!;
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
            Assert.That(e.ErrorCode, Is.Empty);
            Assert.That(e.Message, Does.Contain("flow/Fails").And.Contain("HTTP 400"));
        }

        [Test]
        public void isSuccessがtrueでも400なら失敗()
        {
            _fake.Override(IsAction, _ => Result(HttpStatusCode.BadRequest, true, new JsonObject { ["output"] = "x" }));
            var e = Assert.ThrowsAsync<SalesforceException>(() => CallAsync(Call("apex/A")))!;
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
        }

        [TestCase("JSON_PARSER_ERROR")]
        [TestCase("NOT_FOUND")]
        [TestCase("UNABLE_TO_LOCK_ROW")]
        public void エラーの封筒の400はエラーコードによらずInvalidRequest(string code)
        {
            _fake.Override(IsAction, _ => FakeSalesforce.Error(HttpStatusCode.BadRequest, code, "Cannot deserialize the inputs"));
            var e = Assert.ThrowsAsync<SalesforceException>(() => CallAsync(Call("flow/A")))!;
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
            Assert.That(e.ErrorCode, Is.EqualTo(code));
            Assert.That(e.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(e.Message, Does.Contain("Cannot deserialize the inputs"));
            Assert.That(Actions, Has.Count.EqualTo(1));
        }

        [Test]
        public void 無いフローは404でNotFound()
        {
            //偽物の既定は 404 NOT_FOUND
            var e = Assert.ThrowsAsync<SalesforceException>(() => CallAsync(Call("flow/None")))!;
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.NotFound));
            Assert.That(e.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(e.ErrorCode, Is.EqualTo("NOT_FOUND"));
            Assert.That(Actions, Has.Count.EqualTo(1));
        }

        [Test]
        public void 送ったあとの失敗は再送せず結果不明()
        {
            _fake.Throw(IsAction, () => new HttpRequestException("reset"));
            var e = Assert.ThrowsAsync<SalesforceException>(() => CallAsync(Call("flow/A")))!;
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.WriteResultUnknown));
            Assert.That(Actions, Has.Count.EqualTo(1));

            _fake.Override(IsAction, _ => FakeSalesforce.Error(HttpStatusCode.ServiceUnavailable, "SERVER_UNAVAILABLE", "busy"));
            e = Assert.ThrowsAsync<SalesforceException>(() => CallAsync(Call("flow/A")))!;
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.WriteResultUnknown));
            Assert.That(Actions, Has.Count.EqualTo(2));
        }

        [TestCase(HttpStatusCode.OK, "{}")]
        [TestCase(HttpStatusCode.OK, "[]")]
        [TestCase(HttpStatusCode.OK, """[{"outputValues":{}}]""")]
        [TestCase(HttpStatusCode.OK, """[{"isSuccess":"true"}]""")]
        [TestCase(HttpStatusCode.OK, "not json")]
        [TestCase(HttpStatusCode.OK, "")]
        [TestCase(HttpStatusCode.Created, """[{"isSuccess":true,"outputValues":{}}]""")]
        public void 結果を読めなければ結果不明(HttpStatusCode status, string body)
        {
            _fake.Override(IsAction, _ => FakeSalesforce.Status(status, body));
            var e = Assert.ThrowsAsync<SalesforceException>(() => CallAsync(Call("flow/A")))!;
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.WriteResultUnknown));
            Assert.That(Actions, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task トークンが切れていたら取り直して1回だけ送る()
        {
            _fake.Override(IsAction, _ => FakeSalesforce.Error(HttpStatusCode.Unauthorized, "INVALID_SESSION_ID", "Session expired or invalid"));
            _fake.Override(IsAction, _ => Success(new JsonObject { ["output"] = 1 }));
            var result = await CallAsync(Call("apex/A"));
            Assert.That(result.ReturnValue, Is.EqualTo(1L));
            Assert.That(Actions.Select(e => e.Header("Authorization")), Is.EqualTo(new[] { "Bearer token-1", "Bearer token-2" }));
        }
    }
}
