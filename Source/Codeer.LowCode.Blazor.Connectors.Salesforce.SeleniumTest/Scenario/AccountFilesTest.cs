using Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.Harness;
using Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.PageObject;
using OpenQA.Selenium;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.Scenario;

/// <summary>
/// 取引先のファイル (Salesforce のファイルのフィールド): 詳細のファイル名・ダウンロード (ホストの口)・足す・外す。
/// 取引先 株式会社サンプル商事 には mock-data.json で 提案書.txt と 打ち合わせメモ.txt が付いている。結果はモックのデータで確かめる。
/// 表示の文言は画面の言語で変わるので、ボタンと印はアイコン・クラスで探す。
/// </summary>
public class AccountFilesTest
{
    const string Object = "Account";
    IWebDriver _driver = default!;
    readonly List<string> _tempFiles = new();

    [SetUp]
    public void SetUp() => _driver = WebDriverManager.Driver;

    [TearDown]
    public void TearDown()
    {
        WebDriverManager.FailedCleanup();
        foreach (var file in _tempFiles) File.Delete(file);
        _tempFiles.Clear();
    }

    IWebElement Files => _driver.FindElement(By.CssSelector("[data-name='Files']"));

    List<string> LinkNames() => Files.FindElements(By.TagName("a")).Select(e => e.Text).ToList();

    string Href(string name) => Files.FindElements(By.TagName("a")).Single(e => e.Text == name).GetAttribute("href")!;

    IWebElement FileRow(string name) => Files.FindElements(By.CssSelector("div.d-flex")).Single(e => e.Text.Contains(name));

    [Test]
    public void 詳細にファイル名が出て_ダウンロードでき_ほかのレコードのファイルは取れない()
    {
        OpenDetail("株式会社サンプル商事");
        _driver.WaitUntil(() => LinkNames().Count == 2);
        //並びは名前の順 (序数)
        LinkNames().Is("打ち合わせメモ.txt", "提案書.txt");

        var mock = WebDriverManager.Mock;
        var id = MockServer.Id(mock.FindRow(Object, "Name", "株式会社サンプル商事")!);
        var versionId = mock.Files(id).Single(e => e.Name == "提案書.txt").VersionId;
        var href = Href("提案書.txt");
        href.EndsWith($"api/salesforce/files/download?module=Account&id={id}&field=Files&versionId={versionId}", StringComparison.Ordinal).IsTrue();
        _driver.Fetch(href).Is((200L, "株式会社サンプル商事 御中\n基幹システム更改のご提案 (サンプル)"));

        //別の取引先 (東京ロジスティクス株式会社) にはこのファイルは付いていない
        var other = MockServer.Id(mock.FindRow(Object, "Name", "東京ロジスティクス株式会社")!);
        _driver.Fetch(href.Replace($"&id={id}&", $"&id={other}&")).Item1.Is(404L);
    }

    [Test]
    public void ファイルを足して保存すると付き_外して保存すると関連付けが外れる()
    {
        const string Name = "未分類の取引先";
        var mock = WebDriverManager.Mock;
        var id = MockServer.Id(mock.FindRow(Object, "Name", Name)!);
        //ファイルの無いレコードで始める (外すと 1 個も無くなる場合を確かめる)
        mock.Files(id).Count.Is(0);
        var text = NewTempFile("added from selenium");
        var binary = NewTempFile(null);
        var textName = Path.GetFileName(text);
        var binaryName = Path.GetFileName(binary);

        //足す (2 つを 1 回で)。保存するまでは未保存の印
        var detail = OpenDetail(Name);
        Files.FindElement(By.CssSelector("input[type='file']")).SendKeys(text + "\n" + binary);
        _driver.WaitUntil(() => Files.Text.Contains(textName) && Files.Text.Contains(binaryName) && Files.FindElements(By.CssSelector(".badge.bg-info")).Count == 2);
        detail.SubmitButton.Submit.Click();
        _driver.WaitUntil(() => mock.Files(id).Count == 2);
        mock.Files(id).Select(e => e.Name).OrderBy(e => e, StringComparer.Ordinal).Is(new[] { textName, binaryName }.OrderBy(e => e, StringComparer.Ordinal));

        //開き直すとダウンロードのリンクになり、中身が同じ
        OpenDetail(Name);
        _driver.WaitUntil(() => LinkNames().Contains(textName) && LinkNames().Contains(binaryName));
        _driver.Fetch(Href(textName)).Is((200L, "added from selenium"));
        _driver.FetchBytes(Href(binaryName)).Is(File.ReadAllBytes(binary));

        //外す (2 つとも)。保存するまでは外す印
        foreach (var name in new[] { textName, binaryName })
        {
            FileRow(name).FindElement(By.CssSelector("button:has(i.bi-x-circle)")).Click();
            _driver.WaitUntil(() => FileRow(name).FindElements(By.CssSelector(".badge.bg-danger")).Count == 1);
        }
        _driver.AttachAccountDetailPage().Detail.SubmitButton.Submit.Click();
        _driver.WaitUntil(() => mock.Files(id).Count == 0);
        //読み直した画面にファイルは残らない
        _driver.WaitUntil(() => !Files.Text.Contains(textName) && !Files.Text.Contains(binaryName) && Files.FindElements(By.CssSelector(".badge")).Count == 0);
    }

    //一時ファイル (text が null ならバイナリ)
    string NewTempFile(string? text)
    {
        var path = Path.Combine(Path.GetTempPath(), $"clb-salesforce-{Guid.NewGuid():N}{(text == null ? ".bin" : ".txt")}");
        if (text == null) File.WriteAllBytes(path, Enumerable.Range(0, 300).Select(e => (byte)e).ToArray());
        else File.WriteAllText(path, text);
        _tempFiles.Add(path);
        return path;
    }

    AccountDetailLayout OpenDetail(string name)
    {
        WebDriverManager.Navigate("/Main/Account");
        var page = _driver.AttachAccountListPage();
        page.Search.Fields.Name.Text.Edit(name);
        page.Search.Search.Click();
        _driver.WaitUntil(() => page.List.Items.Count == 1 && page.List.Items.GetItem(0).Name.Element.Text == name);
        page.List.Items.GetItem(0).NavigateToDetail.Click();
        var detail = _driver.AttachAccountDetailPage().Detail;
        _driver.WaitUntil(() => detail.Name.Input.Text == name);
        return detail;
    }
}
