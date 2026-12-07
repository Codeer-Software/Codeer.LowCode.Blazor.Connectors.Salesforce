using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>接続 (トークン・instance_url・401・再試行・送られなかった/結果不明・エラーの分類・応答の形) を偽の HTTP で確かめる。</summary>
    public class SalesforceConnectionTest
    {
        FakeSalesforce _fake = null!;
        List<TimeSpan> _delays = null!;

        [SetUp]
        public void SetUp()
        {
            _fake = new FakeSalesforce();
            _delays = new();
        }

        [TearDown]
        public void TearDown() => _fake.Dispose();

        SalesforceConnection Create(Action<SalesforceConnectionSettings>? edit = null) => TestConnections.Create(_fake, _delays, edit);

        static byte[] Json(string json) => Encoding.UTF8.GetBytes(json);

        static bool IsQuery(RecordedRequest e) => e.IsQuery;

        // ---------------------------------------------------------------- トークン

        [Test]
        public async Task トークンを取って_instance_url_へ送る()
        {
            var connection = Create();
            await connection.QueryAsync("SELECT Id FROM Account");
            await connection.QueryAsync("SELECT Id FROM Account");
            var token = _fake.Requests[0];
            Assert.That(token.IsToken, Is.True);
            Assert.That(token.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(token.Header("Content-Type"), Does.StartWith("application/x-www-form-urlencoded"));
            Assert.That(token.Body, Is.EqualTo("grant_type=client_credentials&client_id=test-client-id&client_secret=test-client-secret"));
            //トークンは 1 回だけ取る
            Assert.That(_fake.TokenCount, Is.EqualTo(1));
            var query = _fake.Queries[0];
            Assert.That(query.Url, Does.StartWith(FakeSalesforce.InstanceUrl + "/services/data/v68.0/query?q="));
            Assert.That(query.Header("Authorization"), Is.EqualTo("Bearer token-1"));
            Assert.That(query.Soql, Is.EqualTo("SELECT Id FROM Account"));
        }

        [TestCase("https://example2.my.salesforce.com")]
        [TestCase("https://example.my.salesforce.com:443")]
        [TestCase("https://na1.salesforce.com/")]
        [TestCase("https://example.my.salesforce.com/some/path")]
        public async Task 受け入れる_instance_url(string instanceUrl)
        {
            _fake.TokenInstanceUrl = instanceUrl;
            await Create().QueryAsync("SELECT Id FROM Account");
            var uri = new Uri(instanceUrl);
            Assert.That(new Uri(_fake.Queries.Single().Url).GetLeftPart(UriPartial.Authority), Is.EqualTo(uri.GetLeftPart(UriPartial.Authority)));
        }

        [TestCase("http://example.my.salesforce.com")]
        [TestCase("https://example.my.salesforce.com.attacker.example")]
        [TestCase("https://salesforce.com.example")]
        [TestCase("https://example.com")]
        [TestCase("https://user@example.my.salesforce.com")]
        [TestCase("not a url")]
        [TestCase("")]
        [TestCase(null)]
        public void 受け入れない_instance_url(string? instanceUrl)
        {
            _fake.TokenInstanceUrl = instanceUrl;
            var e = Assert.ThrowsAsync<SalesforceException>(() => Create().QueryAsync("SELECT Id FROM Account"));
            Assert.That(e!.Kind, Is.EqualTo(SalesforceErrorKind.Authentication));
            if (!string.IsNullOrEmpty(instanceUrl) && Uri.TryCreate(instanceUrl, UriKind.Absolute, out var uri)) Assert.That(e.Message, Does.Not.Contain(uri.Host));
            //トークンを使わない
            Assert.That(_fake.DataRequests, Is.Empty);
        }

        [Test]
        public void ローカルのモックは同じホストの_http_を受け入れる()
        {
            _fake.TokenInstanceUrl = "http://localhost:5000";
            var connection = Create(e => e.Url = "http://localhost:5000");
            Assert.DoesNotThrowAsync(() => connection.QueryAsync("SELECT Id FROM Account"));
            _fake.TokenInstanceUrl = "http://localhost:5001";
            Assert.ThrowsAsync<SalesforceException>(() => Create(e => e.Url = "http://localhost:5000").QueryAsync("SELECT Id FROM Account"));
        }

        [TestCase(HttpStatusCode.BadRequest, "{\"error\":\"invalid_client\",\"error_description\":\"invalid client credentials\"}", "invalid_client")]
        [TestCase(HttpStatusCode.OK, "{\"token_type\":\"Bearer\"}", "no access_token")]
        [TestCase(HttpStatusCode.OK, "<html>login</html>", "HTTP 200")]
        [TestCase(HttpStatusCode.InternalServerError, "", "HTTP 500")]
        public void トークンの失敗はステータスによらず_Authentication(HttpStatusCode status, string body, string message)
        {
            _fake.Override(e => e.IsToken, _ => FakeSalesforce.Status(status, body));
            var e = Assert.ThrowsAsync<SalesforceException>(() => Create().QueryAsync("SELECT Id FROM Account"));
            Assert.That(e!.Kind, Is.EqualTo(SalesforceErrorKind.Authentication));
            Assert.That(e.Message, Does.Contain(message).And.Not.Contain("test-client-secret"));
        }

        [Test]
        public void トークンの要求の通信の失敗はやり直して_ServiceUnavailable()
        {
            _fake.Throw(e => e.IsToken, () => new HttpRequestException("down"), times: 10);
            var e = Assert.ThrowsAsync<SalesforceException>(() => Create().QueryAsync("SELECT Id FROM Account"));
            Assert.That(e!.Kind, Is.EqualTo(SalesforceErrorKind.ServiceUnavailable));
            Assert.That(_fake.TokenCount, Is.EqualTo(4));
            Assert.That(_delays, Has.Count.EqualTo(3));
        }

        [Test]
        public async Task 期限切れの_401_はトークンを取り直して_1_回だけ送り直す()
        {
            var connection = Create();
            await connection.QueryAsync("SELECT Id FROM Account");
            _fake.Override(IsQuery, _ => FakeSalesforce.Error(HttpStatusCode.Unauthorized, "INVALID_SESSION_ID", "Session expired or invalid"));
            await connection.QueryAsync("SELECT Id FROM Account");
            Assert.That(_fake.TokenCount, Is.EqualTo(2));
            Assert.That(_fake.Queries.Last().Header("Authorization"), Is.EqualTo("Bearer token-2"));
            Assert.That(_delays, Is.Empty);
        }

        [Test]
        public async Task 書き込みでも_401_は送り直す()
        {
            var connection = Create();
            _fake.Override(e => e.Method == HttpMethod.Post && e.Path.Contains("/sobjects/"), _ => FakeSalesforce.Error(HttpStatusCode.Unauthorized, "INVALID_SESSION_ID", "Session expired"));
            var id = await connection.CreateAsync("Account", Json("{\"Name\":\"x\"}"));
            Assert.That(id, Is.EqualTo(_fake.CreatedId));
            Assert.That(_fake.WriteRequests, Has.Count.EqualTo(2));
        }

        [Test]
        public void 取り直しても_401_なら_Authentication()
        {
            _fake.Override(IsQuery, _ => FakeSalesforce.Error(HttpStatusCode.Unauthorized, "INVALID_SESSION_ID", "Session expired"), times: 5);
            var e = Assert.ThrowsAsync<SalesforceException>(() => Create().QueryAsync("SELECT Id FROM Account"));
            Assert.That(e!.Kind, Is.EqualTo(SalesforceErrorKind.Authentication));
            Assert.That(_fake.Queries, Has.Count.EqualTo(2));
            Assert.That(_fake.TokenCount, Is.EqualTo(2));
        }

        [Test]
        public async Task トークンの取得は直列()
        {
            var connection = Create();
            await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => connection.QueryAsync("SELECT Id FROM Account")));
            Assert.That(_fake.TokenCount, Is.EqualTo(1));
        }

        // ---------------------------------------------------------------- 再試行

        [TestCase(HttpStatusCode.TooManyRequests)]
        [TestCase(HttpStatusCode.InternalServerError)]
        [TestCase(HttpStatusCode.BadGateway)]
        [TestCase(HttpStatusCode.ServiceUnavailable)]
        [TestCase(HttpStatusCode.GatewayTimeout)]
        public async Task 読み出しは一時的な失敗を_3_回までやり直す(HttpStatusCode status)
        {
            _fake.Override(IsQuery, _ => FakeSalesforce.Status(status, "[]"), times: 3);
            await Create().QueryAsync("SELECT Id FROM Account");
            Assert.That(_fake.Queries, Has.Count.EqualTo(4));
            Assert.That(_delays, Has.Count.EqualTo(3));
            Assert.That(_delays.Select(e => (int)e.TotalSeconds), Is.EqualTo(new[] { 1, 2, 4 }));

            _fake.Override(IsQuery, _ => FakeSalesforce.Status(status, "[]"), times: 4);
            var e = Assert.ThrowsAsync<SalesforceException>(() => Create().QueryAsync("SELECT Id FROM Account"));
            Assert.That(e!.Kind, Is.EqualTo(SalesforceErrorKind.ServiceUnavailable));
        }

        [Test]
        public async Task Retry_After_に従う_上限は_60_秒()
        {
            _fake.Override(IsQuery, _ =>
            {
                var r = FakeSalesforce.Status(HttpStatusCode.ServiceUnavailable, "[]");
                r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
                return r;
            });
            _fake.Override(IsQuery, _ =>
            {
                var r = FakeSalesforce.Status(HttpStatusCode.ServiceUnavailable, "[]");
                r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(3600));
                return r;
            });
            await Create().QueryAsync("SELECT Id FROM Account");
            Assert.That(_delays[0], Is.EqualTo(TimeSpan.FromSeconds(7)));
            Assert.That(_delays[1], Is.LessThan(TimeSpan.FromSeconds(60)));
        }

        [Test]
        public async Task 読み出しの通信の失敗はやり直す()
        {
            _fake.Throw(IsQuery, () => new HttpRequestException("reset"), times: 2);
            await Create().QueryAsync("SELECT Id FROM Account");
            Assert.That(_fake.Queries, Has.Count.EqualTo(3));
        }

        [Test]
        public void 要求の上限超えは再試行しない()
        {
            _fake.Override(IsQuery, _ => FakeSalesforce.Error(HttpStatusCode.Forbidden, "REQUEST_LIMIT_EXCEEDED", "TotalRequests Limit exceeded."), times: 5);
            var e = Assert.ThrowsAsync<SalesforceException>(() => Create().QueryAsync("SELECT Id FROM Account"));
            Assert.That(e!.Kind, Is.EqualTo(SalesforceErrorKind.LimitExceeded));
            Assert.That(_fake.Queries, Has.Count.EqualTo(1));
        }

        [Test]
        public void リダイレクトには従わない()
        {
            _fake.Override(IsQuery, _ =>
            {
                var r = FakeSalesforce.Status(HttpStatusCode.Found);
                r.Headers.Location = new Uri("https://other.example/");
                return r;
            });
            var e = Assert.ThrowsAsync<SalesforceException>(() => Create().QueryAsync("SELECT Id FROM Account"));
            Assert.That(e!.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
            Assert.That(_fake.Queries, Has.Count.EqualTo(1));

            _fake.Override(e => e.Method == HttpMethod.Patch, _ => FakeSalesforce.Status(HttpStatusCode.MovedPermanently));
            var write = Assert.ThrowsAsync<SalesforceException>(() => Create().UpdateAsync("Account", "001000000000001AAA", Json("{}"), null));
            Assert.That(write!.Kind, Is.EqualTo(SalesforceErrorKind.WriteResultUnknown));
        }

        // ---------------------------------------------------------------- 書き込み: 送られなかった・結果不明

        static HttpRequestException NotConnected() => new(HttpRequestError.ConnectionError, "refused", new SocketException((int)SocketError.ConnectionRefused));

        [Test]
        public void つながる前の失敗は送られていないので結果不明にしない()
        {
            _fake.Throw(e => e.IsWrite, NotConnected);
            var e = Assert.ThrowsAsync<SalesforceException>(() => Create().CreateAsync("Account", Json("{}")));
            Assert.That(e!.Kind, Is.EqualTo(SalesforceErrorKind.ServiceUnavailable));
            Assert.That(e.Message, Does.Contain("nothing was sent"));
            Assert.That(_fake.WriteRequests, Has.Count.EqualTo(1));
        }

        [Test]
        public void 送った後の通信の失敗は結果不明で送り直さない()
        {
            _fake.Throw(e => e.IsWrite, () => new HttpRequestException(HttpRequestError.ResponseEnded, "reset"), times: 5);
            Assert.That(Assert.ThrowsAsync<SalesforceException>(() => Create().CreateAsync("Account", Json("{}")))!.Kind, Is.EqualTo(SalesforceErrorKind.WriteResultUnknown));
            Assert.That(Assert.ThrowsAsync<SalesforceException>(() => Create().UpdateAsync("Account", "001000000000001AAA", Json("{}"), null))!.Kind, Is.EqualTo(SalesforceErrorKind.WriteResultUnknown));
            Assert.That(_fake.WriteRequests, Has.Count.EqualTo(2));
        }

        [Test]
        public void 本文の無い削除はつながる前の失敗でも結果不明()
        {
            //.NET が切断のあと自動で送り直すことがあり、その接続の失敗と見分けられない
            _fake.Throw(e => e.Method == HttpMethod.Delete, NotConnected);
            var e = Assert.ThrowsAsync<SalesforceException>(() => Create().DeleteAsync("Account", "001000000000001AAA"));
            Assert.That(e!.Kind, Is.EqualTo(SalesforceErrorKind.WriteResultUnknown));
        }

        [Test]
        public void 書き込みの_5xx_は結果不明でロック待ちだけは実行されていない()
        {
            _fake.Override(e => e.IsWrite, _ => FakeSalesforce.Error(HttpStatusCode.InternalServerError, "UNKNOWN_EXCEPTION", "An unexpected error occurred."));
            var e = Assert.ThrowsAsync<SalesforceException>(() => Create().UpdateAsync("Account", "001000000000001AAA", Json("{}"), null));
            Assert.That(e!.Kind, Is.EqualTo(SalesforceErrorKind.WriteResultUnknown));
            Assert.That(_fake.WriteRequests, Has.Count.EqualTo(1));

            _fake.Override(e => e.IsWrite, _ => FakeSalesforce.Error(HttpStatusCode.ServiceUnavailable, "UNABLE_TO_LOCK_ROW", "unable to obtain exclusive access to this record"));
            var locked = Assert.ThrowsAsync<SalesforceException>(() => Create().UpdateAsync("Account", "001000000000001AAA", Json("{}"), null));
            Assert.That(locked!.Kind, Is.EqualTo(SalesforceErrorKind.ServiceUnavailable));
        }

        [TestCase(HttpStatusCode.OK, "{\"id\":\"001000000000009AAA\",\"success\":true}")]
        [TestCase(HttpStatusCode.Created, "not json")]
        [TestCase(HttpStatusCode.Created, "{\"success\":true}")]
        [TestCase(HttpStatusCode.Created, "{\"id\":\"001000000000009AAA\",\"success\":false}")]
        public void 作成の想定外の成功は結果不明(HttpStatusCode status, string body)
        {
            _fake.Override(e => e.IsWrite, _ => FakeSalesforce.Status(status, body));
            var e = Assert.ThrowsAsync<SalesforceException>(() => Create().CreateAsync("Account", Json("{}")));
            Assert.That(e!.Kind, Is.EqualTo(SalesforceErrorKind.WriteResultUnknown));
        }

        [Test]
        public async Task 更新と削除の結果()
        {
            var connection = Create();
            Assert.That(await connection.UpdateAsync("Account", "001000000000001AAA", Json("{\"Name\":\"x\"}"), new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)), Is.True);
            Assert.That(_fake.WriteRequests.Last().Header("If-Unmodified-Since"), Is.EqualTo("Fri, 02 Jan 2026 03:04:05 GMT"));
            Assert.That(_fake.WriteRequests.Last().Path, Is.EqualTo(FakeSalesforce.DataPath + "/sobjects/Account/001000000000001AAA"));
            _fake.Override(e => e.IsWrite, _ => FakeSalesforce.Status(HttpStatusCode.PreconditionFailed, "[{\"errorCode\":\"PRECONDITION_FAILED\",\"message\":\"modified\"}]"));
            Assert.That(await connection.UpdateAsync("Account", "001000000000001AAA", Json("{}"), DateTimeOffset.UtcNow), Is.False);
            _fake.Override(e => e.IsWrite, _ => FakeSalesforce.Error(HttpStatusCode.NotFound, "NOT_FOUND", "not found"));
            Assert.That(await connection.UpdateAsync("Account", "001000000000001AAA", Json("{}"), null), Is.False);
            Assert.That(await connection.DeleteAsync("Account", "001000000000001AAA"), Is.True);
            //削除済みの行 (404) の更新・削除も「行が無い」
            _fake.Override(e => e.IsWrite, _ => FakeSalesforce.Error(HttpStatusCode.NotFound, "ENTITY_IS_DELETED", "entity is deleted"), times: 2);
            Assert.That(await connection.DeleteAsync("Account", "001000000000001AAA"), Is.False);
            Assert.That(await connection.UpdateAsync("Account", "001000000000001AAA", Json("{}"), null), Is.False);
        }

        //「行が無い」として握るのは 404 だけ。ほかのステータスの NOT_FOUND / ENTITY_IS_DELETED は別の原因 (参照先が削除済みなど) かもしれないので、例外で Salesforce の文言を出す
        [TestCase(HttpStatusCode.BadRequest, "ENTITY_IS_DELETED")]
        [TestCase(HttpStatusCode.BadRequest, "NOT_FOUND")]
        [TestCase(HttpStatusCode.Forbidden, "ENTITY_IS_DELETED")]
        public void 更新と削除は_404_以外の_NOT_FOUND_と_ENTITY_IS_DELETED_を握らない(HttpStatusCode status, string code)
        {
            var connection = Create();
            _fake.Override(e => e.IsWrite, _ => FakeSalesforce.Error(status, code, "the related record is deleted"), times: 2);
            var update = Assert.ThrowsAsync<SalesforceException>(() => connection.UpdateAsync("Account", "001000000000001AAA", Json("{\"Name\":\"x\"}"), null));
            Assert.That(update!.ErrorCode, Is.EqualTo(code));
            Assert.That(update.StatusCode, Is.EqualTo(status));
            Assert.That(update.Message, Does.Contain("the related record is deleted"));
            var delete = Assert.ThrowsAsync<SalesforceException>(() => connection.DeleteAsync("Account", "001000000000001AAA"));
            Assert.That(delete!.ErrorCode, Is.EqualTo(code));
            Assert.That(delete.Message, Does.Contain("the related record is deleted"));
        }

        // ---------------------------------------------------------------- エラーの分類

        [TestCase(HttpStatusCode.BadRequest, "MALFORMED_QUERY", SalesforceErrorKind.InvalidRequest)]
        [TestCase(HttpStatusCode.BadRequest, "SOME_NEW_CODE", SalesforceErrorKind.InvalidRequest)]
        [TestCase(HttpStatusCode.BadRequest, "NOT_FOUND", SalesforceErrorKind.NotFound)]
        [TestCase(HttpStatusCode.BadRequest, "ENTITY_IS_DELETED", SalesforceErrorKind.NotFound)]
        [TestCase(HttpStatusCode.BadRequest, "UNABLE_TO_LOCK_ROW", SalesforceErrorKind.ServiceUnavailable)]
        [TestCase(HttpStatusCode.Unauthorized, "INVALID_SESSION_ID", SalesforceErrorKind.Authentication)]
        [TestCase(HttpStatusCode.Forbidden, "REQUEST_LIMIT_EXCEEDED", SalesforceErrorKind.LimitExceeded)]
        [TestCase(HttpStatusCode.Forbidden, "INSUFFICIENT_ACCESS_OR_READONLY", SalesforceErrorKind.Authentication)]
        [TestCase(HttpStatusCode.Forbidden, "API_DISABLED_FOR_ORG", SalesforceErrorKind.Authentication)]
        [TestCase(HttpStatusCode.NotFound, "", SalesforceErrorKind.NotFound)]
        [TestCase(HttpStatusCode.RequestUriTooLong, "", SalesforceErrorKind.InvalidRequest)]
        [TestCase(HttpStatusCode.RequestHeaderFieldsTooLarge, "", SalesforceErrorKind.InvalidRequest)]
        [TestCase(HttpStatusCode.Conflict, "", SalesforceErrorKind.InvalidRequest)]
        [TestCase(HttpStatusCode.NotImplemented, "", SalesforceErrorKind.ServiceUnavailable)]
        public void エラーの分類(HttpStatusCode status, string code, SalesforceErrorKind kind)
        {
            _fake.Override(IsQuery, _ => code.Length == 0 ? FakeSalesforce.Status(status, "<html>error</html>", "text/html") : FakeSalesforce.Error(status, code, "message of " + code), times: 10);
            var e = Assert.ThrowsAsync<SalesforceException>(() => Create().QueryAsync("SELECT Id FROM Account"));
            Assert.That(e!.Kind, Is.EqualTo(kind));
            Assert.That(e.ErrorCode, Is.EqualTo(code));
            Assert.That(e.StatusCode, Is.EqualTo(status));
        }

        [Test]
        public void エラーの文言は全部の要素と項目名()
        {
            var body = new JsonArray
            {
                new JsonObject { ["message"] = "Required fields are missing", ["errorCode"] = "REQUIRED_FIELD_MISSING", ["fields"] = new JsonArray("Name", "CloseDate") },
                new JsonObject { ["message"] = "second", ["errorCode"] = "OTHER" },
            }.ToJsonString();
            _fake.Override(e => e.IsWrite, _ => FakeSalesforce.Status(HttpStatusCode.BadRequest, body));
            var e = Assert.ThrowsAsync<SalesforceException>(() => Create().CreateAsync("Account", Json("{}")));
            Assert.That(e!.ErrorCode, Is.EqualTo("REQUIRED_FIELD_MISSING"));
            Assert.That(e.Message, Does.Contain("Required fields are missing (fields: Name, CloseDate)").And.Contain("second"));
            Assert.That(e.Message, Does.Not.Contain("token-"));
        }

        // ---------------------------------------------------------------- 照会の応答の形

        [Test]
        public async Task 照会の応答の形()
        {
            var connection = Create();
            _fake.Override(IsQuery, _ => FakeSalesforce.Raw("{\"totalSize\":3,\"done\":true,\"records\":null}"));
            var page = await connection.QueryAsync("SELECT COUNT() FROM Account");
            Assert.That(page.Records, Is.Empty);
            Assert.That(page.TotalSize, Is.EqualTo(3));
            Assert.That(page.Done, Is.True);

            _fake.Override(IsQuery, _ => FakeSalesforce.Raw("{\"totalSize\":0,\"done\":true}"));
            Assert.That((await connection.QueryAsync("SELECT COUNT() FROM Account")).Records, Is.Empty);

            //done が優先 (行数の少ないページを最後と見なさない)
            _fake.Override(IsQuery, _ => FakeSalesforce.QueryResult(new[] { new JsonObject { ["Id"] = "a" } }, done: false, next: FakeSalesforce.DataPath + "/query/01gxx-2000"));
            page = await connection.QueryAsync("SELECT Id FROM Account");
            Assert.That(page.Done, Is.False);
            Assert.That(page.NextRecordsUrl, Is.EqualTo(FakeSalesforce.DataPath + "/query/01gxx-2000"));
            _fake.Override(_ => true, _ => FakeSalesforce.QueryResult(new[] { new JsonObject { ["Id"] = "b" } }, done: true, next: "/ignored"));
            page = await connection.QueryMoreAsync(page.NextRecordsUrl!);
            Assert.That(page.Done, Is.True);
            Assert.That(page.NextRecordsUrl, Is.Null);
            Assert.That(_fake.DataRequests.Last().Path, Is.EqualTo(FakeSalesforce.DataPath + "/query/01gxx-2000"));

            //続きが無いのに done = false
            _fake.Override(IsQuery, _ => FakeSalesforce.Raw("{\"totalSize\":1,\"done\":false,\"records\":[]}"));
            Assert.ThrowsAsync<SalesforceException>(() => connection.QueryAsync("SELECT Id FROM Account"));
            //JSON でない
            _fake.Override(IsQuery, _ => FakeSalesforce.Status(HttpStatusCode.OK, "<html></html>", "text/html"));
            Assert.ThrowsAsync<SalesforceException>(() => connection.QueryAsync("SELECT Id FROM Account"));
        }

        [TestCase("https://other.example/services/data/v68.0/query/01g-2000")]
        [TestCase("/services/data/v62.0/query/01g-2000")]
        [TestCase("/services/data/v68.0/sobjects/Account")]
        [TestCase("/services/data/v68.0/query/../sobjects")]
        [TestCase("/services/data/v68.0/query/01g?x=1")]
        [TestCase("/services/data/v68.0/query/")]
        public void 続きのパスは照会の下だけたどる(string next)
        {
            var e = Assert.ThrowsAsync<SalesforceException>(() => Create().QueryMoreAsync(next));
            Assert.That(e, Is.Not.Null);
            Assert.That(_fake.Requests, Is.Empty);
        }

        [Test]
        public void 長すぎる_URL_は送らない()
        {
            var e = Assert.ThrowsAsync<SalesforceException>(() => Create().QueryAsync("SELECT Id FROM Account WHERE Name IN ('" + new string('あ', 30000) + "')"));
            Assert.That(e!.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
            Assert.That(_fake.Queries, Is.Empty);
        }
    }
}
