using Codeer.LowCode.Blazor.SystemSettings;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Server
{
    /// <summary>
    /// Salesforce の組織 1 つへの接続 (REST API)。HttpClient とアクセストークンを持つので、アプリの中で使い回す
    /// (<see cref="FromDataSources"/> は同じ設定に同じ接続を返す)。
    /// </summary>
    public sealed class SalesforceConnection
    {
        static readonly ConcurrentDictionary<string, SalesforceConnection> _shared = new();

        readonly HttpClient _http;
        readonly SemaphoreSlim _tokenLock = new(1, 1);
        Session? _session;

        public SalesforceConnectionSettings Settings { get; }

        //テストで待ち時間を無くすための差し替え口
        internal Func<TimeSpan, Task> Delay { get; set; } = Task.Delay;

        public SalesforceConnection(SalesforceConnectionSettings settings)
            : this(settings, null)
        {
        }

        /// <param name="handler">HTTP の送信を差し替えるとき (テスト)。null なら既定。</param>
        internal SalesforceConnection(SalesforceConnectionSettings settings, HttpMessageHandler? handler)
        {
            settings.Validate();
            Settings = settings;
            _http = handler == null
                ? new HttpClient(SalesforceConnectionSettings.CreateHandler())
                : new HttpClient(handler, false);
            _http.Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);
        }

        /// <summary>
        /// データソースの中から Salesforce 用 (ConnectionString が Provider=Salesforce) のものを接続にする。同じ設定には同じ接続を返す。
        /// </summary>
        public static List<SalesforceConnection> FromDataSources(IEnumerable<DataSource> dataSources)
        {
            var list = new List<SalesforceConnection>();
            foreach (var dataSource in dataSources)
            {
                var settings = SalesforceConnectionSettings.FromDataSource(dataSource);
                if (settings == null) continue;
                //正しくない設定が、同じキーになる既存の接続に相乗りしないよう、先に確かめる
                settings.Validate();
                list.Add(_shared.GetOrAdd(settings.GetIdentityKey(), _ => new SalesforceConnection(settings)));
            }
            return list;
        }

        // ---------------------------------------------------------------- トークン

        /// <summary>アクセストークンと、API を呼ぶ先 (トークンの応答の instance_url の scheme・host・port)。</summary>
        sealed record Session(string AccessToken, Uri InstanceUrl)
        {
            //トークンを文字にしない (ログ・例外に出さない)
            public override string ToString() => nameof(Session);
        }

        /// <summary>API の版のパス (/services/data/v68.0)。</summary>
        internal string DataPath => "/services/data/v" + Settings.ApiVersion;

        /// <summary>照会の URL のパスと問い合わせの頭 (この後ろに URL エンコードした SOQL が続く)。URL の長さの見積もりに使う。</summary>
        internal string QueryPathPrefix => DataPath + "/query?q=";

        //今のトークン。expired は「使ったら 401 だったトークン」で、それがまだ今のトークンなら取り直す (ほかの要求が取り直した後なら、新しいほうを使う)。取得は直列
        async Task<Session> GetSessionAsync(Session? expired)
        {
            var current = _session;
            if (current != null && !ReferenceEquals(current, expired)) return current;
            await _tokenLock.WaitAsync();
            try
            {
                current = _session;
                if (current != null && !ReferenceEquals(current, expired)) return current;
                _session = null;
                _session = await RequestTokenAsync();
                return _session;
            }
            finally
            {
                _tokenLock.Release();
            }
        }

        //OAuth 2.0 クライアント資格情報フロー。失敗はステータスによらず Authentication (通信の失敗だけ ServiceUnavailable)。秘密・トークンは例外に入れない
        async Task<Session> RequestTokenAsync()
        {
            for (var attempt = 1; ; attempt++)
            {
                HttpResponseMessage response;
                using (var request = new HttpRequestMessage(HttpMethod.Post, Settings.Url + "/services/oauth2/token"))
                {
                    request.Content = new FormUrlEncodedContent(new[]
                    {
                        new KeyValuePair<string, string>("grant_type", "client_credentials"),
                        new KeyValuePair<string, string>("client_id", Settings.ClientId),
                        new KeyValuePair<string, string>("client_secret", Settings.ClientSecret),
                    });
                    request.Headers.Accept.ParseAdd("application/json");
                    try
                    {
                        response = await _http.SendAsync(request);
                    }
                    catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || e is IOException)
                    {
                        if (e is HttpRequestException && e.InnerException is System.Security.Authentication.AuthenticationException)
                            throw new SalesforceException("Could not establish a TLS connection to Salesforce, so nothing was sent.", SalesforceErrorKind.ServiceUnavailable, e);
                        //トークンの要求は何度送っても同じなので、通信の失敗はやり直す
                        if (attempt < MaxAttempts)
                        {
                            await Delay(GetBackoff(attempt, null));
                            continue;
                        }
                        throw new SalesforceException("Could not reach Salesforce to get an access token (network error or timeout), so nothing was sent.", SalesforceErrorKind.ServiceUnavailable, e);
                    }
                }

                using (response)
                {
                    var status = (int)response.StatusCode;
                    var body = string.Empty;
                    try { body = await response.Content.ReadAsStringAsync(); } catch { }
                    JsonDocument? json = null;
                    try { json = JsonDocument.Parse(body); } catch (JsonException) { }
                    using (json)
                    {
                        var root = json != null && json.RootElement.ValueKind == JsonValueKind.Object ? json.RootElement : (JsonElement?)null;
                        if (!response.IsSuccessStatusCode || root == null)
                        {
                            var error = root == null ? null : SalesforceTableDefinition.GetString(root.Value, "error");
                            var description = root == null ? null : SalesforceTableDefinition.GetString(root.Value, "error_description");
                            var detail = string.IsNullOrEmpty(error) ? $"HTTP {status}" : string.IsNullOrEmpty(description) ? error : $"{error}: {Shorten(description)}";
                            throw new SalesforceException($"Salesforce did not issue an access token ({detail}). Check Url, ClientId and ClientSecret, and that the client credentials flow is enabled for the app.",
                                SalesforceErrorKind.Authentication, response.StatusCode, error ?? string.Empty);
                        }
                        var token = SalesforceTableDefinition.GetString(root.Value, "access_token");
                        if (string.IsNullOrEmpty(token))
                            throw new SalesforceException("Salesforce did not issue an access token (the response has no access_token).", SalesforceErrorKind.Authentication, response.StatusCode, string.Empty);
                        return new Session(token, GetInstanceUrl(SalesforceTableDefinition.GetString(root.Value, "instance_url")));
                    }
                }
            }
        }

        //API を呼ぶ先は応答の instance_url (My Domain と同じホストとは限らない)。トークンを送ってよい先だけ受け入れる:
        //設定の Url と同じ scheme・host・port か、https で host が .salesforce.com で終わるもの。文言にホスト名は入れない
        Uri GetInstanceUrl(string? instanceUrl)
        {
            var own = new Uri(Settings.Url);
            if (Uri.TryCreate(instanceUrl, UriKind.Absolute, out var uri) && string.IsNullOrEmpty(uri.UserInfo))
            {
                var isOwn = string.Equals(uri.Scheme, own.Scheme, StringComparison.OrdinalIgnoreCase) && string.Equals(uri.Host, own.Host, StringComparison.OrdinalIgnoreCase) && uri.Port == own.Port;
                if (isOwn || (uri.Scheme == Uri.UriSchemeHttps && uri.Host.EndsWith(".salesforce.com", StringComparison.OrdinalIgnoreCase)))
                    return new Uri(uri.GetLeftPart(UriPartial.Authority));
            }
            throw new SalesforceException("Salesforce issued an access token, but its instance_url is missing or is not a Salesforce host. The token was not used.", SalesforceErrorKind.Authentication);
        }

        // ---------------------------------------------------------------- メタ情報 (メタ情報の更新のときだけ)

        /// <summary>オブジェクトの一覧の 1 件 (GET sobjects/ の sobjects の要素のうち、取り込むかの判定に使うもの)。</summary>
        internal sealed record GlobalObject(string Name, bool IsDefaultTarget);

        /// <summary>
        /// 組織の定義を読む (メタ情報の更新)。API の版の一覧に設定の版があることを確かめ、オブジェクトの一覧から取り込むものを選び、describe をまとめて読む。
        /// 設定の Objects に名指ししたオブジェクトが無い・読めないときは失敗にする (設定の誤りを黙って飛ばさない)。既定の絞り込みで選んだものは、読めなければ外して続ける。
        /// </summary>
        internal async Task<List<SalesforceTableDefinition>> ReadTableDefinitionsAsync()
        {
            var versions = await ReadVersionsAsync();
            if (!versions.Contains(Settings.ApiVersion))
                throw new SalesforceException($"Salesforce data source '{Settings.Name}': the org does not support API version {Settings.ApiVersion}. Set ApiVersion to a version of the org (the latest is {versions.LastOrDefault() ?? "unknown"}).");

            var global = await ReadGlobalAsync();
            var named = Settings.Objects.Count != 0;
            List<string> names;
            if (named)
            {
                var missing = Settings.Objects.Where(e => !global.Any(g => g.Name == e)).ToList();
                if (missing.Count != 0)
                    throw new SalesforceException($"Salesforce data source '{Settings.Name}': the objects named in Objects were not found in the org (or the integration user cannot access them): {string.Join(", ", missing)}.", SalesforceErrorKind.NotFound);
                names = Settings.Objects.ToList();
            }
            else
            {
                names = global.Where(e => e.IsDefaultTarget).Select(e => e.Name).ToList();
            }

            var tables = new List<SalesforceTableDefinition>();
            (int Status, JsonElement Result)? link = null;
            foreach (var chunk in names.Chunk(DescribeBatchSize))
            {
                var results = await DescribeAsync(chunk);
                for (var i = 0; i < chunk.Length; i++)
                {
                    var (status, result) = results[i];
                    if (chunk[i] == SalesforceFiles.LinkObject) link = results[i];
                    var table = status == 200 ? SalesforceTableDefinition.ParseDescribe(result) : null;
                    //大文字小文字の違う名前で返ってきた定義は使わない (表はモジュールの DbTable の文字で引く)
                    if (table != null && table.Name == chunk[i])
                    {
                        tables.Add(table);
                        continue;
                    }
                    if (!named) continue;
                    var detail = status == 200 ? "the description cannot be used (it has no Id field, or its name differs)" : ErrorText(result, status).Message;
                    throw new SalesforceException($"Salesforce data source '{Settings.Name}': the object '{chunk[i]}' named in Objects could not be described: {detail}", SalesforceErrorKind.NotFound);
                }
            }

            //ファイル (Salesforce Files) を付けられるオブジェクト = ContentDocumentLink の LinkedEntityId の参照先。
            //describe できない (無い = 404・権限が無い = 403)・その項目が無いなら、どのオブジェクトにも付けない (失敗にしない)。
            //ほかの結果 (5xx など) は失敗にする (一時的な障害で、ファイルの列の無いメタ情報を保存しない)
            if (tables.Count != 0)
            {
                link ??= (await DescribeAsync(new[] { SalesforceFiles.LinkObject }))[0];
                if (link.Value.Status is not (200 or 403 or 404))
                    throw new SalesforceException($"Salesforce data source '{Settings.Name}': the object '{SalesforceFiles.LinkObject}' (the objects that can have files) could not be described: {ErrorText(link.Value.Result, link.Value.Status).Message}",
                        500 <= link.Value.Status ? SalesforceErrorKind.ServiceUnavailable : SalesforceErrorKind.InvalidRequest);
                var targets = link.Value.Status == 200
                    ? SalesforceTableDefinition.ParseDescribe(link.Value.Result)?.FindColumn(SalesforceFiles.LinkedEntityColumn)?.ReferenceTo
                    : null;
                if (targets != null)
                {
                    foreach (var table in tables) table.Files = targets.Contains(table.Name, StringComparer.Ordinal);
                }
            }
            return tables;
        }

        //composite/batch の 1 回の要求に入れられる数
        const int DescribeBatchSize = 25;

        //API の版の一覧 (GET /services/data/)。[{"label","url","version":"68.0"},...]
        async Task<List<string>> ReadVersionsAsync()
        {
            using var json = await GetJsonAsync(_ => "/services/data/");
            if (json.RootElement.ValueKind != JsonValueKind.Array) throw UnexpectedResponse("the list of API versions is not an array");
            return json.RootElement.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Object ? SalesforceTableDefinition.GetString(e, "version") : null)
                .Where(e => e != null).Select(e => e!).ToList();
        }

        //オブジェクトの一覧 (GET sobjects/)。既定の絞り込み: 照会できる・隠されていない・カスタム設定でない・付随オブジェクト (Share / Feed / History / ChangeEvent / Tag) でない・カスタムかレイアウトを持つ。
        //付随オブジェクトは associateEntityType で見分ける (名前の語尾では判定しない)。「業務のオブジェクト」を表すフラグは無いので目安
        async Task<List<GlobalObject>> ReadGlobalAsync()
        {
            using var json = await GetJsonAsync(_ => DataPath + "/sobjects/");
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("sobjects", out var sobjects) || sobjects.ValueKind != JsonValueKind.Array)
                throw UnexpectedResponse("the list of objects has no sobjects");
            var list = new List<GlobalObject>();
            foreach (var item in sobjects.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var name = SalesforceTableDefinition.GetString(item, "name");
                if (!SalesforceTableDefinition.IsUsableName(name)) continue;
                bool Is(string key) => SalesforceTableDefinition.GetBool(item, key);
                var isAssociate = item.TryGetProperty("associateEntityType", out var associate) && associate.ValueKind != JsonValueKind.Null && associate.ValueKind != JsonValueKind.Undefined;
                list.Add(new GlobalObject(name!, Is("queryable") && !Is("deprecatedAndHidden") && !Is("customSetting") && !isAssociate && (Is("custom") || Is("layoutable"))));
            }
            return list;
        }

        //describe をまとめて読む (POST composite/batch。1 回 25 件まで)。結果は要求と同じ順の (statusCode, result)。読むだけの要求なのでやり直す
        async Task<List<(int Status, JsonElement Result)>> DescribeAsync(string[] names)
        {
            byte[] body;
            using (var stream = new MemoryStream())
            {
                using (var writer = new Utf8JsonWriter(stream))
                {
                    writer.WriteStartObject();
                    writer.WriteBoolean("haltOnError", false);
                    writer.WriteStartArray("batchRequests");
                    foreach (var name in names)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("method", "GET");
                        writer.WriteString("url", $"v{Settings.ApiVersion}/sobjects/{name}/describe");
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }
                body = stream.ToArray();
            }
            using var response = await SendAsync(session =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, new Uri(session.InstanceUrl, DataPath + "/composite/batch")) { Content = JsonContent(body) };
                request.Headers.Accept.ParseAdd("application/json");
                return request;
            }, true);
            using var json = ParseJson(await response.Content.ReadAsStringAsync(), response.StatusCode);
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array ||
                results.GetArrayLength() != names.Length)
                throw UnexpectedResponse("the result of composite/batch does not match the request");
            var list = new List<(int, JsonElement)>();
            foreach (var result in results.EnumerateArray())
            {
                var status = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("statusCode", out var code) && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var n) ? n : 0;
                var content = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("result", out var r) ? r.Clone() : default;
                list.Add((status, content));
            }
            return list;
        }

        static SalesforceException UnexpectedResponse(string what)
            => new($"Salesforce returned an unexpected response ({what}).", SalesforceErrorKind.Unknown);

        // ---------------------------------------------------------------- 照会

        /// <summary>照会の 1 回の応答。</summary>
        internal sealed class QueryPage
        {
            /// <summary>行 (records の要素)。records が null・無いときは空。</summary>
            public List<JsonElement> Records { get; } = new();
            /// <summary>totalSize。SELECT COUNT() の件数はここに入る (LIMIT つきの照会では返した行数なので、件数には使わない)。</summary>
            public long TotalSize { get; set; }
            /// <summary>続きが無いか。行数の少ないページを最後と見なさない (これだけで判定する)。</summary>
            public bool Done { get; set; }
            /// <summary>続きの相対パス (nextRecordsUrl)。Done なら null。</summary>
            public string? NextRecordsUrl { get; set; }
        }

        /// <summary>SOQL を実行する (GET query?q=)。</summary>
        internal Task<QueryPage> QueryAsync(string soql)
        {
            var path = QueryPathPrefix + Uri.EscapeDataString(soql);
            //System.Uri に入らない長さ (URL として送れない)
            if (60000 < path.Length) throw new SalesforceException("The request URL is too long to send to Salesforce. " + TooLongHint, SalesforceErrorKind.InvalidRequest);
            return ReadQueryPageAsync(path);
        }

        /// <summary>
        /// 続きを読む (GET nextRecordsUrl)。たどるのは API の版の query/ の下の相対パスだけ (それ以外はエラー)。送る先は API を呼ぶ先と同じホスト。
        /// </summary>
        internal Task<QueryPage> QueryMoreAsync(string nextRecordsUrl)
        {
            var prefix = DataPath + "/query/";
            if (!nextRecordsUrl.StartsWith(prefix, StringComparison.Ordinal) || nextRecordsUrl.Length == prefix.Length ||
                nextRecordsUrl.AsSpan(prefix.Length).IndexOfAny("/\\?#%. \t\r\n".AsSpan()) >= 0)
                throw new SalesforceException("Salesforce returned a link to the next records (nextRecordsUrl) outside of the query path. It was not followed.", SalesforceErrorKind.Unknown);
            return ReadQueryPageAsync(nextRecordsUrl);
        }

        async Task<QueryPage> ReadQueryPageAsync(string path)
        {
            using var json = await GetJsonAsync(_ => path);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw UnexpectedResponse("the query result is not a JSON object");
            var page = new QueryPage();
            if (root.TryGetProperty("records", out var records) && records.ValueKind == JsonValueKind.Array)
            {
                foreach (var record in records.EnumerateArray()) if (record.ValueKind == JsonValueKind.Object) page.Records.Add(record.Clone());
            }
            if (root.TryGetProperty("totalSize", out var total) && total.ValueKind == JsonValueKind.Number && total.TryGetInt64(out var size)) page.TotalSize = size;
            else page.TotalSize = page.Records.Count;
            page.NextRecordsUrl = SalesforceTableDefinition.GetString(root, "nextRecordsUrl");
            if (string.IsNullOrEmpty(page.NextRecordsUrl)) page.NextRecordsUrl = null;
            //done が無い応答は、続きのパスが無ければ終わり
            page.Done = root.TryGetProperty("done", out var done) && done.ValueKind is JsonValueKind.True or JsonValueKind.False ? done.GetBoolean() : page.NextRecordsUrl == null;
            if (page.Done) page.NextRecordsUrl = null;
            else if (page.NextRecordsUrl == null) throw UnexpectedResponse("the query result is not done but has no nextRecordsUrl");
            return page;
        }

        //読み出しの GET。path は API を呼ぶ先からの相対パス (と問い合わせ)
        async Task<JsonDocument> GetJsonAsync(Func<Session, string> path)
        {
            using var response = await SendAsync(session =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, new Uri(session.InstanceUrl, path(session)));
                request.Headers.Accept.ParseAdd("application/json");
                return request;
            }, true);
            return ParseJson(await response.Content.ReadAsStringAsync(), response.StatusCode);
        }

        static JsonDocument ParseJson(string body, HttpStatusCode status)
        {
            try
            {
                return JsonDocument.Parse(body);
            }
            catch (JsonException e)
            {
                throw new SalesforceException("Salesforce: the response is not valid JSON.", SalesforceErrorKind.Unknown, status, string.Empty, e);
            }
        }

        // ---------------------------------------------------------------- 書き込み

        static ByteArrayContent JsonContent(byte[] json)
        {
            var content = new ByteArrayContent(json);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            return content;
        }

        //行の URL のパス。表の名前は定義にあるもの (英数字と _)、Id は英数字だけ (呼ぶ側が確かめる)
        string RecordPath(string table, string id) => $"{DataPath}/sobjects/{Uri.EscapeDataString(table)}/{Uri.EscapeDataString(id)}";

        /// <summary>
        /// 行を作る (POST sobjects/{表})。作った行の Id を返す。POST は送り直さない。
        /// 201 以外の成功・本文から Id を読めない応答は、作られたか分からない (結果不明)。
        /// </summary>
        internal async Task<string> CreateAsync(string table, byte[] json)
        {
            using var response = await SendAsync(session =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, new Uri(session.InstanceUrl, $"{DataPath}/sobjects/{Uri.EscapeDataString(table)}")) { Content = JsonContent(json) };
                request.Headers.Accept.ParseAdd("application/json");
                return request;
            }, false, CreateSuccess);
            var body = await response.Content.ReadAsStringAsync();
            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object && SalesforceTableDefinition.GetString(root, "id") is { Length: > 0 } id &&
                    !(root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False))
                    return id;
            }
            catch (JsonException)
            {
            }
            throw new SalesforceException($"Salesforce accepted the new record of '{table}' but did not return its Id. Whether it was created is unknown. Check the record in Salesforce before retrying.",
                SalesforceErrorKind.WriteResultUnknown, response.StatusCode, string.Empty);
        }

        /// <summary>
        /// 行を更新する (PATCH sobjects/{表}/{Id})。対象が無ければ (404)・ifUnmodifiedSince より後に更新されていれば (412) false。
        /// 「行が無い」として握るのは HTTP 404 のときだけ (ほかのステータスの NOT_FOUND / ENTITY_IS_DELETED は別の原因かもしれないので、例外で Salesforce の文言を出す)。
        /// </summary>
        /// <param name="ifUnmodifiedSince">If-Unmodified-Since に入れる時刻 (秒まで)。null なら付けない。</param>
        internal async Task<bool> UpdateAsync(string table, string id, byte[] json, DateTimeOffset? ifUnmodifiedSince)
        {
            try
            {
                using var response = await SendAsync(session =>
                {
                    var request = new HttpRequestMessage(HttpMethod.Patch, new Uri(session.InstanceUrl, RecordPath(table, id))) { Content = JsonContent(json) };
                    request.Headers.Accept.ParseAdd("application/json");
                    if (ifUnmodifiedSince != null) request.Headers.IfUnmodifiedSince = ifUnmodifiedSince;
                    return request;
                }, false, UpdateDeleteSuccess);
                return true;
            }
            catch (SalesforceException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed)
            {
                return false;
            }
        }

        /// <summary>行を削除する (DELETE sobjects/{表}/{Id})。対象が無ければ (404。削除済みの行も 404 のとき) false。404 以外は例外。</summary>
        internal async Task<bool> DeleteAsync(string table, string id)
        {
            try
            {
                using var response = await SendAsync(session => new HttpRequestMessage(HttpMethod.Delete, new Uri(session.InstanceUrl, RecordPath(table, id))), false, UpdateDeleteSuccess);
                return true;
            }
            catch (SalesforceException e) when (e.StatusCode == HttpStatusCode.NotFound)
            {
                return false;
            }
        }

        // ---------------------------------------------------------------- ファイル (Salesforce Files)

        /// <summary>
        /// ファイルの版の中身を読む (GET sobjects/ContentVersion/{Id}/VersionData。応答はバイト列そのまま)。無ければ (404) null。読み出しなので一時的な失敗はやり直す。
        /// </summary>
        /// <param name="versionId">ContentVersion の Id (英数字だけ。呼ぶ側が確かめる)。</param>
        internal async Task<byte[]?> ReadVersionDataAsync(string versionId)
        {
            try
            {
                using var response = await SendAsync(session =>
                {
                    var request = new HttpRequestMessage(HttpMethod.Get, new Uri(session.InstanceUrl, RecordPath(SalesforceFiles.VersionObject, versionId) + "/VersionData"));
                    request.Headers.Accept.ParseAdd("*/*");
                    return request;
                }, true);
                return await response.Content.ReadAsByteArrayAsync();
            }
            catch (SalesforceException e) when (e.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }
        }

        // ---------------------------------------------------------------- アクション (フロー・呼び出し可能 Apex)

        /// <summary>
        /// 呼び出し可能なアクションを 1 回実行する (POST actions/custom/{type}/{name}・本文は呼ぶ側が作った {"inputs":[{...}]})。結果の配列の先頭の要素の outputValues を返す (無ければ null)。
        /// 送り直さない (書き込みと同じ。送ったあと応答を受け取れなかった・5xx・想定外の 2xx は結果不明)。
        /// 成功は HTTP 200 で isSuccess が true のときだけ。isSuccess が false の結果 (200 でも 400 でも) は InvalidRequest (errors[].message・ErrorCode は errors[0].statusCode)。
        /// 結果の配列でない 400 (エラーの封筒) も InvalidRequest (エラーコードによらない)、200 で結果を読めなければ結果不明、404 は NotFound。
        /// 実物 (Developer Edition) の無い名前は 404 ではなく 400 の結果 (statusCode MISSING_RECORD・"Action name not found: ...") なので InvalidRequest。
        /// アクセスの無い Apex クラスはエラーの封筒 (INSUFFICIENT_ACCESS)・「フローを実行」の権限が無いときは結果 (UNKNOWN_EXCEPTION) で、どちらも InvalidRequest。
        /// </summary>
        /// <param name="type">flow / apex (呼ぶ側が確かめる)。</param>
        /// <param name="name">フローの API 名・Apex のクラス名 (英数字と _ だけ。呼ぶ側が確かめる)。</param>
        internal async Task<JsonElement?> InvokeActionAsync(string type, string name, byte[] json)
        {
            var label = $"{type}/{name}";
            using var response = await SendAsync(session =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, new Uri(session.InstanceUrl, $"{DataPath}/actions/custom/{type}/{Uri.EscapeDataString(name)}")) { Content = JsonContent(json) };
                request.Headers.Accept.ParseAdd("application/json");
                return request;
            }, false, ActionSuccess, returnBadRequest: true);
            var body = string.Empty;
            try { body = await response.Content.ReadAsStringAsync(); } catch (Exception e) when (e is HttpRequestException || e is IOException || e is TaskCanceledException) { }

            JsonDocument? document = null;
            try { document = JsonDocument.Parse(body); } catch (JsonException) { }
            using (document)
            {
                //結果の配列の先頭の要素 (isSuccess を持つもの)
                var result = document != null && document.RootElement.ValueKind == JsonValueKind.Array && document.RootElement.GetArrayLength() != 0 &&
                    document.RootElement[0] is { ValueKind: JsonValueKind.Object } first && first.TryGetProperty("isSuccess", out var flag) && flag.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? first : (JsonElement?)null;
                if (result == null)
                {
                    //400 のエラーの封筒は、エラーコードによらず InvalidRequest (文言とエラーコードはほかの要求と同じ読み方)
                    if (response.StatusCode == HttpStatusCode.BadRequest)
                    {
                        var envelope = CreateException(response.StatusCode, body);
                        throw new SalesforceException(envelope.Message, SalesforceErrorKind.InvalidRequest, response.StatusCode, envelope.ErrorCode);
                    }
                    throw new SalesforceException($"Salesforce accepted '{label}' but its result could not be read. Whether it was run is unknown. Check Salesforce before retrying.",
                        SalesforceErrorKind.WriteResultUnknown, response.StatusCode, string.Empty);
                }

                if (response.StatusCode == HttpStatusCode.OK && result.Value.GetProperty("isSuccess").GetBoolean())
                    return result.Value.TryGetProperty("outputValues", out var outputs) && outputs.ValueKind == JsonValueKind.Object ? outputs.Clone() : null;

                var (message, code) = ActionErrorText(result.Value, (int)response.StatusCode);
                throw new SalesforceException($"Salesforce '{label}' failed: {message}", SalesforceErrorKind.InvalidRequest, response.StatusCode, code);
            }
        }

        //アクションの結果の errors [{"statusCode","message","fields"}] → (全要素の message をつないだ文言, 最初の要素の statusCode)。無ければ HTTP のステータスだけ
        static (string Message, string ErrorCode) ActionErrorText(JsonElement result, int status)
        {
            var messages = new List<string>();
            var code = string.Empty;
            if (result.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in errors.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var itemCode = SalesforceTableDefinition.GetString(item, "statusCode") ?? string.Empty;
                    if (code.Length == 0) code = itemCode;
                    var message = SalesforceTableDefinition.GetString(item, "message") ?? string.Empty;
                    if (message.Length == 0) message = itemCode;
                    if (message.Length != 0) messages.Add(message);
                }
            }
            var text = messages.Count == 0 ? $"HTTP {status} (isSuccess is false)" : Shorten(string.Join(" / ", messages));
            return (string.IsNullOrEmpty(code) ? text : $"{text} (error {code})", code);
        }

        // ---------------------------------------------------------------- 送信

        const int MaxAttempts = 4;

        //書き込みの成功とみなすステータス (作成は 201・更新と削除は 204)。ほかの 2xx は結果不明
        static readonly HttpStatusCode[] CreateSuccess = { HttpStatusCode.Created };
        static readonly HttpStatusCode[] UpdateDeleteSuccess = { HttpStatusCode.NoContent };
        //アクションの実行は 200 (中の isSuccess で成否を見る)
        static readonly HttpStatusCode[] ActionSuccess = { HttpStatusCode.OK };

        const string TooLongHint = "The condition has a value that is too long, or the request has too many fields.";

        //接続が出来る前の失敗 (名前の解決・接続・TLS・プロキシ)。要求は送られていない。HTTP の送信を差し替えたとき (テスト・プロキシ) など、分類の無い例外は「送られたかもしれない」として扱う
        static bool IsNotSent(Exception e)
            => e is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError };

        /// <summary>
        /// アクセストークンを付けて送る。読み出し (isRead) は一時的な失敗 (429・500・502・503・504・通信の失敗) を 3 回までやり直す。
        /// 書き込みはやり直さず、送ったあと応答を受け取れなかった・5xx・想定外の 2xx・3xx が返ったら「結果不明」にする (同じ作成をもう一度送らない)。
        /// 401 はトークンを取り直して 1 回だけ送り直す (書き込みでも。401 の要求は実行されていない)。
        /// リダイレクト (3xx) には従わずエラーにする。
        /// </summary>
        /// <param name="success">書き込みの成功とみなすステータス。読み出しは null (2xx)。</param>
        /// <param name="returnBadRequest">400 を例外にせず応答のまま返す (本文を呼ぶ側が読み解く。アクションの実行)。</param>
        async Task<HttpResponseMessage> SendAsync(Func<Session, HttpRequestMessage> createRequest, bool isRead, HttpStatusCode[]? success = null, bool returnBadRequest = false)
        {
            //トークンの取得の失敗はここで例外になる (要求は送られていないので、書き込みでも結果不明にしない)
            var session = await GetSessionAsync(null);
            var reauthenticated = false;
            for (var attempt = 1; ; attempt++)
            {
                HttpResponseMessage response;
                using (var request = createRequest(session))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
                    try
                    {
                        response = await _http.SendAsync(request);
                    }
                    catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || e is IOException)
                    {
                        //本文の無い書き込み (削除) は、送った後の切断を .NET が自動で送り直すことがあり、その送り直しの接続の失敗がここに来る。「送られていない」と言い切れないので結果不明のままにする
                        var isSentUncertain = !isRead && request.Content == null;
                        //TLS の握手が成り立たなかった。要求もトークンも送られていない。送り直しても直らないので、やり直さず、書き込みも結果不明にしない
                        if (!isSentUncertain && e is HttpRequestException && e.InnerException is System.Security.Authentication.AuthenticationException)
                            throw new SalesforceException("Could not establish a TLS connection to Salesforce, so nothing was sent.", SalesforceErrorKind.ServiceUnavailable, e);
                        //書き込みでも、つながる前の失敗なら「結果不明」にしない (送られていない)
                        if (!isRead && !isSentUncertain && IsNotSent(e))
                            throw new SalesforceException("Could not connect to Salesforce, so nothing was sent.", SalesforceErrorKind.ServiceUnavailable, e);
                        if (!isRead)
                            throw new SalesforceException("The request was sent to Salesforce but no response was received. Whether it was processed is unknown. Check the record in Salesforce before retrying.", SalesforceErrorKind.WriteResultUnknown, e);
                        if (attempt < MaxAttempts)
                        {
                            await Delay(GetBackoff(attempt, null));
                            continue;
                        }
                        //例外のメッセージにはホスト名が入ることがあるので、詳細は InnerException だけに残す
                        throw new SalesforceException("Could not reach Salesforce (network error or timeout).", SalesforceErrorKind.ServiceUnavailable, e);
                    }
                }

                var status = (int)response.StatusCode;
                if (300 <= status && status < 400)
                {
                    response.Dispose();
                    throw isRead
                        ? new SalesforceException($"Salesforce: the server returned a redirect (HTTP {status}). Redirects are not followed. Check that Url is the My Domain URL of the org.",
                            SalesforceErrorKind.InvalidRequest, response.StatusCode, string.Empty)
                        : new SalesforceException($"Salesforce: the server returned a redirect (HTTP {status}) for the write. Redirects are not followed. Whether the write was processed is unknown. Check the record in Salesforce before retrying.",
                            SalesforceErrorKind.WriteResultUnknown, response.StatusCode, string.Empty);
                }

                if (response.IsSuccessStatusCode)
                {
                    if (success == null || success.Contains(response.StatusCode)) return response;
                    response.Dispose();
                    throw new SalesforceException($"Salesforce returned an unexpected status (HTTP {status}) for the write. Whether it was processed is unknown. Check the record in Salesforce before retrying.",
                        SalesforceErrorKind.WriteResultUnknown, response.StatusCode, string.Empty);
                }

                if (returnBadRequest && response.StatusCode == HttpStatusCode.BadRequest) return response;

                using (response)
                {
                    if (response.StatusCode == HttpStatusCode.Unauthorized && !reauthenticated)
                    {
                        //トークンが切れた・取り消された。取り直して 1 回だけ送り直す (やり直しの回数には数えない)
                        reauthenticated = true;
                        session = await GetSessionAsync(session);
                        attempt--;
                        continue;
                    }
                    var isTemporary = response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
                    if (isRead && isTemporary && attempt < MaxAttempts)
                    {
                        await Delay(GetBackoff(attempt, response.Headers.RetryAfter));
                        continue;
                    }
                    var exception = await CreateExceptionAsync(response);
                    //行のロックを取れなかった書き込みは実行されていない。ほかの 5xx は実行されたか分からない
                    if (!isRead && 500 <= status && exception.ErrorCode != UnableToLockRow)
                        throw new SalesforceException(exception.Message + " Whether the write was processed is unknown. Check the record in Salesforce before retrying.",
                            SalesforceErrorKind.WriteResultUnknown, response.StatusCode, exception.ErrorCode);
                    throw exception;
                }
            }
        }

        //Retry-After (秒数か日時) があれば従う。待つのは 60 秒まで (それより長い指定・指定なしは 1・2・4 秒)
        static TimeSpan GetBackoff(int attempt, RetryConditionHeaderValue? retryAfter)
        {
            var wait = retryAfter?.Delta ?? (retryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
            if (wait != null && TimeSpan.Zero < wait && wait < TimeSpan.FromSeconds(60)) return wait.Value;
            return TimeSpan.FromSeconds(Math.Pow(2, attempt - 1)) + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 250));
        }

        const string UnableToLockRow = "UNABLE_TO_LOCK_ROW";

        static string Shorten(string text) => text.Length <= 500 ? text : text[..500] + "...";

        //エラーの本文 [{"message","errorCode","fields":[...]}] → (全要素の message をつないだ文言, 最初の要素の errorCode)。読めなければ HTTP のステータスだけ
        static (string Message, string ErrorCode) ErrorText(JsonElement body, int status)
        {
            var messages = new List<string>();
            var code = string.Empty;
            if (body.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in body.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var itemCode = SalesforceTableDefinition.GetString(item, "errorCode") ?? string.Empty;
                    if (code.Length == 0) code = itemCode;
                    var message = SalesforceTableDefinition.GetString(item, "message") ?? string.Empty;
                    if (item.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array)
                    {
                        var names = fields.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()).ToList();
                        if (names.Count != 0) message += $" (fields: {string.Join(", ", names)})";
                    }
                    if (message.Length == 0) message = itemCode;
                    if (message.Length != 0) messages.Add(message);
                }
            }
            var text = messages.Count == 0 ? $"HTTP {status}" : Shorten(string.Join(" / ", messages));
            return (string.IsNullOrEmpty(code) ? $"Salesforce: {text}" : $"Salesforce: {text} (error {code})", code);
        }

        //分類は「ステータスの種類 → 既知のコード」の順。知らないコードの 4xx は InvalidRequest。要求の URL・トークンは入れない
        static async Task<SalesforceException> CreateExceptionAsync(HttpResponseMessage response)
        {
            var body = string.Empty;
            try { body = await response.Content.ReadAsStringAsync(); } catch { }
            return CreateException(response.StatusCode, body);
        }

        static SalesforceException CreateException(HttpStatusCode statusCode, string body)
        {
            var status = (int)statusCode;
            (string Message, string ErrorCode) error = ($"Salesforce: HTTP {status}", string.Empty);
            try
            {
                using var json = JsonDocument.Parse(body);
                error = ErrorText(json.RootElement, status);
            }
            catch (JsonException) { }

            //長すぎる URL (URI とヘッダーの合計で 16,384 バイトまで)
            if (statusCode is HttpStatusCode.RequestUriTooLong or HttpStatusCode.RequestHeaderFieldsTooLarge)
                return new SalesforceException($"Salesforce rejected the request because its URL is too long (HTTP {status}). " + TooLongHint, SalesforceErrorKind.InvalidRequest, statusCode, error.ErrorCode);
            var kind = statusCode switch
            {
                _ when error.ErrorCode is "NOT_FOUND" or "ENTITY_IS_DELETED" => SalesforceErrorKind.NotFound,
                _ when error.ErrorCode == UnableToLockRow => SalesforceErrorKind.ServiceUnavailable,
                HttpStatusCode.Unauthorized => SalesforceErrorKind.Authentication,
                HttpStatusCode.Forbidden => error.ErrorCode == "REQUEST_LIMIT_EXCEEDED" ? SalesforceErrorKind.LimitExceeded : SalesforceErrorKind.Authentication,
                HttpStatusCode.NotFound => SalesforceErrorKind.NotFound,
                HttpStatusCode.TooManyRequests => SalesforceErrorKind.ServiceUnavailable,
                _ when 500 <= status => SalesforceErrorKind.ServiceUnavailable,
                _ when 400 <= status => SalesforceErrorKind.InvalidRequest,
                _ => SalesforceErrorKind.Unknown,
            };
            return new SalesforceException(error.Message, kind, statusCode, error.ErrorCode);
        }
    }
}
