using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness
{
    /// <summary>記録した 1 つの要求。</summary>
    public class RecordedRequest
    {
        public HttpMethod Method { get; init; } = HttpMethod.Get;
        /// <summary>送った URL (エンコードされたまま)。</summary>
        public string Url { get; init; } = string.Empty;
        /// <summary>デコードしたパス。</summary>
        public string Path { get; init; } = string.Empty;
        public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string Body { get; init; } = string.Empty;

        public bool IsToken => Path == "/services/oauth2/token";
        public bool IsQuery => Path.EndsWith("/query", StringComparison.Ordinal);
        public bool IsWrite => Method != HttpMethod.Get && !IsToken && !Path.EndsWith("/composite/batch", StringComparison.Ordinal);

        /// <summary>照会の SOQL (デコード済み)。照会でなければ null。</summary>
        public string? Soql => IsQuery ? Query("q") : null;

        public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
        public JsonNode? Json => string.IsNullOrEmpty(Body) ? null : JsonNode.Parse(Body);

        /// <summary>クエリの値 (デコード済み)。無ければ null。</summary>
        public string? Query(string name)
        {
            var query = new Uri(Url).Query.TrimStart('?');
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                if (Uri.UnescapeDataString(kv[0]) == name) return Uri.UnescapeDataString((kv.Length == 2 ? kv[1] : string.Empty).Replace('+', ' '));
            }
            return null;
        }

        public override string ToString() => $"{Method} {Path} {Soql}";
    }

    /// <summary>
    /// Salesforce の REST API の偽物 (HttpMessageHandler)。要求を記録し、トークン・照会・書き込みに決まった応答を返す。
    /// 照会は条件で絞らない (Rows を返すだけ)。違う応答は <see cref="Override"/> で仕込む。
    /// </summary>
    public class FakeSalesforce : HttpMessageHandler
    {
        public const string Url = "https://example.my.salesforce.com";
        public const string InstanceUrl = "https://example.my.salesforce.com";
        public const string DataPath = "/services/data/v68.0";

        readonly object _lock = new();
        readonly List<(Func<RecordedRequest, bool> Match, Func<RecordedRequest, HttpResponseMessage> Respond, int Remaining)> _overrides = new();
        int _tokens;

        public List<RecordedRequest> Requests { get; } = new();
        public List<RecordedRequest> DataRequests => Requests.Where(e => !e.IsToken).ToList();
        public List<RecordedRequest> Queries => Requests.Where(e => e.IsQuery).ToList();
        public List<RecordedRequest> WriteRequests => Requests.Where(e => e.IsWrite).ToList();
        public int TokenCount => Requests.Count(e => e.IsToken);

        /// <summary>照会が返す行 (records の要素)。</summary>
        public List<JsonObject> Rows { get; } = new();

        /// <summary>トークンの応答の instance_url。null なら項目を出さない。</summary>
        public string? TokenInstanceUrl { get; set; } = InstanceUrl;

        /// <summary>作成が返す Id。</summary>
        public string CreatedId { get; set; } = "001000000000001AAA";

        /// <summary>条件に合う要求に、times 回だけ別の応答を返す (先に足したものから当てる)。</summary>
        public void Override(Func<RecordedRequest, bool> match, Func<RecordedRequest, HttpResponseMessage> respond, int times = 1)
        {
            lock (_lock) _overrides.Add((match, respond, times));
        }

        /// <summary>条件に合う要求で、times 回だけ例外を投げる (通信の失敗)。</summary>
        public void Throw(Func<RecordedRequest, bool> match, Func<Exception> exception, int times = 1)
            => Override(match, _ => throw exception(), times);

        public static HttpResponseMessage Status(HttpStatusCode code, string? body = null, string contentType = "application/json")
        {
            var response = new HttpResponseMessage(code);
            if (body != null) response.Content = new StringContent(body, Encoding.UTF8, contentType);
            return response;
        }

        /// <summary>Salesforce の形のエラー ([{"message","errorCode"}])。</summary>
        public static HttpResponseMessage Error(HttpStatusCode code, string errorCode, string message)
            => Status(code, new JsonArray { new JsonObject { ["message"] = message, ["errorCode"] = errorCode } }.ToJsonString());

        /// <summary>照会の応答。</summary>
        public static HttpResponseMessage QueryResult(IEnumerable<JsonObject> records, bool done = true, string? next = null, long? totalSize = null)
        {
            var array = new JsonArray();
            foreach (var record in records) array.Add(record.DeepClone());
            var json = new JsonObject { ["totalSize"] = totalSize ?? array.Count, ["done"] = done, ["records"] = array };
            if (next != null) json["nextRecordsUrl"] = next;
            return Status(HttpStatusCode.OK, json.ToJsonString());
        }

        public static HttpResponseMessage Raw(string json) => Status(HttpStatusCode.OK, json);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var recorded = new RecordedRequest
            {
                Method = request.Method,
                Url = request.RequestUri!.OriginalString,
                Path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath),
                Body = body,
            };
            foreach (var h in request.Headers) recorded.Headers[h.Key] = string.Join(",", h.Value);
            if (request.Content != null) foreach (var h in request.Content.Headers) recorded.Headers[h.Key] = string.Join(",", h.Value);

            Func<RecordedRequest, HttpResponseMessage>? respond = null;
            lock (_lock)
            {
                Requests.Add(recorded);
                for (var i = 0; i < _overrides.Count; i++)
                {
                    var o = _overrides[i];
                    if (!o.Match(recorded)) continue;
                    respond = o.Respond;
                    if (o.Remaining <= 1) _overrides.RemoveAt(i);
                    else _overrides[i] = (o.Match, o.Respond, o.Remaining - 1);
                    break;
                }
            }
            if (respond != null) return respond(recorded);
            return Default(recorded);
        }

        HttpResponseMessage Default(RecordedRequest request)
        {
            if (request.IsToken)
            {
                var token = new JsonObject { ["access_token"] = "token-" + Interlocked.Increment(ref _tokens), ["token_type"] = "Bearer", ["issued_at"] = "1767225600000", ["signature"] = "x" };
                if (TokenInstanceUrl != null) token["instance_url"] = TokenInstanceUrl;
                return Status(HttpStatusCode.OK, token.ToJsonString());
            }
            if (request.IsQuery) return QueryResult(Rows);
            if (request.Method == HttpMethod.Post && request.Path.Contains("/sobjects/"))
                return Status(HttpStatusCode.Created, new JsonObject { ["id"] = CreatedId, ["success"] = true, ["errors"] = new JsonArray() }.ToJsonString());
            if (request.Method == HttpMethod.Patch || request.Method == HttpMethod.Delete) return Status(HttpStatusCode.NoContent);
            return Status(HttpStatusCode.NotFound, "[{\"message\":\"not found\",\"errorCode\":\"NOT_FOUND\"}]");
        }
    }
}
