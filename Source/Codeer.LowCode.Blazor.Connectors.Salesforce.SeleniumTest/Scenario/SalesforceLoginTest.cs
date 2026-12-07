using Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.Harness;
using OpenQA.Selenium;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.Scenario;

/// <summary>
/// Salesforce のアカウントでアプリにログインする (コネクターの SalesforceLoginProvider = appsettings の SalesforceLogin)。相手はモックの OpenID Connect。
/// 本人は UserInfo の user_id (Salesforce のユーザーの 18 桁の Id) で決まる (モックの ID トークンには user_id が無い)。
/// 方式 1: ユーザーモジュールは AppUser (SQLite)。ユーザーの Id が AppUser の SalesforceユーザーID の列と一致すればログインできる。
/// 方式 2: ユーザーモジュールを SalesforceUser (Salesforce の User) にしたデザイン。
/// ほかのテストと分けるため、モック (https つき)・アプリ・Chrome をこのクラスで別に立てる。
/// モックの https は ASP.NET Core の開発用証明書を使う (dotnet dev-certs https --trust 済みのマシンで動かす)。
/// </summary>
[NonParallelizable]
public class SalesforceLoginTest
{
#pragma warning disable NUnit1032
    MockServer _mock = default!;
    AppServer _app = default!;
    IWebDriver _driver = default!;
#pragma warning restore NUnit1032
    AppServer? _failedServer;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _mock = await MockServer.StartAsync(https: true);
        _app = await AppServer.StartAsync(_mock.ConnectionString, settings: LoginSettings(_mock));
        _driver = WebDriverManager.CreateChrome();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _driver?.Quit();
        _driver?.Dispose();
        _app?.Dispose();
        if (_mock != null) await _mock.DisposeAsync();
    }

    [TearDown]
    public void TearDown()
    {
        if (TestContext.CurrentContext.Result.Outcome.Status != NUnit.Framework.Interfaces.TestStatus.Failed) return;
        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "TestResults");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"{TestContext.CurrentContext.Test.Name}_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            ((ITakesScreenshot)_driver).GetScreenshot().SaveAsFile(path);
            TestContext.AddTestAttachment(path);
        }
        catch (WebDriverException) { }
        TestContext.Out.WriteLine((_failedServer ?? _app).Log);
    }

    //Salesforce のログインの設定 (シークレットはテストの中で作る使い捨て。モックは中身を確かめない)
    static Dictionary<string, string> LoginSettings(MockServer mock) => new()
    {
        ["SalesforceLogin__ClientId"] = "selenium-test-client",
        ["SalesforceLogin__ClientSecret"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
        ["SalesforceLogin__Url"] = mock.OidcUrl,
    };

    //ログアウトした状態でログイン画面を開く (同じホストのアプリは Cookie を共有するので全部消す)
    LoginForm OpenLoginPage(AppServer app)
    {
        _driver.Url = app.BaseUrl + "/login.html";
        _driver.Manage().Cookies.DeleteAllCookies();
        _driver.Url = app.BaseUrl + "/login.html";
        return _driver.AttachLoginForm();
    }

    //ログイン画面の「Salesforce」のボタン → モックの画面でユーザーを選ぶ
    void LoginWithSalesforce(AppServer app, string userId)
    {
        OpenLoginPage(app);
        var button = _driver.WaitUntil(() => _driver.FindElements(By.CssSelector("#Providers button")).FirstOrDefault(e => e.Text.Contains("Salesforce")))!;
        button.Click();
        _driver.WaitUntil(() => _driver.Url.StartsWith(_mock.OidcUrl, StringComparison.OrdinalIgnoreCase));
        _driver.WaitUntil(() => _driver.FindElement(By.Id("user-" + userId))).Click();
    }

    //Home のログイン中のユーザーの表示
    string WaitCurrentUserName(AppServer app)
    {
        _driver.WaitUntil(() => _driver.Url.StartsWith(app.BaseUrl, StringComparison.OrdinalIgnoreCase) && !_driver.Url.Contains("login.html", StringComparison.OrdinalIgnoreCase));
        return _driver.WaitUntil(() =>
        {
            var text = _driver.FindElement(By.CssSelector("[data-name='CurrentUserName']")).Text;
            return string.IsNullOrEmpty(text) ? null : text;
        })!;
    }

    [Test]
    public void 方式1_AppUserにユーザーのIdがある人はSalesforceでログインできる()
    {
        //モックのユーザー yamada は Example/Data/main.sql の AppUser に行がある
        LoginWithSalesforce(_app, _mock.Mock.GetId("yamada"));
        //表示名はユーザー行 (AppUser) のもの
        WaitCurrentUserName(_app).Is("ログイン中: 山田 太郎");
    }

    [Test]
    public void 方式1_AppUserに行が無い人はuser_not_registeredでログイン画面に戻る()
    {
        LoginWithSalesforce(_app, _mock.Mock.GetId("sato"));
        _driver.WaitUntil(() => _driver.Url.Contains("login.html?error=user_not_registered", StringComparison.OrdinalIgnoreCase));
        var form = _driver.AttachLoginForm();
        _driver.WaitUntil(() => form.ErrorMessage.Text == "このアカウントは登録されていません");
    }

    [Test]
    public void 方式1_パスワードのログインも使える()
    {
        var form = OpenLoginPage(_app);
        form.Login("admin", "admin");
        WaitCurrentUserName(_app).Is("ログイン中: 管理者");
    }

    [Test]
    public async Task 方式2_ユーザーモジュールをSalesforceUserにするとSalesforceのユーザーがそのまま現在のユーザーになる()
    {
        //デザインの写しで、ユーザーモジュールを SalesforceUser に替える
        using var app = await AppServer.StartAsync(_mock.ConnectionString, editDesign: dir =>
        {
            var path = Path.Combine(dir, "app.clprj");
            var project = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            project["CurrentUserModuleDesignName"] = "SalesforceUser";
            File.WriteAllText(path, project.ToJsonString());
            return Task.CompletedTask;
        }, settings: LoginSettings(_mock));
        _failedServer = app;
        try
        {
            //sato は AppUser に行が無いが、Salesforce の User にはいる
            var sato = _mock.Mock.GetId("sato");
            LoginWithSalesforce(app, sato);
            //表示名は Salesforce の User の氏名
            WaitCurrentUserName(app).Is("ログイン中: 佐藤 花子");
            _driver.Url = app.BaseUrl + "/api/account/current_user";
            _driver.WaitUntil(() => _driver.PageSource.Contains($"\"{sato}\""));
            _failedServer = null;
        }
        finally
        {
            //失敗したときの出力は TearDown で書く (ここで止めるとプロセスの出力は残る)
            if (_failedServer != null) TestContext.Out.WriteLine(app.Log);
            _failedServer = null;
        }
    }
}
