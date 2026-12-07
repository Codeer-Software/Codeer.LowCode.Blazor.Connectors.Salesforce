using Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.Harness;
using Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.PageObject;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.SeleniumDrivers;
using Codeer.LowCode.Blazor.SystemSettings;
using OpenQA.Selenium;
using System.Data.Common;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.Live;

/// <summary>
/// 実物の Salesforce の組織 (テスト用の Developer Edition) を相手に、Example の Web アプリの画面 (取引先・取引先の件数 (フロー)・取引先別の商談金額) を操作する。
/// SALESFORCE_RUN_LIVE=1 のときだけ動かす (接続文字列は環境変数 ConnectionStrings__Salesforce。公開リポなので実物の値はコードに書かない)。
/// Example/Design を一時フォルダに写し、写しのメタ情報 (ServerFiles/salesforce.Salesforce.metadata.json) を実物の組織から作り直して (SalesforceMetadataFile.UpdateAsync) から起動する
/// (Example の Web アプリは表の定義をメタ情報のファイルから読む。Example/Design は変えない)。取り込むオブジェクトは接続文字列の Objects をこのテストで決め直す。
/// 既存の行は読むだけ (取引先 CLB Files Test とそのファイル 2 つは組織の準備で作ったもの)。書き込みは実行ごとに作る CLB-RUN-&lt;GUID&gt; の取引先とファイルだけで、
/// 途中で失敗しても消す (後始末はコネクターを直接使う。ファイルは関連付けを外しても残るので、ファイル (ContentDocument) ごと消す)。
/// 接続文字列・組織の URL・鍵・秘密・トークンはテストの出力に出さない (サーバーの出力は伏せてから出す)。
/// </summary>
[Category(Category)]
[NonParallelizable]
public class LiveAccountTest
{
    public const string Category = "SalesforceLive";
    const string DataSourceName = "Salesforce";
    const string RunPrefix = "CLB-RUN-";
    //組織の準備で作った取引先と、画面から付けたファイル (名前と大きさ)
    const string SeedAccount = "CLB Files Test";
    static readonly (string Name, int Size)[] SeedFiles = [("テスト資料.txt", 7), ("noext", 3)];
    //Example のデザインが使うオブジェクトと、後始末で消すファイル (ContentDocument)
    static readonly string[] Objects = ["Account", "Contact", "Opportunity", "OpportunityLineItem", "Delivery__c", "ContentDocument"];

    SalesforceConnectionSettings _settings = default!;
    SalesforceConnector _connector = default!;
    AppServer? _app;
    IWebDriver? _driver;
    readonly List<string> _tempFiles = new();

