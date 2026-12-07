using Microsoft.AspNetCore.WebUtilities;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Salesforce.Mock
{
    /// <summary>
    /// OpenID Connect のプロバイダー (Salesforce のアカウントでアプリにログインする)。公開の資料の形に寄せる:
    /// 口は /.well-known/openid-configuration・/services/oauth2/authorize・/services/oauth2/token・/services/oauth2/userinfo・/id/keys、
    /// ID トークンは RS256、sub は ID の URL「&lt;issuer&gt;/id/&lt;組織の Id&gt;/&lt;ユーザーの Id&gt;」、UserInfo に user_id / organization_id など。
    /// ID トークンには user_id を入れない (UserInfo から取る経路を通すため。IdTokenIncludesUserId で入れられる)。
    /// ログイン画面は User の行からログインできる人 (有効・メールがある) を選ぶだけ (パスワードは無い)。
    /// クライアント ID・シークレットは中身を確かめない (空でなければ通す)。iss は要求を受けた URL (discovery の issuer と同じ)。
    /// </summary>
    public sealed partial class MockSalesforce
    {
        /// <summary>組織の Id (トークンの応答の id・ログインの sub と organization_id)。</summary>
        public const string OrganizationId = "00DMOCK000000000001";

        /// <summary>認可の入口。</summary>
        public const string AuthorizePath = "/services/oauth2/authorize";

        /// <summary>認可コードの有効期間。</summary>
        public static readonly TimeSpan AuthorizationCodeLifetime = TimeSpan.FromMinutes(5);

        /// <summary>ID トークンとログインのアクセストークンの有効期間。</summary>
        public static readonly TimeSpan LoginTokenLifetime = TimeSpan.FromHours(1);

        /// <summary>ID トークンにも user_id を入れるか (既定 false = UserInfo だけ)。ID トークンの値が UserInfo で上書きされないことを確かめるときに使う。</summary>
        public bool IdTokenIncludesUserId { get; set; }

        static readonly string[] LoginScopes = { "openid", "profile", "email" };

        //ID トークンの署名の鍵 (インスタンスごとに作る。公開側は /id/keys で返す)
        readonly RSA _signingKey = RSA.Create(2048);
        readonly string _keyId = Base64Url(RandomNumberGenerator.GetBytes(8));
        readonly Dictionary<string, AuthorizationCode> _codes = new(StringComparer.Ordinal);
        //ログインで発行したアクセストークン → ユーザーの Id。UserInfo だけに使える (REST API の _tokens とは別)
        readonly Dictionary<string, (string UserId, DateTime ExpiresAt)> _loginTokens = new(StringComparer.Ordinal);

        sealed class AuthorizationCode
        {
            public string ClientId { get; init; } = string.Empty;
            public string RedirectUri { get; init; } = string.Empty;
            public string CodeChallenge { get; init; } = string.Empty;
            public string? Nonce { get; init; }
            public string UserId { get; init; } = string.Empty;
            public DateTime ExpiresAt { get; init; }
        }

        static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        // ---------------------------------------------------------------- discovery・鍵

        /// <summary>GET /.well-known/openid-configuration。</summary>
        MockResponse OpenIdConfiguration(string baseUrl)
            => Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteString("issuer", baseUrl);
                w.WriteString("authorization_endpoint", baseUrl + AuthorizePath);
                w.WriteString("token_endpoint", baseUrl + "/services/oauth2/token");
                w.WriteString("userinfo_endpoint", baseUrl + "/services/oauth2/userinfo");
                w.WriteString("jwks_uri", baseUrl + "/id/keys");
                WriteArray(w, "response_types_supported", "code");
                WriteArray(w, "subject_types_supported", "public");
                WriteArray(w, "id_token_signing_alg_values_supported", "RS256");
                WriteArray(w, "scopes_supported", LoginScopes);
                WriteArray(w, "claims_supported", "iss", "sub", "aud", "exp", "iat", "nonce", "at_hash", "user_id", "organization_id", "preferred_username", "name", "email", "email_verified");
                WriteArray(w, "code_challenge_methods_supported", "S256");
                WriteArray(w, "token_endpoint_auth_methods_supported", "client_secret_post", "client_secret_basic");
                w.WriteEndObject();
            });

        static void WriteArray(Utf8JsonWriter w, string name, params string[] values)
        {
            w.WriteStartArray(name);
            foreach (var value in values) w.WriteStringValue(value);
            w.WriteEndArray();
        }

        /// <summary>GET /id/keys (ID トークンの署名を確かめる鍵)。</summary>
        MockResponse SigningKeys()
        {
            var parameters = _signingKey.ExportParameters(false);
            return Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteStartArray("keys");
                w.WriteStartObject();
                w.WriteString("kty", "RSA");
                w.WriteString("use", "sig");
                w.WriteString("alg", "RS256");
                w.WriteString("kid", _keyId);
                w.WriteString("n", Base64Url(parameters.Modulus!));
                w.WriteString("e", Base64Url(parameters.Exponent!));
                w.WriteEndObject();
                w.WriteEndArray();
                w.WriteEndObject();
            });
        }

        // ---------------------------------------------------------------- 認可 (ログイン画面)

        /// <summary>ログイン画面に出すユーザー (User の行のうち、有効でメールがある人)。</summary>
        public List<(string Id, string Name, string Email)> GetLoginUsers()
        {
            lock (_lock)
            {
                var obj = _store.FindObject("User");
                if (obj?.FindField("Email") is not { } email) return new();
                var name = obj.FindField("Name");
                var active = obj.FindField("IsActive");
                var list = new List<(string, string, string)>();
                foreach (var row in _store.Rows(obj))
                {
                    if (_store.GetValue(row, email) is not string mail || mail.Length == 0) continue;
                    if (active != null && _store.GetValue(row, active) is false) continue;
                    list.Add((row.Id, name == null ? row.Id : _store.GetValue(row, name) as string ?? row.Id, mail));
                }
                return list;
            }
        }

        /// <summary>
        /// 認可の入口。GET はログイン画面、POST は画面で選んだ結果 (user = ユーザーの Id / cancel)。
        /// 選ばれたら redirect_uri へ code と state を返す (response_mode=form_post なら自動で送る form、それ以外はクエリ)。
        /// </summary>
        MockResponse Authorize(MockRequest request)
        {
            var submitted = request.Method == "POST";
            if (!submitted && request.Method != "GET") return MethodNotAllowed(request.Method, "GET,POST");
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            if (submitted)
            {
                foreach (var (key, value) in QueryHelpers.ParseQuery(request.Body ?? string.Empty)) values[key] = value.ToString();
            }
            else
            {
                foreach (var (key, value) in request.Query) values[key] = value;
            }
            string Get(string key) => values.TryGetValue(key, out var v) ? v : string.Empty;
            var clientId = Get("client_id");
            var redirectUri = Get("redirect_uri");
            var state = Get("state");
            var responseMode = Get("response_mode");

            //戻り先が分からない誤りは画面に出す (戻さない)
            if (string.IsNullOrEmpty(clientId)) return Page(400, "エラー", "<p>client_id がありません。</p>");
            if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var redirect) || (redirect.Scheme != Uri.UriSchemeHttps && redirect.Scheme != Uri.UriSchemeHttp))
                return Page(400, "エラー", "<p>redirect_uri が正しくありません。</p>");

            if (Get("response_type") != "code") return RedirectBack(redirectUri, responseMode, ("error", "unsupported_response_type"), ("state", state));
            var scopes = Get("scope").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (!scopes.Contains("openid")) return RedirectBack(redirectUri, responseMode, ("error", "invalid_scope"), ("error_description", "The scope must contain openid."), ("state", state));
            var unknown = scopes.FirstOrDefault(e => !LoginScopes.Contains(e));
            if (unknown != null) return RedirectBack(redirectUri, responseMode, ("error", "invalid_scope"), ("error_description", $"Unknown scope '{unknown}'."), ("state", state));
            if (string.IsNullOrEmpty(Get("code_challenge")) || Get("code_challenge_method") != "S256")
                return RedirectBack(redirectUri, responseMode, ("error", "invalid_request"), ("error_description", "PKCE (code_challenge with code_challenge_method=S256) is required."), ("state", state));

            var users = GetLoginUsers();
            if (!submitted) return LoginPage(values, users);
            if (values.ContainsKey("cancel")) return RedirectBack(redirectUri, responseMode, ("error", "access_denied"), ("state", state));

            var userId = Get("user");
            if (!users.Any(e => e.Id == userId)) return LoginPage(values, users, "ログインできるユーザーを選んでください。");

            var code = Base64Url(RandomNumberGenerator.GetBytes(32));
            _codes[code] = new AuthorizationCode
            {
                ClientId = clientId,
                RedirectUri = redirectUri,
                CodeChallenge = Get("code_challenge"),
                Nonce = values.TryGetValue("nonce", out var nonce) && nonce.Length != 0 ? nonce : null,
                UserId = userId,
                ExpiresAt = Clock() + AuthorizationCodeLifetime,
            };
            return RedirectBack(redirectUri, responseMode, ("code", code), ("state", state));
        }

        //認可の要求のうち、画面の form に持ち回す項目
        static readonly string[] AuthorizeParameters =
            { "client_id", "redirect_uri", "response_type", "response_mode", "scope", "state", "nonce", "code_challenge", "code_challenge_method" };

        static MockResponse LoginPage(IReadOnlyDictionary<string, string> values, List<(string Id, string Name, string Email)> users, string? error = null)
        {
            var sb = new StringBuilder();
            if (error != null) sb.Append($"<p id=\"error\" style=\"color:#b00020\">{Html(error)}</p>");
            sb.Append("<p>ログインするユーザーを選んでください (モックなのでパスワードはありません)。</p>");
            sb.Append($"<form method=\"post\" action=\"{Html(AuthorizePath)}\">");
            foreach (var key in AuthorizeParameters)
            {
                if (values.TryGetValue(key, out var value)) sb.Append($"<input type=\"hidden\" name=\"{key}\" value=\"{Html(value)}\" />");
            }
            if (users.Count == 0) sb.Append("<p id=\"no-user\">ログインできるユーザーがいません (データの User に、有効でメールがある行が要ります)。</p>");
            sb.Append("<ul style=\"list-style:none;padding:0\">");
            foreach (var (id, name, email) in users)
            {
                sb.Append($"<li style=\"margin:6px 0\"><button type=\"submit\" id=\"user-{Html(id)}\" name=\"user\" value=\"{Html(id)}\">{Html(name)} ({Html(email)})</button></li>");
            }
            sb.Append("</ul>");
            sb.Append("<button type=\"submit\" id=\"cancel\" name=\"cancel\" value=\"1\">キャンセル</button>");
            sb.Append("</form>");
            return Page(200, "Salesforce (モック) にログイン", sb.ToString());
        }

        static MockResponse RedirectBack(string redirectUri, string responseMode, params (string Key, string Value)[] parameters)
        {
            var values = parameters.Where(e => !string.IsNullOrEmpty(e.Value)).ToList();
            if (responseMode == "form_post")
            {
                var sb = new StringBuilder();
                sb.Append($"<form method=\"post\" action=\"{Html(redirectUri)}\">");
                foreach (var (key, value) in values) sb.Append($"<input type=\"hidden\" name=\"{key}\" value=\"{Html(value)}\" />");
                sb.Append("<noscript><button type=\"submit\">続ける</button></noscript></form>");
                sb.Append("<script>document.forms[0].submit();</script>");
                return Page(200, "Salesforce (モック)", sb.ToString());
            }
            var query = string.Join("&", values.Select(e => $"{e.Key}={Uri.EscapeDataString(e.Value)}"));
            var response = new MockResponse { Status = 302 };
            response.Headers["Location"] = redirectUri + (redirectUri.Contains('?') ? "&" : "?") + query;
            return response;
        }

        static MockResponse Page(int status, string title, string body)
            => new()
            {
                Status = status,
                ContentType = "text/html",
                Body = $"<!DOCTYPE html><html lang=\"ja\"><head><meta charset=\"utf-8\" /><title>{Html(title)}</title></head>" +
                       $"<body style=\"font-family:sans-serif;margin:32px\"><h1 style=\"font-size:1.3rem\">{Html(title)}</h1>{body}</body></html>",
            };

        static string Html(string text) => WebUtility.HtmlEncode(text);

        // ---------------------------------------------------------------- トークン (authorization_code)

        /// <summary>
        /// 認可コードをトークンにする。クライアントは form の client_id / client_secret か Authorization: Basic (どちらも中身は問わず空でなければよい)。
        /// コードは 1 回だけ・期限つき。redirect_uri とクライアント ID は認可の要求と同じこと。PKCE (S256) の code_verifier を確かめる。
        /// </summary>
        MockResponse AuthorizationCodeToken(MockRequest request, IReadOnlyDictionary<string, string> form)
        {
            string Get(string key) => form.TryGetValue(key, out var v) ? v : string.Empty;

            var clientId = Get("client_id");
            var clientSecret = Get("client_secret");
            const string basic = "Basic ";
            var authorization = request.Header("Authorization");
            if (authorization != null && authorization.StartsWith(basic, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var pair = Encoding.UTF8.GetString(Convert.FromBase64String(authorization[basic.Length..].Trim()));
                    var colon = pair.IndexOf(':');
                    if (0 <= colon)
                    {
                        clientId = Uri.UnescapeDataString(pair[..colon]);
                        clientSecret = Uri.UnescapeDataString(pair[(colon + 1)..]);
                    }
                }
                catch (FormatException) { }
            }
            if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(clientSecret)) return OAuthError("invalid_client", "invalid client credentials");

            //使ったコードは消す (失敗しても 2 回目は通らない)
            if (!_codes.Remove(Get("code"), out var code) || code.ExpiresAt <= Clock()) return OAuthError("invalid_grant", "invalid authorization code");
            if (code.ClientId != clientId) return OAuthError("invalid_grant", "authorization code was issued to another client");
            if (code.RedirectUri != Get("redirect_uri")) return OAuthError("redirect_uri_mismatch", "redirect_uri must match configuration");
            var verifier = Get("code_verifier");
            if (string.IsNullOrEmpty(verifier) || Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))) != code.CodeChallenge)
                return OAuthError("invalid_grant", "invalid code verifier");

            var accessToken = $"{OrganizationId}!login.{Convert.ToHexString(RandomNumberGenerator.GetBytes(16))}";
            _loginTokens[accessToken] = (code.UserId, Clock() + LoginTokenLifetime);
            var instance = InstanceUrl is { Length: > 0 } url ? url : request.BaseUrl;
            var idToken = CreateIdToken(request.BaseUrl, clientId, code, accessToken);
            return Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteString("access_token", accessToken);
                w.WriteString("signature", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
                w.WriteString("scope", "openid profile email");
                w.WriteString("id_token", idToken);
                w.WriteString("instance_url", instance);
                w.WriteString("id", IdentityUrl(request.BaseUrl, code.UserId));
                w.WriteString("token_type", "Bearer");
                w.WriteString("issued_at", new DateTimeOffset(Clock()).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
                w.WriteEndObject();
            });
        }

        /// <summary>ID の URL (ID トークン・UserInfo の sub)。</summary>
        static string IdentityUrl(string issuer, string userId) => $"{issuer}/id/{OrganizationId}/{userId}";

        //ID トークン (RS256)。at_hash = アクセストークンの SHA-256 の前半 16 バイト (OIDC Core 3.3.2.11)
        string CreateIdToken(string issuer, string clientId, AuthorizationCode code, string accessToken)
        {
            var now = new DateTimeOffset(DateTime.SpecifyKind(Clock(), DateTimeKind.Utc)).ToUnixTimeSeconds();
            var header = JsonBytes(w =>
            {
                w.WriteStartObject();
                w.WriteString("alg", "RS256");
                w.WriteString("typ", "JWT");
                w.WriteString("kid", _keyId);
                w.WriteEndObject();
            });
            var payload = JsonBytes(w =>
            {
                w.WriteStartObject();
                w.WriteString("iss", issuer);
                w.WriteString("sub", IdentityUrl(issuer, code.UserId));
                w.WriteString("aud", clientId);
                w.WriteNumber("iat", now);
                w.WriteNumber("exp", now + (long)LoginTokenLifetime.TotalSeconds);
                if (code.Nonce != null) w.WriteString("nonce", code.Nonce);
                w.WriteString("at_hash", Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(accessToken))[..16]));
                if (IdTokenIncludesUserId) w.WriteString("user_id", code.UserId);
                w.WriteEndObject();
            });
            var signingInput = Base64Url(header) + "." + Base64Url(payload);
            var signature = _signingKey.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return signingInput + "." + Base64Url(signature);
        }

        static byte[] JsonBytes(Action<Utf8JsonWriter> write)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream)) write(writer);
            return stream.ToArray();
        }

        // ---------------------------------------------------------------- UserInfo

        /// <summary>GET /services/oauth2/userinfo (ログインで発行したアクセストークン)。トークンが無い・切れたら 401 (形はモックが決めたもの)。</summary>
        MockResponse UserInfo(MockRequest request)
        {
            if (request.Method != "GET") return MethodNotAllowed(request.Method, "GET");
            var header = request.Header("Authorization");
            const string prefix = "Bearer ";
            var token = header != null && header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? header[prefix.Length..].Trim() : string.Empty;
            if (!_loginTokens.TryGetValue(token, out var entry) || entry.ExpiresAt <= Clock())
            {
                var response = Json(401, w => { w.WriteStartObject(); w.WriteString("error", "invalid_token"); w.WriteString("error_description", "Bad_OAuth_Token"); w.WriteEndObject(); });
                response.Headers["WWW-Authenticate"] = "Bearer error=\"invalid_token\"";
                return response;
            }
            var obj = _store.GetObject("User");
            var row = _store.FindRow(entry.UserId);
            string? Text(string field) => row != null && obj.FindField(field) is { } f ? _store.GetValue(row, f) as string : null;
            var email = Text("Email");
            return Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteString("sub", IdentityUrl(request.BaseUrl, entry.UserId));
                w.WriteString("user_id", entry.UserId);
                w.WriteString("organization_id", OrganizationId);
                //モックの User にはユーザー名 (Username) の項目が無いので、メールをユーザー名にする
                if (email != null) w.WriteString("preferred_username", email);
                if (Text("Name") is { } name) w.WriteString("name", name);
                if (email != null) w.WriteString("email", email);
                if (email != null) w.WriteBoolean("email_verified", true);
                w.WriteEndObject();
            });
        }
    }
}
