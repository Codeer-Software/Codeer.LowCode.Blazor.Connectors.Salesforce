using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Codeer.LowCode.Blazor.Extras.Server.Auth;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Server
{
    /// <summary>
    /// Salesforce のアカウントでのログインの設定。appsettings のセクション名はアプリが決める (Example は "SalesforceLogin")。
    /// データソースの接続文字列 (クライアント資格情報フロー) とは別に書く (同じ外部クライアントアプリケーションを使ってもよい)。
    /// </summary>
    public class SalesforceLoginSettings
    {
        /// <summary>ログイン画面のボタンに出す名前。空なら "Salesforce"。</summary>
        public string DisplayName { get; set; } = string.Empty;

        /// <summary>外部クライアントアプリケーションのコンシューマー鍵。</summary>
        public string ClientId { get; set; } = string.Empty;

        /// <summary>コンシューマーの秘密。appsettings.Development.json / 環境変数に置く (リポジトリには置かない)。</summary>
        public string ClientSecret { get; set; } = string.Empty;

        /// <summary>組織の My Domain の URL (データソースの接続文字列の Url と同じ。例: https://example.my.salesforce.com)。</summary>
        public string Url { get; set; } = string.Empty;

        public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId);
    }

    /// <summary>
    /// Salesforce のアカウントでのログイン (OpenID Connect)。
    /// ユーザー名 (アプリのユーザーと突き合わせる値) は UserInfo の user_id (Salesforce のユーザーの 18 桁の Id)。
    /// ユーザー名 (Username)・メールは変えられるので使わない。sub (ID の URL「…/id/&lt;組織の Id&gt;/&lt;ユーザーの Id&gt;」) は Subject に入れるだけ。
    /// </summary>
    public class SalesforceLoginProvider : OidcLoginProvider
    {
        public const string DefaultName = "Salesforce";

        //UserInfo から ID トークンのクレームに足すもの (ID トークンに同じ名前があればそちらを残す)
        static readonly string[] UserInfoClaims = ["user_id", "organization_id", "preferred_username", "email", "name"];

        public SalesforceLoginProvider(SalesforceLoginSettings settings, string name = DefaultName)
            : base(name, string.IsNullOrWhiteSpace(settings.DisplayName) ? DefaultName : settings.DisplayName,
                  settings.ClientId, settings.ClientSecret, settings.Url.TrimEnd('/'), ["openid", "profile", "email"], string.Empty, []) { }

        /// <summary>
        /// UserInfo は ID トークンの検証の直後 (OnTokenValidated) に自分で読む (Salesforce の ID トークンに user_id が入るとは限らないため)。
        /// ハンドラの GetClaimsFromUserInfoEndpoint は、ユーザーを決める処理 (Extras が OnTokenValidated の後ろで CreateIdentity を呼ぶ) より後に UserInfo を読むので使わない
        /// (使うと user_id が間に合わず、アプリのユーザーにしたプリンシパルに UserInfo のクレームが足される)。
        /// プロバイダのイベントは Extras の処理より先に走る (ExternalLoginAuthentication.ChainEvents)。
        /// </summary>
        public override void Configure(OpenIdConnectOptions options)
        {
            base.Configure(options);
            //認可コードは戻り先のクエリで受ける (ASP.NET Core の既定は form_post。実物の組織でクエリで返ることを確かめた。discovery に response_modes_supported は無く、form_post は試していない)
            options.ResponseMode = OpenIdConnectResponseMode.Query;
            options.GetClaimsFromUserInfoEndpoint = false;
            var tokenValidated = options.Events.OnTokenValidated;
            options.Events.OnTokenValidated = async context =>
            {
                await tokenValidated(context);
                if (context.Result != null) return;
                await AddUserInfoClaimsAsync(context);
            };
        }

        static async Task AddUserInfoClaimsAsync(TokenValidatedContext context)
        {
            var options = context.Options;
            var accessToken = context.TokenEndpointResponse?.AccessToken;
            //アクセストークンか UserInfo の口が無ければ足さない (user_id が無いので CreateIdentity が断る)
            if (string.IsNullOrEmpty(accessToken) || options.ConfigurationManager == null || context.Principal?.Identity is not ClaimsIdentity identity) return;
            var configuration = await options.ConfigurationManager.GetConfigurationAsync(context.HttpContext.RequestAborted);
            if (string.IsNullOrEmpty(configuration.UserInfoEndpoint)) return;

            using var request = new HttpRequestMessage(HttpMethod.Get, configuration.UserInfoEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await options.Backchannel.SendAsync(request, context.HttpContext.RequestAborted);
            //失敗は例外 = ハンドラがログインの失敗にする (ログイン画面に remote_failure で戻る)
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(context.HttpContext.RequestAborted);

            //UserInfo の sub が ID トークンの sub と同じこと (違えば例外)
            options.ProtocolValidator.ValidateUserInfoResponse(new OpenIdConnectProtocolValidationContext
            {
                UserInfoEndpointResponse = body,
                ValidatedIdToken = context.SecurityToken,
            });
            using var document = JsonDocument.Parse(body);
            var issuer = options.ClaimsIssuer ?? context.Scheme.Name;
            foreach (var key in UserInfoClaims)
            {
                if (identity.HasClaim(e => e.Type == key)) continue;
                if (!document.RootElement.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String) continue;
                var text = value.GetString();
                if (!string.IsNullOrEmpty(text)) identity.AddClaim(new Claim(key, text, ClaimValueTypes.String, issuer));
            }
        }

        public override ExternalLoginIdentity? CreateIdentity(ClaimsPrincipal principal, out string error)
        {
            error = string.Empty;
            var subject = principal.FindFirst("sub")?.Value;
            var userId = principal.FindFirst("user_id")?.Value;
            if (!IsUserOf(subject, userId))
            {
                error = ExternalLoginError.InvalidClaims;
                return null;
            }
            return new ExternalLoginIdentity
            {
                Provider = Name,
                Subject = subject!,
                LoginName = userId!,
                Email = principal.FindFirst("email")?.Value,
                DisplayName = principal.FindFirst("name")?.Value,
                Issuer = principal.FindFirst("iss")?.Value,
                Claims = principal,
            };
        }

        /// <summary>
        /// ログアウトはアプリの Cookie を消すだけ (Salesforce のセッションは残る)。
        /// Salesforce のログアウトからアプリのログイン画面に戻るかを実物で確かめていないため。
        /// </summary>
        public override Task<bool> HasIdpSignOutAsync(OpenIdConnectOptions options) => Task.FromResult(false);

        /// <summary>sub (ID の URL) が「…/&lt;user_id&gt;」で終わるか。どちらかが無ければ false。</summary>
        internal static bool IsUserOf(string? subject, string? userId)
            => !string.IsNullOrEmpty(subject) && !string.IsNullOrEmpty(userId) && !userId.Contains('/') &&
               subject.EndsWith("/" + userId, StringComparison.Ordinal);
    }
}