    IWebDriver Driver => _driver!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        if (Environment.GetEnvironmentVariable("SALESFORCE_RUN_LIVE") != "1") Assert.Ignore("SALESFORCE_RUN_LIVE=1 のときだけ実物の組織に接続する");
        var source = Environment.GetEnvironmentVariable("ConnectionStrings__Salesforce") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(source)) Assert.Fail("設定不足: SALESFORCE_RUN_LIVE=1 なのに環境変数 ConnectionStrings__Salesforce がない");

        Selenium.StandardControls.Settings.DefaultWaitTime = WebDriverManager.WaitTimeout;
        string connectionString;
        try
        {
            var builder = new DbConnectionStringBuilder { ConnectionString = source };
            builder["Objects"] = string.Join(",", Objects);
            connectionString = builder.ConnectionString ?? string.Empty;
            _settings = SalesforceConnectionSettings.FromDataSource(new DataSource { Name = DataSourceName, ConnectionString = connectionString })
                ?? throw new InvalidOperationException("ConnectionStrings__Salesforce は Provider=Salesforce の接続文字列にする");
        }
        catch (ArgumentException)
        {
            //接続文字列の中身を出さない
            throw new InvalidOperationException("ConnectionStrings__Salesforce を接続文字列として読めない");
        }

        try
        {
            var connection = new SalesforceConnection(_settings);
            string? designCopy = null;
            _app = await AppServer.StartAsync(connectionString, editDesign: async dir =>
            {
                //写しのメタ情報を実物の組織から作り直す (モックの定義はファイルから消える)
                await SalesforceMetadataFile.UpdateAsync(connection, dir);
                designCopy = dir;
            });
            //画面と同じ定義で直接読む (確かめと後始末)
            _connector = new SalesforceConnector(connection, SalesforceMetadataFile.FromProject(designCopy!));
            _driver = WebDriverManager.CreateChrome();
            Driver.Url = _app.BaseUrl;
            Driver.AttachLoginForm().Login("admin", "admin");
            Driver.WaitUntil(() => !Driver.Url.Contains("login.html", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e)
        {
            //接続先の URL と鍵を出力に出さない
            throw new InvalidOperationException(Redact(e.ToString()));
        }
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        _driver?.Quit();
        _driver?.Dispose();
        _app?.Dispose();
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var file in _tempFiles) File.Delete(file);
        _tempFiles.Clear();
        if (TestContext.CurrentContext.Result.Outcome.Status != NUnit.Framework.Interfaces.TestStatus.Failed) return;
        try
        {
            if (_driver is ITakesScreenshot shot)
            {
                var dir = Path.Combine(AppContext.BaseDirectory, "TestResults");
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, $"{TestContext.CurrentContext.Test.Name}_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                shot.GetScreenshot().SaveAsFile(path);
                TestContext.AddTestAttachment(path);
            }
        }
        catch (WebDriverException) { }
        //サーバーの出力は接続先の URL と鍵を伏せて出す
        if (_app != null) TestContext.Out.WriteLine(Redact(_app.Log));
    }

    // ---------------------------------------------------------------- シナリオ

    [Test, Order(1)]
    public void 既存の取引先を検索し_詳細のファイルをダウンロードできる()
    {
        var page = Search(SeedAccount);
        Driver.WaitUntil(() => page.List.Items.Count == 1 && page.List.Items.GetItem(0).Name.Element.Text == SeedAccount);
        page.List.Items.GetItem(0).NavigateToDetail.Click();
        var detail = Driver.AttachAccountDetailPage().Detail;
        Driver.WaitUntil(() => detail.Name.Input.Text == SeedAccount);

        Driver.WaitUntil(() => SeedFiles.All(e => LinkNames().Contains(e.Name)));
        foreach (var (name, size) in SeedFiles) Driver.FetchBytes(Href(name)).Length.Is(size);
    }

    [Test, Order(2)]
    public async Task 一時の取引先を作成_更新し_ファイルを足してダウンロードし_外してから削除する()
    {
        var code = RunPrefix + Guid.NewGuid().ToString("N");
        try
        {
            //作成
            WebDriverManager.Navigate(Driver, _app!.BaseUrl, "/Main/Account");
            Driver.AttachAccountListPage().Create.Click();
            var create = Driver.AttachAccountDetailPage().Detail;
            create.Name.Input.Edit(code);
            create.Phone.Input.Edit("03-0000-0001");
            create.SubmitButton.Submit.Click();
            var created = await WaitLiveAsync(async () => (await ReadRunRowsAsync(code)).SingleOrDefault());
            created.Phone.Is("03-0000-0001");

            //更新 (楽観ロックつき)
            var update = OpenDetail(code);
            update.Phone.Input.Edit("03-0000-0002");
            update.SubmitButton.Submit.Click();
            await WaitLiveAsync(async () => (await ReadRunRowsAsync(code)).Single().Phone == "03-0000-0002" ? true : (bool?)null);

            //ファイルを足す (テキストとバイナリを 1 回で)
            var text = NewTempFile(code + "-a.txt", "added from selenium (Salesforce)");
            var binary = NewTempFile(code + "-b.bin", null);
            var textName = Path.GetFileName(text);
            var binaryName = Path.GetFileName(binary);
            var detail = OpenDetail(code);
            Files.FindElement(By.CssSelector("input[type='file']")).SendKeys(text + "\n" + binary);
            Driver.WaitUntil(() => Files.Text.Contains(textName) && Files.Text.Contains(binaryName) && Files.FindElements(By.CssSelector(".badge.bg-info")).Count == 2);
            detail.SubmitButton.Submit.Click();
            var attached = await WaitLiveAsync(async () => (await ReadRunRowsAsync(code)).Single().Files is { Count: 2 } f ? f : null);
            attached.OrderBy(e => e, StringComparer.Ordinal).Is(new[] { textName, binaryName }.OrderBy(e => e, StringComparer.Ordinal));

            //開き直すとダウンロードのリンクになり、中身が同じ
            OpenDetail(code);
            Driver.WaitUntil(() => LinkNames().Contains(textName) && LinkNames().Contains(binaryName));
            Driver.Fetch(Href(textName)).Is((200L, "added from selenium (Salesforce)"));
            Driver.FetchBytes(Href(binaryName)).Is(File.ReadAllBytes(binary));

            //ファイルを外す (2 つとも)
            foreach (var name in new[] { textName, binaryName })
            {
                FileRow(name).FindElement(By.CssSelector("button:has(i.bi-x-circle)")).Click();
                Driver.WaitUntil(() => FileRow(name).FindElements(By.CssSelector(".badge.bg-danger")).Count == 1);
            }
            Driver.AttachAccountDetailPage().Detail.SubmitButton.Submit.Click();
            await WaitLiveAsync(async () => (await ReadRunRowsAsync(code)).Single().Files.Count == 0 ? true : (bool?)null);

            //行を削除 (一覧の削除)
            var list = Search(code);
            Driver.WaitUntil(() => list.List.Items.Count == 1);
            list.List.Items.GetItem(0).Delete.Click();
            Driver.ClickMessageBoxButton(0);
            await WaitLiveAsync(async () => (await ReadRunRowsAsync(code)).Count == 0 ? true : (bool?)null);
        }
        finally
        {
            await CleanupAsync(code);
        }
    }

    [Test, Order(3)]
    public async Task フローで業種を選んだ取引先の件数が出る()
    {
        //組織のフロー CountAccounts (入力 Industry・出力 Count)。製造 (API 値 Manufacturing) の取引先の数をコネクターで数えて比べる
        var expected = (await _connector.SelectAsync(new ConnectorSelectQuery
        {
            Source = new ConnectorRowSource { TableName = "Account", Where = new ConnectorCompareCondition { Column = new ConnectorColumnRef { Name = "Industry" }, Comparison = ConnectorComparison.Equal, Value = "Manufacturing" } },
            Columns = [new ConnectorColumnRef { Name = "Id" }],
        })).Rows.Count;

        WebDriverManager.Navigate(Driver, _app!.BaseUrl, "/");
        Driver.WaitUntil(() => Driver.FindElements(By.LinkText("取引先の件数 (フロー)")).FirstOrDefault())!.Click();
        WebDriverManager.WaitLoading(Driver);
        var page = Driver.AttachAccountCountFlowPage().Detail;
        page.Industry.Select.Edit("製造");
        var error = Driver.WaitSavedOrError(() => page.RunButton.Submit.Click(), () => CountText(page).Length > 0);
        error.IsNull();
        CountText(page).Is(expected.ToString(CultureInfo.InvariantCulture));
    }

    [Test, Order(4)]
    public void 集計の画面が実物の商談で表示される()
    {
        WebDriverManager.Navigate(Driver, _app!.BaseUrl, "/");
        Driver.WaitUntil(() => Driver.FindElements(By.LinkText("取引先別の商談金額")).FirstOrDefault())!.Click();
        WebDriverManager.WaitLoading(Driver);
        //集計に失敗するとエラーのトーストが出る。表が出る (見出しの行がある) まで待つ
        var table = Driver.WaitUntil(() =>
        {
            var message = Driver.FindElements(By.CssSelector(".toast-error .toast-message")).Select(e => e.Text).FirstOrDefault(e => e.Length > 0);
            if (message != null) throw new AssertionException("集計のエラー: " + Redact(message));
            return Driver.FindElements(By.CssSelector("[data-name='Sales'] table th")).Count > 0 ? Driver.FindElement(By.CssSelector("[data-name='Sales'] table")) : null;
        })!;
        table.Text.Length.IsNot(0);
    }

    [Test, Order(5)]
    public async Task 一時の取引先とファイルが残っていない()
    {
        (await SelectIdsAsync("Account", "Name", RunPrefix)).Count.Is(0);
        (await SelectIdsAsync("ContentDocument", "Title", RunPrefix)).Count.Is(0);
    }

    // ---------------------------------------------------------------- 画面の道具

    IWebElement Files => Driver.FindElement(By.CssSelector("[data-name='Files']"));

    List<string> LinkNames() => Files.FindElements(By.TagName("a")).Select(e => e.Text).ToList();

    string Href(string name) => Files.FindElements(By.TagName("a")).Single(e => e.Text == name).GetAttribute("href")!;

    IWebElement FileRow(string name) => Files.FindElements(By.CssSelector("div.d-flex")).Single(e => e.Text.Contains(name));

    static string CountText(AccountCountFlowLayout page)
    {
        var inputs = page.Count.Element.FindElements(By.TagName("input"));
        var text = inputs.Count != 0 ? inputs[0].GetAttribute("value") ?? string.Empty : page.Count.Element.Text;
        return new string(text.Where(char.IsDigit).ToArray());
    }

    //メニューの「取引先」の一覧を開いて、取引先名 (部分一致) で検索する
    AccountListPage Search(string name)
    {
        WebDriverManager.Navigate(Driver, _app!.BaseUrl, "/Main/Account");
        var page = Driver.AttachAccountListPage();
        page.Search.Fields.Name.Text.Edit(name);
        page.Search.Search.Click();
        WebDriverManager.WaitLoading(Driver);
        return page;
    }

    AccountDetailLayout OpenDetail(string name)
    {
        var page = Search(name);
        Driver.WaitUntil(() => page.List.Items.Count == 1 && page.List.Items.GetItem(0).Name.Element.Text == name);
        page.List.Items.GetItem(0).NavigateToDetail.Click();
        var detail = Driver.AttachAccountDetailPage().Detail;
        Driver.WaitUntil(() => detail.Name.Input.Text == name);
        return detail;
    }

    //一時ファイル (text が null ならバイナリ)。名前はそのまま Salesforce のファイルの名前になる (後始末で探せるように CLB-RUN-<GUID> で始める)
    string NewTempFile(string name, string? text)
    {
        var dir = Path.Combine(Path.GetTempPath(), "clb-salesforce-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        if (text == null) File.WriteAllBytes(path, Enumerable.Range(0, 300).Select(e => (byte)e).ToArray());
        else File.WriteAllText(path, text);
        _tempFiles.Add(path);
        return path;
    }

    // ---------------------------------------------------------------- 実物を直接読む (確かめと後始末)

    /// <summary>結果が出るまで 2 秒おきに読む (実物への要求を増やしすぎない)。60 秒で失敗。</summary>
    static async Task<T> WaitLiveAsync<T>(Func<Task<T?>> read) where T : class
    {
        for (var start = DateTime.UtcNow; ; await Task.Delay(2000))
        {
            if (await read() is { } value) return value;
            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(60)) throw new TimeoutException("Salesforce の値が 60 秒以内に期待どおりにならなかった");
        }
    }

    static async Task<bool> WaitLiveAsync(Func<Task<bool?>> read)
        => (await WaitLiveAsync<object>(async () => await read() == true ? true : null)) is true;

    sealed record RunRow(string Id, string? Phone, List<string> Files);

    async Task<List<RunRow>> ReadRunRowsAsync(string code)
    {
        var result = await _connector.SelectAsync(new ConnectorSelectQuery
        {
            Source = new ConnectorRowSource { TableName = "Account", Where = new ConnectorCompareCondition { Column = new ConnectorColumnRef { Name = "Name" }, Comparison = ConnectorComparison.Equal, Value = code } },
            Columns = new[] { "Id", "Phone", "Files" }.Select(e => new ConnectorColumnRef { Name = e }).ToList(),
        });
        return result.Rows.Select(e => new RunRow(
            (string)e[0]!,
            e[1] as string,
            e[2] is string files ? JsonNode.Parse(files)!.AsArray().Select(f => f!["Name"]!.GetValue<string>()).ToList() : new())).ToList();
    }

    //その列が text を含む行の Id
    async Task<List<string>> SelectIdsAsync(string table, string column, string text)
    {
        var result = await _connector.SelectAsync(new ConnectorSelectQuery
        {
            Source = new ConnectorRowSource { TableName = table, Where = new ConnectorContainsCondition { Column = new ConnectorColumnRef { Name = column }, Text = text } },
            Columns = [new ConnectorColumnRef { Name = "Id" }],
        });
        return result.Rows.Select(e => (string)e[0]!).ToList();
    }

    /// <summary>その名前の取引先と、名前がそれで始まるファイルを全部消す (後始末。失敗しても例外にしない)。</summary>
    async Task CleanupAsync(string code)
    {
        foreach (var (table, column) in new[] { ("Account", "Name"), ("ContentDocument", "Title") })
        {
            try
            {
                foreach (var id in await SelectIdsAsync(table, column, code))
                {
                    await _connector.DeleteAsync(new ConnectorDeleteCommand { TableName = table, Key = { new ConnectorColumnValue { ColumnName = "Id", Value = id } } });
                    TestContext.Out.WriteLine($"後始末で一時の {table} を消した: {code}");
                }
            }
            catch (Exception e)
            {
                TestContext.Out.WriteLine($"後始末に失敗 ({table}): {code} {Redact(e.Message)}");
            }
        }
    }

    //接続先の URL (ホスト)・鍵・秘密を伏せる
    string Redact(string text)
    {
        if (_settings == null) return text;
        var secrets = new[] { _settings.ClientSecret, _settings.ClientId, _settings.Url, Uri.TryCreate(_settings.Url, UriKind.Absolute, out var uri) ? uri.Host : string.Empty };
        foreach (var secret in secrets.Where(e => e.Length > 0)) text = text.Replace(secret, "***", StringComparison.OrdinalIgnoreCase);
        return text;
    }
}
