using Microsoft.AspNetCore.WebUtilities;
using Salesforce.Mock.Soql;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Salesforce.Mock
{
    public sealed partial class MockSalesforce
    {
        /// <summary>照会の続き (query locator)。結果は照会のときに確定している (あとの書き込みの影響を受けない)。</summary>
        sealed class Cursor
        {
            public List<string> Records { get; init; } = new();
            public int TotalSize { get; init; }
            /// <summary>GROUP BY の照会が 1 回の応答を超えた (続きは EXCEEDED_ID_LIMIT)。</summary>
            public bool AggregateOverflow { get; init; }
        }

        const string AggregateQueryMoreMessage = "Aggregate query does not support queryMore(), use LIMIT to restrict the results to a single batch";

        /// <summary>要求を 1 つ処理する (記録 → 遅延 → 障害 → URI の長さ → 処理 → 書いたあとの障害)。</summary>
        public async Task<MockResponse> HandleAsync(MockRequest request, CancellationToken cancellationToken = default)
        {
            Record(request);
            var delay = TakeFault(FaultTiming.Delay, request);
            if (delay != null) await Task.Delay(delay.Delay, cancellationToken);
            var before = TakeFault(FaultTiming.Before, request);
            if (before != null) return FaultResponse(before);

            var uriBytes = Encoding.UTF8.GetByteCount(request.PathAndQuery);
            if (uriBytes > MaxUriBytes) return TooLong(414, "Request-URI Too Long");
            var total = uriBytes + request.Headers.Sum(e => Encoding.UTF8.GetByteCount(e.Key) + Encoding.UTF8.GetByteCount(e.Value) + 4);
            if (total > MaxUriBytes) return TooLong(431, "Request Header Fields Too Large");

            MockResponse response;
            try
            {
                lock (_lock) response = Route(request);
            }
            catch (MockApiException e)
            {
                response = Error(e);
            }
            if (response.Status is >= 200 and < 300 && request.Method is "POST" or "PATCH" or "DELETE" &&
                (request.Path.Contains("/sobjects/", StringComparison.Ordinal) || request.Path.Contains("/actions/custom/", StringComparison.Ordinal)))
            {
                var after = TakeFault(FaultTiming.AfterWrite, request);
                if (after != null) return FaultResponse(after);
            }
            return response;
        }

        /// <summary>長すぎる要求 (本文はモックの都合の HTML)。</summary>
        static MockResponse TooLong(int status, string title)
            => new()
            {
                Status = status,
                Body = $"<html><head><title>{status} {title}</title></head><body><h1>{status} {title}</h1></body></html>",
                ContentType = "text/html",
            };

        static readonly Regex VersionSegment = new(@"^v(\d+\.\d+)$", RegexOptions.CultureInvariant);

        MockResponse Route(MockRequest request)
        {
            var segments = request.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            //OpenID Connect (アプリのログイン。MockOidc.cs)
            if (segments is [".well-known", "openid-configuration"])
                return request.Method == "GET" ? OpenIdConfiguration(request.BaseUrl) : MethodNotAllowed(request.Method, "GET");
            if (segments is ["id", "keys"]) return request.Method == "GET" ? SigningKeys() : MethodNotAllowed(request.Method, "GET");
            if (segments is ["services", "oauth2", "authorize"]) return Authorize(request);
            if (segments is ["services", "oauth2", "userinfo"]) return UserInfo(request);
            if (segments.Length < 2 || segments[0] != "services") throw MockApiException.NotFound();
            if (segments is [_, "oauth2", "token"])
            {
                if (request.Method != "POST") return MethodNotAllowed(request.Method, "POST");
                return Token(request);
            }
            if (segments[1] != "data") throw MockApiException.NotFound();
            if (segments.Length == 2)
            {
                if (request.Method != "GET") return MethodNotAllowed(request.Method, "GET,HEAD");
                return Versions();
            }
            var version = VersionSegment.Match(segments[2]);
            if (!version.Success) throw MockApiException.NotFound();
            Authenticate(request);
            if (version.Groups[1].Value != ApiVersion) throw MockApiException.NotFound();
            _apiUsage++;
            var rest = segments[3..];
            MockResponse response = rest switch
            {
                ["sobjects"] => request.Method == "GET" ? DescribeGlobal() : MethodNotAllowed(request.Method, "GET,HEAD"),
                ["sobjects", VersionObject] => request.Method == "POST" ? CreateContentVersion(request) : MethodNotAllowed(request.Method, "POST"),
                ["sobjects", VersionObject, var id, "VersionData"] => request.Method == "GET" ? VersionData(id) : MethodNotAllowed(request.Method, "GET,HEAD"),
                ["sobjects", var name] => request.Method == "POST" ? Create(request, name) : MethodNotAllowed(request.Method, "POST"),
                ["sobjects", var name, var id] => request.Method switch
                {
                    "PATCH" => Update(request, name, id),
                    "DELETE" => Delete(name, id),
                    _ => MethodNotAllowed(request.Method, "PATCH,DELETE"),
                },
                ["composite", "batch"] => request.Method == "POST" ? Batch(request) : MethodNotAllowed(request.Method, "POST"),
                ["query"] => request.Method == "GET" ? Query(request) : MethodNotAllowed(request.Method, "GET,HEAD"),
                ["query", var locator] => request.Method == "GET" ? QueryMore(locator) : MethodNotAllowed(request.Method, "GET,HEAD"),
                ["actions", "custom", var type, var name] => InvokeAction(request, type, name),
                _ => throw MockApiException.NotFound(),
            };
            response.Headers["Sforce-Limit-Info"] = $"api-usage={_apiUsage.ToString(CultureInfo.InvariantCulture)}/15000";
            return response;
        }

        void Authenticate(MockRequest request)
        {
            var header = request.Header("Authorization");
            const string prefix = "Bearer ";
            if (header == null || !header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !_tokens.Contains(header[prefix.Length..].Trim()))
                throw new MockApiException(401, "INVALID_SESSION_ID", "Session expired or invalid");
        }

        static void CheckJsonContentType(MockRequest request)
        {
            var contentType = request.Header("Content-Type") ?? string.Empty;
            if (!contentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
                throw new MockApiException(415, "UNSUPPORTED_MEDIA_TYPE", $"Content type '{contentType}' not supported");
        }

        static JsonDocument ParseBody(MockRequest request)
        {
            try
            {
                return JsonDocument.Parse(request.Body ?? string.Empty);
            }
            catch (JsonException e)
            {
                throw new MockApiException(400, "JSON_PARSER_ERROR", "Unexpected character in the request body: " + e.Message);
            }
        }

        // ---------------------------------------------------------------- 認証

        static MockResponse OAuthError(string error, string description)
            => Json(400, w =>
            {
                w.WriteStartObject();
                w.WriteString("error", error);
                w.WriteString("error_description", description);
                w.WriteEndObject();
            });

        MockResponse Token(MockRequest request)
        {
            var contentType = request.Header("Content-Type") ?? string.Empty;
            if (!contentType.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
                return OAuthError("invalid_request", "content type must be application/x-www-form-urlencoded");
            var form = QueryHelpers.ParseQuery(request.Body ?? string.Empty);
            string? Get(string name) => form.TryGetValue(name, out var v) ? v.ToString() : null;
            if (Get("grant_type") == "authorization_code") return AuthorizationCodeToken(request, form.ToDictionary(e => e.Key, e => e.Value.ToString()));
            if (Get("grant_type") != "client_credentials") return OAuthError("unsupported_grant_type", "grant type not supported");
            if (Get("client_id") != ClientId) return OAuthError("invalid_client_id", "client identifier invalid");
            if (Get("client_secret") != ClientSecret) return OAuthError("invalid_client", "invalid client credentials");

            var serial = ++_tokenSerial;
            var token = $"{OrganizationId}!mock.{serial.ToString(CultureInfo.InvariantCulture)}.{Convert.ToHexString(RandomNumberGenerator.GetBytes(16))}";
            _tokens.Add(token);
            TokenIssuedCount++;
            var instance = InstanceUrl ?? request.BaseUrl;
            var issuedAt = new DateTimeOffset(Clock()).ToUnixTimeMilliseconds();
            return Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteString("access_token", token);
                if (instance.Length > 0) w.WriteString("instance_url", instance);
                w.WriteString("id", $"{(instance.Length > 0 ? instance : request.BaseUrl)}/id/{OrganizationId}/{RunAsUserId ?? "005000000000000AAA"}");
                w.WriteString("token_type", "Bearer");
                w.WriteString("scope", "api");
                w.WriteString("issued_at", issuedAt.ToString(CultureInfo.InvariantCulture));
                w.WriteString("signature", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
                w.WriteEndObject();
            });
        }

        MockResponse Versions()
            => Json(200, w =>
            {
                w.WriteStartArray();
                w.WriteStartObject();
                w.WriteString("label", "Mock");
                w.WriteString("url", $"/services/data/v{ApiVersion}");
                w.WriteString("version", ApiVersion);
                w.WriteEndObject();
                w.WriteEndArray();
            });

        // ---------------------------------------------------------------- メタ情報

        MockResponse DescribeGlobal()
            => Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteString("encoding", "UTF-8");
                w.WriteNumber("maxBatchSize", 200);
                w.WriteStartArray("sobjects");
                foreach (var obj in _store.Objects)
                {
                    w.WriteStartObject();
                    WriteObjectSummary(w, obj);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });

        void WriteObjectSummary(Utf8JsonWriter w, MockObject obj)
        {
            w.WriteBoolean("activateable", false);
            WriteNullableString(w, "associateEntityType", obj.AssociateEntityType);
            WriteNullableString(w, "associateParentEntity", obj.AssociateParentEntity);
            w.WriteBoolean("createable", obj.Createable);
            w.WriteBoolean("custom", obj.Custom);
            w.WriteBoolean("customSetting", obj.CustomSetting);
            w.WriteBoolean("deletable", obj.Deletable);
            w.WriteBoolean("deprecatedAndHidden", obj.DeprecatedAndHidden);
            w.WriteBoolean("feedEnabled", false);
            w.WriteString("keyPrefix", obj.KeyPrefix);
            w.WriteString("label", obj.Label);
            w.WriteString("labelPlural", obj.LabelPlural);
            w.WriteBoolean("layoutable", obj.Layoutable);
            w.WriteBoolean("mergeable", false);
            w.WriteBoolean("mruEnabled", false);
            w.WriteString("name", obj.Name);
            w.WriteBoolean("queryable", obj.Queryable);
            w.WriteBoolean("replicateable", true);
            w.WriteBoolean("retrieveable", true);
            w.WriteBoolean("searchable", obj.Searchable);
            w.WriteBoolean("triggerable", true);
            w.WriteBoolean("undeletable", obj.Deletable);
            w.WriteBoolean("updateable", obj.Updateable);
            w.WriteStartObject("urls");
            w.WriteString("sobject", $"/services/data/v{ApiVersion}/sobjects/{obj.Name}");
            w.WriteString("describe", $"/services/data/v{ApiVersion}/sobjects/{obj.Name}/describe");
            w.WriteString("rowTemplate", $"/services/data/v{ApiVersion}/sobjects/{obj.Name}/{{ID}}");
            w.WriteEndObject();
        }

        static void WriteNullableString(Utf8JsonWriter w, string name, string? value)
        {
            if (value == null) w.WriteNull(name);
            else w.WriteString(name, value);
        }

        void WriteDescribe(Utf8JsonWriter w, MockObject obj)
        {
            w.WriteStartObject();
            WriteObjectSummary(w, obj);
            w.WriteStartArray("childRelationships");
            foreach (var child in _store.Objects)
            {
                foreach (var field in child.Fields.Where(f => f.Type == MockFieldType.Reference && f.ReferenceTo.Contains(obj.Name, StringComparer.OrdinalIgnoreCase)))
                {
                    w.WriteStartObject();
                    w.WriteBoolean("cascadeDelete", !field.Nillable && !field.IsSystem);
                    w.WriteString("childSObject", child.Name);
                    w.WriteString("field", field.Name);
                    w.WriteNull("relationshipName");
                    w.WriteEndObject();
                }
            }
            w.WriteEndArray();
            w.WriteStartArray("fields");
            foreach (var field in obj.Fields) WriteFieldDescribe(w, field);
            w.WriteEndArray();
            w.WriteStartArray("recordTypeInfos");
            w.WriteEndArray();
            w.WriteEndObject();
        }

        static void WriteFieldDescribe(Utf8JsonWriter w, MockField f)
        {
            w.WriteStartObject();
            w.WriteBoolean("aggregatable", f.Aggregatable);
            w.WriteBoolean("autoNumber", f.AutoNumber);
            w.WriteNumber("byteLength", f.IsText ? f.Length * 3 : 0);
            w.WriteBoolean("calculated", f.Calculated);
            WriteNullableString(w, "calculatedFormula", f.Formula?.ToFormulaText());
            w.WriteBoolean("cascadeDelete", false);
            w.WriteBoolean("caseSensitive", f.CaseSensitive);
            WriteNullableString(w, "compoundFieldName", f.CompoundFieldName);
            w.WriteBoolean("createable", f.Createable);
            w.WriteBoolean("custom", f.Custom);
            if (f.DefaultBoolean is { } b) w.WriteBoolean("defaultValue", b);
            else w.WriteNull("defaultValue");
            w.WriteBoolean("defaultedOnCreate", f.DefaultedOnCreate);
            w.WriteBoolean("dependentPicklist", false);
            w.WriteBoolean("deprecatedAndHidden", false);
            w.WriteNumber("digits", f.Digits);
            w.WriteBoolean("encrypted", f.Type == MockFieldType.EncryptedString);
            w.WriteBoolean("externalId", f.ExternalId);
            WriteNullableString(w, "extraTypeInfo", f.ExtraTypeInfo);
            w.WriteBoolean("filterable", f.Filterable);
            w.WriteBoolean("groupable", f.Groupable);
            w.WriteBoolean("htmlFormatted", f.HtmlFormatted);
            w.WriteBoolean("idLookup", f.Type == MockFieldType.Id || f.ExternalId || f.NameField);
            w.WriteNull("inlineHelpText");
            w.WriteString("label", f.Label);
            w.WriteNumber("length", f.Length);
            w.WriteString("name", f.Name);
            w.WriteBoolean("nameField", f.NameField);
            w.WriteBoolean("namePointing", f.IsPolymorphic);
            w.WriteBoolean("nillable", f.Nillable);
            w.WriteBoolean("permissionable", !f.IsSystem && f.Nillable);
            w.WriteStartArray("picklistValues");
            foreach (var p in f.PicklistValues)
            {
                w.WriteStartObject();
                w.WriteBoolean("active", p.Active);
                w.WriteBoolean("defaultValue", p.DefaultValue);
                w.WriteString("label", p.Label);
                w.WriteNull("validFor");
                w.WriteString("value", p.Value);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteBoolean("polymorphicForeignKey", f.IsPolymorphic);
            w.WriteNumber("precision", f.Precision);
            w.WriteStartArray("referenceTo");
            foreach (var r in f.ReferenceTo) w.WriteStringValue(r);
            w.WriteEndArray();
            WriteNullableString(w, "relationshipName", f.RelationshipName);
            w.WriteNull("relationshipOrder");
            w.WriteBoolean("restrictedDelete", false);
            w.WriteBoolean("restrictedPicklist", f.RestrictedPicklist);
            w.WriteNumber("scale", f.Scale);
            w.WriteString("soapType", f.SoapType);
            w.WriteBoolean("sortable", f.Sortable);
            w.WriteString("type", f.TypeName);
            w.WriteBoolean("unique", f.Unique);
            w.WriteBoolean("updateable", f.Updateable);
            w.WriteEndObject();
        }

        static readonly Regex DescribeUrl = new(@"^(?:/services/data/)?v(\d+\.\d+)/sobjects/([A-Za-z0-9_]+)/describe/?$", RegexOptions.CultureInvariant);

        MockResponse Batch(MockRequest request)
        {
            CheckJsonContentType(request);
            using var document = ParseBody(request);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("batchRequests", out var items) || items.ValueKind != JsonValueKind.Array)
                throw new MockApiException(400, "JSON_PARSER_ERROR", "The request body must be an object with batchRequests.");
            foreach (var p in root.EnumerateObject())
            {
                if (p.Name is not ("batchRequests" or "haltOnError")) throw MockApiException.NotSent($"the key '{p.Name}' of composite/batch");
            }
            var haltOnError = root.TryGetProperty("haltOnError", out var halt) && halt.ValueKind == JsonValueKind.True;
            var requests = items.EnumerateArray().ToList();
            if (requests.Count == 0) throw new MockApiException(400, "INVALID_BATCH_REQUEST", "batchRequests must contain at least one request");
            if (requests.Count > MaxBatchRequests)
                throw new MockApiException(400, "INVALID_BATCH_REQUEST", $"A batch cannot contain more than {MaxBatchRequests.ToString(CultureInfo.InvariantCulture)} requests");

            var parsed = new List<(string Version, string Object)>();
            foreach (var item in requests)
            {
                if (item.ValueKind != JsonValueKind.Object) throw new MockApiException(400, "JSON_PARSER_ERROR", "Each batch request must be an object.");
                foreach (var p in item.EnumerateObject())
                {
                    if (p.Name is not ("method" or "url")) throw MockApiException.NotSent($"the key '{p.Name}' of a batch request");
                }
                var method = item.TryGetProperty("method", out var m) ? m.GetString() : null;
                var url = item.TryGetProperty("url", out var u) ? u.GetString() : null;
                if (method != "GET") throw MockApiException.NotSent($"the batch request method '{method}' (only GET of describe)");
                var match = url == null ? null : DescribeUrl.Match(url);
                if (match is not { Success: true }) throw MockApiException.NotSent($"the batch request url '{url}' (only vXX.X/sobjects/{{Object}}/describe)");
                parsed.Add((match.Groups[1].Value, match.Groups[2].Value));
            }

            var results = new List<(int Status, Action<Utf8JsonWriter> Write)>();
            var halted = false;
            foreach (var (version, name) in parsed)
            {
                if (halted)
                {
                    results.Add((412, w => WriteErrorArray(w, "BATCH_PROCESSING_HALTED", "Batch processing halted per request", Array.Empty<string>())));
                    continue;
                }
                var obj = version == ApiVersion ? _store.FindObject(name) : null;
                (int, Action<Utf8JsonWriter>) result;
                if (obj == null)
                    result = (404, w => WriteErrorArray(w, "NOT_FOUND", "The requested resource does not exist", Array.Empty<string>()));
                else if (obj.DescribeErrorStatus is { } status)
                    result = (status, w => WriteErrorArray(w, status switch { 404 => "NOT_FOUND", 403 => "INSUFFICIENT_ACCESS_OR_READONLY", _ => "UNKNOWN_EXCEPTION" },
                        status == 404 ? "The requested resource does not exist" : $"Describe of {obj.Name} failed (injected by the mock).", Array.Empty<string>()));
                else
                    result = (200, w => WriteDescribe(w, obj));
                results.Add(result);
                if (result.Item1 != 200 && haltOnError) halted = true;
            }
            return Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteBoolean("hasErrors", results.Any(e => e.Status != 200));
                w.WriteStartArray("results");
                foreach (var (status, write) in results)
                {
                    w.WriteStartObject();
                    w.WriteNumber("statusCode", status);
                    w.WritePropertyName("result");
                    write(w);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
        }

        // ---------------------------------------------------------------- 照会

        MockResponse Query(MockRequest request)
        {
            foreach (var (key, _) in request.Query)
            {
                if (key != "q") throw MockApiException.NotSent($"the query parameter '{key}'");
            }
            if (request.Header("Sforce-Query-Options") != null) throw MockApiException.NotSent("the header Sforce-Query-Options");
            var soql = request.Query.Where(e => e.Key == "q").Select(e => e.Value).LastOrDefault();
            if (string.IsNullOrWhiteSpace(soql)) throw MockApiException.Malformed("A query string has to be specified");

            var result = new SoqlEngine(_store, Options, ApiVersion).Execute(soql);
            if (result.IsCount)
            {
                return Json(200, w =>
                {
                    w.WriteStartObject();
                    w.WriteNumber("totalSize", result.TotalSize);
                    w.WriteBoolean("done", true);
                    if (Options.CountRecordsNull) w.WriteNull("records");
                    else
                    {
                        w.WriteStartArray("records");
                        w.WriteEndArray();
                    }
                    w.WriteEndObject();
                });
            }
            var batch = Math.Max(1, Options.SmallBatch);
            if (result.IsAggregate && result.Records.Count > batch && !Options.AggregateOverflowReturnsNotDone)
                throw new MockApiException(400, "EXCEEDED_ID_LIMIT", AggregateQueryMoreMessage);
            return Page(new Cursor { Records = result.Records, TotalSize = result.TotalSize, AggregateOverflow = result.IsAggregate }, 0, batch);
        }

        MockResponse QueryMore(string locatorAndOffset)
        {
            var dash = locatorAndOffset.LastIndexOf('-');
            Cursor? cursor = null;
            var offset = 0;
            if (dash > 0 && int.TryParse(locatorAndOffset[(dash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out offset))
                _cursors.TryGetValue(locatorAndOffset[..dash], out cursor);
            if (cursor == null || offset <= 0 || offset >= cursor.Records.Count)
                throw new MockApiException(400, "INVALID_QUERY_LOCATOR", "invalid query locator");
            if (cursor.AggregateOverflow) throw new MockApiException(400, "EXCEEDED_ID_LIMIT", AggregateQueryMoreMessage);
            return Page(cursor, offset, Math.Max(1, Options.SmallBatch), locatorAndOffset[..dash]);
        }

        MockResponse Page(Cursor cursor, int offset, int batch, string? locator = null)
        {
            var end = Math.Min(cursor.Records.Count, offset + batch);
            var done = end >= cursor.Records.Count;
            if (!done && locator == null)
            {
                locator = "01gMOCK" + (++_cursorSerial).ToString("D11", CultureInfo.InvariantCulture);
                _cursors[locator] = cursor;
            }
            return Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteNumber("totalSize", cursor.TotalSize);
                w.WriteBoolean("done", done);
                if (!done) w.WriteString("nextRecordsUrl", $"/services/data/v{ApiVersion}/query/{locator}-{end.ToString(CultureInfo.InvariantCulture)}");
                w.WriteStartArray("records");
                for (var i = offset; i < end; i++) w.WriteRawValue(cursor.Records[i], skipInputValidation: true);
                w.WriteEndArray();
                w.WriteEndObject();
            });
        }

        // ---------------------------------------------------------------- 書き込み

        MockObject FindObjectForWrite(string name) => _store.FindObject(name) ?? throw MockApiException.NotFound();

        MockRow FindRowForWrite(MockObject obj, string idText)
        {
            var id = MockValues.NormalizeId(idText) ?? throw new MockApiException(400, "MALFORMED_ID", $"{obj.Label} ID: id value of incorrect type: {idText}", "Id");
            var row = _store.FindRow(id);
            if (row != null && row.Object == obj) return row;
            if (_store.IsDeleted(id)) throw new MockApiException(404, "ENTITY_IS_DELETED", "entity is deleted");
            throw MockApiException.NotFound();
        }

        /// <summary>本文の項目を、列と型の値にする (書けない列はまとめて INVALID_FIELD_FOR_INSERT_UPDATE)。</summary>
        List<(MockField, object?)> ReadValues(MockObject obj, MockRequest request, bool create)
        {
            CheckJsonContentType(request);
            using var document = ParseBody(request);
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw new MockApiException(400, "JSON_PARSER_ERROR", "The request body must be a JSON object.");
            var values = new List<(MockField, object?)>();
            var readOnly = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in document.RootElement.EnumerateObject())
            {
                if (p.Name == "attributes") continue;
                if (!seen.Add(p.Name)) throw new MockApiException(400, "JSON_PARSER_ERROR", $"Duplicate field: {p.Name}");
                var field = obj.FindField(p.Name) ?? throw new MockApiException(400, "INVALID_FIELD", $"No such column '{p.Name}' on sobject of type {obj.Name}");
                if (field.Type == MockFieldType.Id) throw new MockApiException(400, "INVALID_FIELD", "The Id field should not be specified in the sobject data.");
                if (create ? !field.Createable : !field.Updateable)
                {
                    readOnly.Add(field.Name);
                    continue;
                }
                values.Add((field, MockValues.FromApiJson(field, p.Value)));
            }
            if (readOnly.Count > 0)
                throw new MockApiException(400, "INVALID_FIELD_FOR_INSERT_UPDATE",
                    $"Unable to create/update fields: {string.Join(", ", readOnly)}. Please check the security settings of this field and verify that it is read/write for your profile or permission set.",
                    readOnly.ToArray());
            return values;
        }

        MockResponse Create(MockRequest request, string name)
        {
            var obj = FindObjectForWrite(name);
            if (!obj.Createable) throw new MockApiException(400, "INVALID_TYPE_FOR_OPERATION", $"entity type cannot be inserted: {obj.Name}");
            var values = ReadValues(obj, request, create: true);
            var row = _store.Insert(obj, values, MockWriteMode.Api);
            return Json(201, w =>
            {
                w.WriteStartObject();
                w.WriteString("id", row.Id);
                w.WriteBoolean("success", true);
                w.WriteStartArray("errors");
                w.WriteEndArray();
                w.WriteEndObject();
            });
        }

        MockResponse Update(MockRequest request, string name, string idText)
        {
            var obj = FindObjectForWrite(name);
            if (!obj.Updateable) throw new MockApiException(400, "INVALID_TYPE_FOR_OPERATION", $"entity type cannot be updated: {obj.Name}");
            foreach (var header in new[] { "If-Match", "If-None-Match", "If-Modified-Since" })
            {
                if (request.Header(header) != null) throw MockApiException.NotSent($"the header {header}");
            }
            var row = FindRowForWrite(obj, idText);
            if (request.Header("If-Unmodified-Since") is { } since)
            {
                if (!DateTime.TryParseExact(since, "r", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var limit))
                    throw new MockApiException(400, "INVALID_HEADER_TYPE", $"Invalid If-Unmodified-Since header: {since} (use the RFC 1123 format)");
                var field = obj.FindField(Options.PreconditionUsesSystemModstamp ? "SystemModstamp" : "LastModifiedDate");
                if (field != null && _store.GetValue(row, field) is DateTime modified && modified > DateTime.SpecifyKind(limit, DateTimeKind.Utc))
                    throw new MockApiException(412, "ENTITY_FAILED_IFLASTMODIFIED_ON_UPDATE", "entity failed If-Unmodified-Since test on update");
            }
            var values = ReadValues(obj, request, create: false);
            _store.Update(row, values, MockWriteMode.Api);
            return NoContent();
        }

        MockResponse Delete(string name, string idText)
        {
            var obj = FindObjectForWrite(name);
            if (!obj.Deletable) throw new MockApiException(400, "INVALID_TYPE_FOR_OPERATION", $"entity type cannot be deleted: {obj.Name}");
            var row = FindRowForWrite(obj, idText);
            _store.Delete(row, checkLock: true);
            return NoContent();
        }
    }
}
