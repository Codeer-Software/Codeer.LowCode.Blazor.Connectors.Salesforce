using Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.Harness;
using NUnit.Framework.Interfaces;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using Selenium.StandardControls;
using Selenium.StandardControls.PageObjectUtility;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest
{
    /// <summary>
    /// モックのシナリオ (Scenario) 全体で 1 つずつ: Salesforce のモック (このプロセスの中)・Example の Web アプリ (別プロセス)・Chrome (ヘッドレス)。
    /// 起動と停止は Scenario の SetUpFixture (ScenarioSetUp) から呼ぶ (実機のシナリオ (Live) は自分で起動するので、モックを立てない)。
    /// 最初に admin / admin でログインまで済ませる。終わったら、ここで起動したものだけを止める。
    /// </summary>
    public static class WebDriverManager
    {
        /// <summary>画面の変化を待つ上限。超えたらフリーズとみなして失敗にする。</summary>
        public static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(30);

        static MockServer? _mock;
        static AppServer? _server;
        static IWebDriver? _driver;

        public static MockServer Mock => _mock ?? throw new InvalidOperationException("not started");
        public static IWebDriver Driver => _driver ?? throw new InvalidOperationException("not started");
        public static AppServer Server => _server ?? throw new InvalidOperationException("not started");
        public static string BaseUrl => Server.BaseUrl;

        public static async Task StartAsync()
        {
            Settings.DefaultWaitTime = WaitTimeout;
            _mock = await MockServer.StartAsync();
            _server = await AppServer.StartAsync(_mock.ConnectionString);

            _driver = CreateChrome();

            _driver.Url = BaseUrl;
            _driver.AttachLoginForm().Login("admin", "admin");
            _driver.WaitUntil(() => !_driver.Url.Contains("login.html", StringComparison.OrdinalIgnoreCase));
        }

        public static async Task StopAsync()
        {
            if (_driver != null)
            {
                _driver.Quit();
                _driver.Dispose();
                _driver = null;
            }
            _server?.Dispose();
            _server = null;
            if (_mock != null) await _mock.DisposeAsync();
            _mock = null;
        }

        /// <summary>ヘッドレスの Chrome。Selenium Manager がインストール済み Chrome に合う chromedriver を自動取得する。</summary>
        public static IWebDriver CreateChrome()
        {
            var options = new ChromeOptions();
            options.AddArgument("--headless=new");
            options.AddArgument("--window-size=1600,1000");
            return new ChromeDriver(options);
        }

        /// <summary>ページ内の URL へ移動する ("/Main/Customer" のようにルート相対で渡す)。</summary>
        public static void Navigate(string relativePath) => Navigate(Driver, BaseUrl, relativePath);

        /// <summary>driver で baseUrl のアプリのページ内の URL へ移動する。</summary>
        public static void Navigate(IWebDriver driver, string baseUrl, string relativePath)
        {
            driver.Url = baseUrl + "/" + relativePath.TrimStart('/');
            WaitLoading(driver);
        }

        /// <summary>ローディング表示 (backdrop) が無くなるまで待つ。</summary>
        public static void WaitLoading() => WaitLoading(Driver);

        public static void WaitLoading(IWebDriver driver)
            => driver.WaitUntil(() => driver.FindElements(By.ClassName("backdrop")).Count == 0);

        /// <summary>
        /// 各テストの [TearDown] から呼ぶ。失敗したらスクリーンショットとサーバーの出力を残す。
        /// </summary>
        public static void FailedCleanup() => FailedCleanup(_driver, _server);

        /// <summary>失敗したらスクリーンショット (driver) とサーバーの出力 (server) を残す。</summary>
        public static void FailedCleanup(IWebDriver? driver, AppServer? server)
        {
            if (TestContext.CurrentContext.Result.Outcome.Status != TestStatus.Failed) return;
            try
            {
                if (driver is ITakesScreenshot shot)
                {
                    var dir = Path.Combine(AppContext.BaseDirectory, "TestResults");
                    Directory.CreateDirectory(dir);
                    var name = string.Join("_", TestContext.CurrentContext.Test.FullName.Split(Path.GetInvalidFileNameChars()));
                    var path = Path.Combine(dir, $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                    shot.GetScreenshot().SaveAsFile(path);
                    TestContext.AddTestAttachment(path);
                }
            }
            catch (WebDriverException) { }
            if (server != null) TestContext.Out.WriteLine(server.Log);
        }
    }
}
