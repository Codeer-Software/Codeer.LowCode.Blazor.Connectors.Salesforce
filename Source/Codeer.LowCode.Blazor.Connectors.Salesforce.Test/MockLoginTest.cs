using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.Repository.Design;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Salesforce.Mock;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>
    /// Salesforce のアカウントでのログインをモックの OpenID Connect で通す。
    /// アプリ側は ASP.NET Core の OpenID Connect と Extras の外部ログインの結線 (AddExternalLogins) にプロバイダを載せたもの (ブラウザの代わりに要求を順に送る)。
    /// 確かめること: ID トークンに無い user_id を UserInfo から取ってユーザー名にできる (Extras がユーザーを決める前に)・
    /// ユーザーモジュールを Salesforce の User にしたとき (方式 2) にログインの仕組み (LoginAccountStore) がコネクター経由で行を読める。
    /// 断る側: UserInfo の sub / user_id の食い違い・UserInfo の失敗・キャンセルはログイン画面に戻り、Cookie は出ない (UserInfo の応答は UserInfoReplacer で差し替える)。
    /// </summary>
    public class MockLoginTest
    {
        const string AppBase = "https://app.example.com";

        MockHarness _h = null!;
        WebApplication? _app;
        HttpClient? _appClient;
        HttpClient _mockClient = null!;
        UserInfoReplacer _userInfo = null!;
        readonly List<ExternalLoginIdentity> _identities = new();
        readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);

        [SetUp]
        public async Task SetUp()
        {
            _identities.Clear();
            _cookies.Clear();
            _app = null;
            _appClient = null;
            _h = await MockHarness.StartAsync();
            _mockClient = new HttpClient(_h.Handler, false) { BaseAddress = new Uri(MockHarness.Url) };
            _userInfo = new UserInfoReplacer { InnerHandler = _h.Handler };
        }

        //アプリからモックへの要求 (discovery・トークン・UserInfo) の間に入り、UserInfo の応答だけをテストごとに差し替える
        sealed class UserInfoReplacer : DelegatingHandler
        {
            public Func<HttpResponseMessage, Task<HttpResponseMessage>>? Replace { get; set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var response = await base.SendAsync(request, cancellationToken);
                if (Replace == null || request.RequestUri?.AbsolutePath != "/services/oauth2/userinfo") return response;
                return await Replace(response);
            }
        }

        //UserInfo の本文 (モックが返したもの) を書き換える
        void EditUserInfo(Action<JsonObject> edit)
            => _userInfo.Replace = async response =>
            {
                var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
                response.Dispose();
                edit(body);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
            };

        //ログインが失敗してログイン画面に戻ったこと (Cookie は出ない)
        async Task AssertLoginFailedAsync(HttpResponseMessage callback, string error)
        {
            Assert.That(callback.StatusCode, Is.EqualTo(HttpStatusCode.Redirect), await callback.Content.ReadAsStringAsync());
            Assert.That(callback.Headers.Location!.OriginalString, Does.Contain("login.html?error=" + error));
            using var me = await AppGetAsync("/me");
            Assert.That(me.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        [TearDown]
        public async Task TearDown()
        {
            _appClient?.Dispose();
            if (_app != null)
            {
                await _app.StopAsync();
                await _app.DisposeAsync();
            }
            _mockClient.Dispose();
            await _h.DisposeAsync();
            //中のモックのハンドラーも一緒に破棄する (ハーネスの後なので二重の破棄になっても害は無い)
            _userInfo.Dispose();
        }

        //Salesforce の User のモジュール (Example の SalesforceUser と同じ形。ログイン ID = メール、外部ログイン名 = Id、表示名 = 氏名。パスワード・有効フラグ・セッションの印なし)
        static (ModuleDesign Module, LoginAccountContractFieldDesign Contract) SalesforceUser()
        {
            var module = new ModuleDesign { Name = "SalesforceUser", DataSourceName = TestConnections.DataSourceName, DbTable = "User" };
            module.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            module.Fields.Add(new TextFieldDesign { Name = "表示名", DbColumn = "Name" });
            module.Fields.Add(new TextFieldDesign { Name = "メール", DbColumn = "Email" });
            var contract = new LoginAccountContractFieldDesign { Name = "LoginAccount", LoginName = "メール", ExternalLoginName = "Id", DisplayName = "表示名" };
            module.Fields.Add(contract);
            return (module, contract);
        }

        LoginAccountStore CreateStore()
        {
            var (module, contract) = SalesforceUser();
            return new LoginAccountStore(module, contract, _h.Accessor);
        }

        //ログインした人を User の行に解決する (Example の ExternalLoginUserResolver と同じ: 外部ログイン名 = ユーザー名で探す)
        sealed class Resolver : IExternalLoginUserResolver
        {
            readonly MockLoginTest _test;
            public Resolver(MockLoginTest test) => _test = test;

            public async Task<ExternalLoginUser?> ResolveAsync(ExternalLoginIdentity identity)
            {
                lock (_test._identities) _test._identities.Add(identity);
                var account = await _test.CreateStore().FindByExternalLoginNameAsync(identity.LoginName);
                return account == null ? null : new ExternalLoginUser(account.UserId, account.DisplayName, account.SessionStamp);
            }
        }

        //アプリ: Cookie 認証 + Extras の外部ログイン (SalesforceLoginProvider)。/login で Salesforce へ、ログインできたら /me が名前を返す
        async Task StartAppAsync()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddDistributedMemoryCache();
            builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                .AddCookie()
                .AddExternalLogins(new[] { new SalesforceLoginProvider(new SalesforceLoginSettings { ClientId = "login-client", ClientSecret = "login-secret", Url = MockHarness.Url + "/" }) });
            //モックは同じプロセスの中 (http)。discovery・トークン・UserInfo はモックのハンドラーで送る
            builder.Services.Configure<OpenIdConnectOptions>(ExternalLoginService.SchemeOf(SalesforceLoginProvider.DefaultName), o =>
            {
                o.RequireHttpsMetadata = false;
                o.BackchannelHttpHandler = _userInfo;
            });
            builder.Services.AddSingleton<IExternalLoginUserResolver>(new Resolver(this));
            _app = builder.Build();
            _app.UseAuthentication();
            _app.MapGet("/login", () => Results.Challenge(new AuthenticationProperties { RedirectUri = "/me" }, new[] { ExternalLoginService.SchemeOf(SalesforceLoginProvider.DefaultName) }));
            _app.MapGet("/me", (HttpContext context) => context.User.Identity?.IsAuthenticated == true ? Results.Text(context.User.Identity.Name ?? string.Empty) : Results.Unauthorized());
            await _app.StartAsync();
            _appClient = new HttpClient(_app.GetTestServer().CreateHandler(), false) { BaseAddress = new Uri(AppBase) };
        }

        //アプリへの要求 (Cookie を持ち回す。リダイレクトは追わない)
        async Task<HttpResponseMessage> AppGetAsync(string pathAndQuery)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, pathAndQuery);
            if (_cookies.Count > 0) request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(e => $"{e.Key}={e.Value}")));
            var response = await _appClient!.SendAsync(request);
            if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
            {
                foreach (var setCookie in setCookies)
                {
                    var pair = setCookie.Split(';')[0].Split('=', 2);
                    if (setCookie.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase)) _cookies.Remove(pair[0]);
                    else _cookies[pair[0]] = pair[1];
                }
            }
            return response;
        }

        //アプリの /login → モックの認可の画面でユーザーを選ぶ (cancel ならキャンセル) → アプリのコールバック。コールバックの応答を返す
        async Task<HttpResponseMessage> LoginAsync(string userId, bool cancel = false)
        {
            using var challenge = await AppGetAsync("/login");
            Assert.That(challenge.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            var authorize = challenge.Headers.Location!;
            Assert.That(authorize.AbsolutePath, Is.EqualTo(MockSalesforce.AuthorizePath));
            var parameters = authorize.Query.TrimStart('?').Split('&').Select(e => e.Split('=', 2)).ToDictionary(e => e[0], e => Uri.UnescapeDataString(e[1]));
            Assert.That(parameters["scope"].Split(' '), Is.EquivalentTo(new[] { "openid", "profile", "email" }));
            Assert.That(parameters["redirect_uri"], Is.EqualTo(AppBase + "/signin-salesforce"));
            //認可コードはクエリで受ける (response_mode を送らない = コードのフローの既定のクエリ。form_post にしない)
            Assert.That(parameters.ContainsKey("response_mode"), Is.False);

            //ログイン画面 (GET) に選べるユーザーが出る
            var page = await _mockClient.GetStringAsync(authorize.PathAndQuery);
            Assert.That(page, Does.Contain($"id=\"user-{userId}\""));

            var form = new Dictionary<string, string>(parameters);
            if (cancel) form["cancel"] = "1";
            else form["user"] = userId;
            using var selected = await _mockClient.PostAsync(MockSalesforce.AuthorizePath, new FormUrlEncodedContent(form));
            Assert.That(selected.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            var callback = selected.Headers.Location!;
            Assert.That(callback.GetLeftPart(UriPartial.Path), Is.EqualTo(AppBase + "/signin-salesforce"));
            return await AppGetAsync(callback.PathAndQuery);
        }

        [Test]
        public async Task UserInfoのuser_idでSalesforceのユーザーとしてログインできる()
        {
            await StartAppAsync();
            var yamada = _h.Mock.GetId("yamada");
            using var response = await LoginAsync(yamada);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Redirect), await response.Content.ReadAsStringAsync());
            Assert.That(response.Headers.Location!.OriginalString, Is.EqualTo("/me"));

            //Extras に渡った本人: ユーザー名は user_id (UserInfo から)・sub は ID の URL
            var identity = _identities.Single();
            Assert.That((identity.Provider, identity.LoginName, identity.Subject, identity.Email, identity.DisplayName, identity.Issuer),
                Is.EqualTo(("Salesforce", yamada, $"{MockHarness.Url}/id/{MockSalesforce.OrganizationId}/{yamada}", "taro.yamada@example.com", "山田 太郎", MockHarness.Url)));
            Assert.That(identity.Claims.FindFirst("organization_id")?.Value, Is.EqualTo(MockSalesforce.OrganizationId));

            //ID トークンに user_id は無い (UserInfo を読んで足した)
            var token = _h.Mock.Requests.Single(e => e.Path == "/services/oauth2/token");
            Assert.That(token.Body, Does.Contain("grant_type=authorization_code").And.Contain("code_verifier="));
            Assert.That(_h.Mock.Requests.Count(e => e.Path == "/services/oauth2/userinfo"), Is.EqualTo(1));

            //アプリのユーザー (User の行) として Cookie でログインしている
            using var me = await AppGetAsync("/me");
            Assert.That((me.StatusCode, await me.Content.ReadAsStringAsync()), Is.EqualTo((HttpStatusCode.OK, "山田 太郎")));
        }

        [Test]
        public async Task UserInfoが別のユーザーのsubを返すとremote_failureで戻りユーザーを解決しない()
        {
            await StartAppAsync();
            var sato = _h.Mock.GetId("sato");
            EditUserInfo(body =>
            {
                body["sub"] = $"{MockHarness.Url}/id/{MockSalesforce.OrganizationId}/{sato}";
                body["user_id"] = sato;
            });
            using var callback = await LoginAsync(_h.Mock.GetId("yamada"));
            await AssertLoginFailedAsync(callback, ExternalLoginError.RemoteFailure);
            Assert.That(_identities, Is.Empty);
        }

        [Test]
        public async Task subは合っていてもuser_idが別人ならinvalid_claimsで戻る()
        {
            await StartAppAsync();
            var sato = _h.Mock.GetId("sato");
            EditUserInfo(body => body["user_id"] = sato);
            using var callback = await LoginAsync(_h.Mock.GetId("yamada"));
            await AssertLoginFailedAsync(callback, ExternalLoginError.InvalidClaims);
            Assert.That(_identities, Is.Empty);
        }

        [Test]
        public async Task UserInfoが401ならremote_failureで戻る()
        {
            await StartAppAsync();
            _userInfo.Replace = response =>
            {
                response.Dispose();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent("{\"error\":\"invalid_token\"}", System.Text.Encoding.UTF8, "application/json"),
                });
            };
            using var callback = await LoginAsync(_h.Mock.GetId("yamada"));
            await AssertLoginFailedAsync(callback, ExternalLoginError.RemoteFailure);
            Assert.That(_identities, Is.Empty);
        }

        [Test]
        public async Task IDトークンのuser_idはUserInfoの別の値で上書きされない()
        {
            await StartAppAsync();
            _h.Mock.IdTokenIncludesUserId = true;
            var yamada = _h.Mock.GetId("yamada");
            //sub は本人のまま、user_id だけ別人を返す。ID トークンの user_id (本人) が残るのでログインできる
            EditUserInfo(body => body["user_id"] = _h.Mock.GetId("sato"));
            using var response = await LoginAsync(yamada);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Redirect), await response.Content.ReadAsStringAsync());
            Assert.That(response.Headers.Location!.OriginalString, Is.EqualTo("/me"));
            var identity = _identities.Single();
            Assert.That(identity.LoginName, Is.EqualTo(yamada));
            Assert.That(identity.Claims.FindAll("user_id").Select(e => e.Value), Is.EqualTo(new[] { yamada }));
            using var me = await AppGetAsync("/me");
            Assert.That((me.StatusCode, await me.Content.ReadAsStringAsync()), Is.EqualTo((HttpStatusCode.OK, "山田 太郎")));
        }

        [Test]
        public async Task モックのログイン画面でキャンセルするとremote_failureで戻る()
        {
            await StartAppAsync();
            using var callback = await LoginAsync(_h.Mock.GetId("yamada"), cancel: true);
            Assert.That(_h.Mock.Requests.Any(e => e.Path == "/services/oauth2/token"), Is.False);
            await AssertLoginFailedAsync(callback, ExternalLoginError.RemoteFailure);
            Assert.That(_identities, Is.Empty);
        }

        [Test]
        public async Task ログインの仕組みが読めないユーザーはuser_not_registeredで戻る()
        {
            await StartAppAsync();
            //モックの画面で選んだ後・アプリに戻る前に、そのユーザーの行を消す (UserInfo は答えるが、ログインの仕組みは行を読めない)
            var sato = _h.Mock.GetId("sato");
            using var challenge = await AppGetAsync("/login");
            var authorize = challenge.Headers.Location!;
            var parameters = authorize.Query.TrimStart('?').Split('&').Select(e => e.Split('=', 2)).ToDictionary(e => e[0], e => Uri.UnescapeDataString(e[1]));
            var form = new Dictionary<string, string>(parameters) { ["user"] = sato };
            using var selected = await _mockClient.PostAsync(MockSalesforce.AuthorizePath, new FormUrlEncodedContent(form));
            Assert.That(_h.Mock.DeleteRow("User", sato), Is.True);
            using var callback = await AppGetAsync(selected.Headers.Location!.PathAndQuery);
            Assert.That(callback.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(callback.Headers.Location!.OriginalString, Does.Contain("login.html?error=" + ExternalLoginError.UserNotRegistered));
            Assert.That(_identities.Single().LoginName, Is.EqualTo(sato));
        }

        [Test]
        public async Task モックのdiscoveryとIDトークンとUserInfoの形()
        {
            var config = JsonNode.Parse(await _mockClient.GetStringAsync("/.well-known/openid-configuration"))!;
            Assert.That(config["issuer"]!.GetValue<string>(), Is.EqualTo(MockHarness.Url));
            Assert.That(config["authorization_endpoint"]!.GetValue<string>(), Is.EqualTo(MockHarness.Url + "/services/oauth2/authorize"));
            Assert.That(config["token_endpoint"]!.GetValue<string>(), Is.EqualTo(MockHarness.Url + "/services/oauth2/token"));
            Assert.That(config["userinfo_endpoint"]!.GetValue<string>(), Is.EqualTo(MockHarness.Url + "/services/oauth2/userinfo"));
            Assert.That(config["jwks_uri"]!.GetValue<string>(), Is.EqualTo(MockHarness.Url + "/id/keys"));
            Assert.That(config["id_token_signing_alg_values_supported"]!.AsArray().Select(e => e!.GetValue<string>()), Is.EqualTo(new[] { "RS256" }));
            Assert.That(JsonNode.Parse(await _mockClient.GetStringAsync("/id/keys"))!["keys"]!.AsArray(), Has.Count.EqualTo(1));

            //ログイン画面に出るのは有効でメールがあるユーザー (suzuki は無効)
            var users = _h.Mock.GetLoginUsers().Select(e => e.Id).ToList();
            Assert.That(users, Is.EquivalentTo(new[] { _h.Mock.GetId("integration"), _h.Mock.GetId("yamada"), _h.Mock.GetId("sato") }));

            //ID トークンと UserInfo (アプリを通さずに要求を送る)
            var verifier = new string('v', 43);
            var challenge = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var yamada = _h.Mock.GetId("yamada");
            var form = new Dictionary<string, string>
            {
                ["client_id"] = "c", ["redirect_uri"] = AppBase + "/cb", ["response_type"] = "code", ["scope"] = "openid profile email",
                ["state"] = "s", ["nonce"] = "n", ["code_challenge"] = challenge, ["code_challenge_method"] = "S256", ["user"] = yamada,
            };
            using var selected = await _mockClient.PostAsync(MockSalesforce.AuthorizePath, new FormUrlEncodedContent(form));
            var code = Regex.Match(selected.Headers.Location!.Query, "code=([^&]+)").Groups[1].Value;
            using var tokenResponse = await _mockClient.PostAsync("/services/oauth2/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["code"] = Uri.UnescapeDataString(code), ["redirect_uri"] = AppBase + "/cb", ["code_verifier"] = verifier,
                ["client_id"] = "c", ["client_secret"] = "s",
            }));
            var body = JsonNode.Parse(await tokenResponse.Content.ReadAsStringAsync())!;
            Assert.That(tokenResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK), body.ToJsonString());
            var jwt = new JwtSecurityToken(body["id_token"]!.GetValue<string>());
            Assert.That(jwt.Header.Alg, Is.EqualTo("RS256"));
            Assert.That(jwt.Subject, Is.EqualTo($"{MockHarness.Url}/id/{MockSalesforce.OrganizationId}/{yamada}"));
            Assert.That(jwt.Payload.ContainsKey("user_id"), Is.False);

            //ログインのアクセストークンは UserInfo だけに使える (データの API には使えない)
            using var userInfoRequest = new HttpRequestMessage(HttpMethod.Get, "/services/oauth2/userinfo");
            userInfoRequest.Headers.Authorization = new("Bearer", body["access_token"]!.GetValue<string>());
            using var userInfoResponse = await _mockClient.SendAsync(userInfoRequest);
            var userInfo = JsonNode.Parse(await userInfoResponse.Content.ReadAsStringAsync())!;
            Assert.That((userInfo["sub"]!.GetValue<string>(), userInfo["user_id"]!.GetValue<string>(), userInfo["organization_id"]!.GetValue<string>(),
                userInfo["preferred_username"]!.GetValue<string>(), userInfo["email"]!.GetValue<string>(), userInfo["email_verified"]!.GetValue<bool>(), userInfo["name"]!.GetValue<string>()),
                Is.EqualTo((jwt.Subject, yamada, MockSalesforce.OrganizationId, "taro.yamada@example.com", "taro.yamada@example.com", true, "山田 太郎")));
            using var apiRequest = new HttpRequestMessage(HttpMethod.Get, $"/services/data/v{_h.Mock.ApiVersion}/sobjects");
            apiRequest.Headers.Authorization = new("Bearer", body["access_token"]!.GetValue<string>());
            using var apiResponse = await _mockClient.SendAsync(apiRequest);
            Assert.That(apiResponse.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

            //コードは 1 回だけ
            using var again = await _mockClient.PostAsync("/services/oauth2/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["code"] = Uri.UnescapeDataString(code), ["redirect_uri"] = AppBase + "/cb", ["code_verifier"] = verifier,
                ["client_id"] = "c", ["client_secret"] = "s",
            }));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task 外部ログインのユーザーのIdでUserの行に解決できる()
        {
            var store = CreateStore();
            Assert.That((store.HasPassword, store.HasSessionStamp), Is.EqualTo((false, false)));

            var yamada = _h.Mock.GetId("yamada");
            var account = await store.FindByExternalLoginNameAsync(yamada);
            Assert.That((account?.UserId, account?.LoginName, account?.DisplayName, account?.SessionStamp), Is.EqualTo((yamada, "taro.yamada@example.com", "山田 太郎", (string?)null)));
            Assert.That(_h.Mock.Queries.Last(), Does.Contain("FROM User").And.Contain(yamada));
        }

        [Test]
        public async Task 無いユーザーはnull()
        {
            var store = CreateStore();
            Assert.That(await store.FindByExternalLoginNameAsync("005000000000099AAA"), Is.Null);
            Assert.That(await store.FindByExternalLoginNameAsync(""), Is.Null);
            Assert.That(await store.FindByLoginNameAsync("nobody@example.com"), Is.Null);
        }

        [Test]
        public async Task ログインIDでも探せユーザーがいるかを数えられる()
        {
            var store = CreateStore();
            var account = await store.FindByLoginNameAsync("hanako.sato@example.com");
            Assert.That((account?.UserId, account?.DisplayName), Is.EqualTo((_h.Mock.GetId("sato"), "佐藤 花子")));
            Assert.That(await store.AnyAsync(), Is.True);
        }
    }
}
