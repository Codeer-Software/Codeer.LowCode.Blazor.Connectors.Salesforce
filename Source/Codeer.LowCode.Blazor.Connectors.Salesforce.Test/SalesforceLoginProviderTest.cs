using System.Security.Claims;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>Salesforce のログインの本人の決め方: UserInfo の user_id (18 桁の Id)。sub (ID の URL) は「…/user_id」で終わることだけを確かめる。</summary>
    public class SalesforceLoginProviderTest
    {
        const string UserId = "005000000000002AAA";
        const string Subject = "https://example.my.salesforce.com/id/00D000000000001AAA/" + UserId;

        static SalesforceLoginProvider Create(string displayName = "")
            => new(new SalesforceLoginSettings { ClientId = "client", ClientSecret = "secret", Url = "https://example.my.salesforce.com/", DisplayName = displayName });

        static ClaimsPrincipal Principal(params (string Type, string Value)[] claims)
            => new(new ClaimsIdentity(claims.Select(e => new Claim(e.Type, e.Value)), "test"));

        [Test]
        public void user_idがユーザー名になりsubはそのまま入る()
        {
            var identity = Create().CreateIdentity(Principal(("sub", Subject), ("user_id", UserId), ("preferred_username", "taro@example.com.org"),
                ("email", "taro@example.com"), ("name", "山田 太郎"), ("iss", "https://example.my.salesforce.com")), out var error);
            Assert.That(error, Is.Empty);
            Assert.That((identity?.Provider, identity?.Subject, identity?.LoginName, identity?.Email, identity?.DisplayName, identity?.Issuer),
                Is.EqualTo(("Salesforce", Subject, UserId, "taro@example.com", "山田 太郎", "https://example.my.salesforce.com")));
        }

        [Test]
        public void subのホストがissuerと違ってもuser_idで終わればよい()
        {
            var identity = Create().CreateIdentity(Principal(("sub", "https://login.salesforce.com/id/00D000000000001AAA/" + UserId), ("user_id", UserId)), out var error);
            Assert.That((identity?.LoginName, error), Is.EqualTo((UserId, string.Empty)));
        }

        [TestCase(Subject, null)]
        [TestCase(null, UserId)]
        [TestCase("", UserId)]
        [TestCase(Subject, "")]
        //sub と user_id が食い違う
        [TestCase("https://example.my.salesforce.com/id/00D000000000001AAA/005000000000003AAA", UserId)]
        //末尾が同じだけで別の Id (区切りの / の後ろ全体でなければ一致としない)
        [TestCase(Subject, "00000000002AAA")]
        [TestCase(Subject, "AAA")]
        //Id に / を含む値・sub が ID の URL でない
        [TestCase(Subject, "00D000000000001AAA/" + UserId)]
        [TestCase(UserId, UserId)]
        //大文字・小文字だけ違う (18 桁の Id は区別する)
        [TestCase(Subject, "005000000000002aaa")]
        public void subかuser_idが無いか食い違えば断る(string? sub, string? userId)
        {
            var claims = new List<(string, string)> { ("email", "taro@example.com"), ("preferred_username", "taro@example.com.org") };
            if (sub != null) claims.Add(("sub", sub));
            if (userId != null) claims.Add(("user_id", userId));
            Assert.That(Create().CreateIdentity(Principal(claims.ToArray()), out var error), Is.Null);
            Assert.That(error, Is.EqualTo(ExternalLoginError.InvalidClaims));
        }

        [Test]
        public void メールやユーザー名はユーザー名に使わない()
        {
            //user_id が無ければ、メール・preferred_username があっても断る (汎用の OIDC の既定の順にしない)
            Assert.That(Create().CreateIdentity(Principal(("sub", Subject), ("preferred_username", "taro@example.com.org"), ("email", "taro@example.com"), ("email_verified", "true")), out var error), Is.Null);
            Assert.That(error, Is.EqualTo(ExternalLoginError.InvalidClaims));
        }

        [Test]
        public async Task ログアウトはSalesforceのセッションを終わらせない()
            => Assert.That(await Create().HasIdpSignOutAsync(new OpenIdConnectOptions()), Is.False);

        [Test]
        public void 名前と表示名()
        {
            Assert.That((Create().Name, Create().DisplayName), Is.EqualTo(("Salesforce", "Salesforce")));
            Assert.That(Create("社内 Salesforce").DisplayName, Is.EqualTo("社内 Salesforce"));
        }

        [Test]
        public void 設定はURLの末尾のスラッシュを落としスコープはopenid_profile_email()
        {
            var options = new OpenIdConnectOptions();
            Create().Configure(options);
            Assert.That(options.Authority, Is.EqualTo("https://example.my.salesforce.com"));
            Assert.That((options.ClientId, options.ClientSecret), Is.EqualTo(("client", "secret")));
            Assert.That(options.Scope, Is.EquivalentTo(new[] { "openid", "profile", "email" }));
            //UserInfo はプロバイダが OnTokenValidated で読む (ハンドラの UserInfo の読み出しはユーザーを決めた後なので使わない)
            Assert.That(options.GetClaimsFromUserInfoEndpoint, Is.False);
            Assert.That(options.ResponseMode, Is.EqualTo(OpenIdConnectResponseMode.Query));
        }

        [Test]
        public void ClientIdが空なら設定されていない()
        {
            Assert.That(new SalesforceLoginSettings { Url = "https://example.my.salesforce.com" }.IsConfigured, Is.False);
            Assert.That(new SalesforceLoginSettings { ClientId = " " }.IsConfigured, Is.False);
            Assert.That(new SalesforceLoginSettings { ClientId = "client" }.IsConfigured, Is.True);
        }
    }
}
