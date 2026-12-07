using Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.Harness;
using Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.PageObject;
using OpenQA.Selenium;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.Scenario;

/// <summary>
/// 商談 (Opportunity): 一覧のリンク越しの取引先名 (親の項目での並びと検索)・詳細のリンクと数式・商談品目 (詳細の中で編集する一覧) の変更・追加・削除。
/// 保存の結果はモックのデータで確かめる。一覧と検索はモックの初期データ (mock-data.json) を前提にする。
/// </summary>
public class OpportunityTest
{
    const string Object = "Opportunity";
    const string LineObject = "OpportunityLineItem";
    IWebDriver _driver = default!;

    [SetUp]
    public void SetUp() => _driver = WebDriverManager.Driver;

    [TearDown]
    public void TearDown() => WebDriverManager.FailedCleanup();

    [Test]
    public void 一覧はリンク越しの取引先名で並び_取引先名で検索できる()
    {
        var mock = WebDriverManager.Mock;
        WebDriverManager.Navigate("/Main/Opportunity");
        var page = _driver.AttachOpportunityListPage();
        var opportunities = mock.Mock.GetRows(Object);
        _driver.WaitUntil(() => page.List.Items.Count == opportunities.Count);

        //並び: 取引先名の昇順 (取引先の無い商談は空で先頭 = 昇順の空は先)・同じ取引先の中は完了予定日の降順 (メニューの一覧の並びの設定)。
        //名前の比べ方はモックの照合 (大文字小文字を区別しない序数)
        var expected = opportunities
            .Select(e => (Name: MockServer.Text(e, "Name")!, Account: AccountName(MockServer.Text(e, "AccountId")), CloseDate: MockServer.Text(e, "CloseDate")!))
            .OrderBy(e => e.Account == null ? 0 : 1)
            .ThenBy(e => e.Account, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(e => e.CloseDate, StringComparer.Ordinal)
            .Select(e => (e.Account ?? string.Empty, e.Name)).ToList();
        Rows(page).Is(expected);

        //リンク越しの項目 (取引先の取引先名) で検索
        page.Search.Fields.AccountName.Text.Edit("サンプル商事");
        page.Search.Search.Click();
        _driver.WaitUntil(() => page.List.Items.Count == 3);
        Rows(page).Select(e => e.Name).Is("大型案件", "サンプル商事 基幹システム更改", "サンプル商事 保守契約");
    }

    [Test]
    public void 詳細に取引先のリンク_数式の税込金額_商談品目と納品の一覧が出る()
    {
        var detail = OpenDetail("サンプル商事 基幹システム更改");
        detail.Account.Input.Text.Is("株式会社サンプル商事");
        //数式 (金額 × 1.1) は表示だけ
        _driver.WaitUntil(() => Digits(detail.AmountWithTax.Element.Text) == "13200000");
        _driver.WaitUntil(() => detail.LineItems.Items.Count == 2);
        var server = Lines(detail).Single(e => e.Name.Input.Text == "サーバー機器");
        Digits(server.Quantity.Input.Text).Is("2");
        Digits(server.UnitPrice.Input.Text).Is("3500000");
        _driver.WaitUntil(() => detail.Deliveries.Items.Count == 1);
        detail.Deliveries.Items.GetItem(0).Name.Text.Is("特急・割れ物");
    }

    [Test]
    public void 商談品目の数量の変更がSalesforceに反映される()
    {
        const string OpportunityName = "ロジスティクス 倉庫管理";
        var mock = WebDriverManager.Mock;
        var id = MockServer.Id(mock.FindRow(Object, "Name", OpportunityName)!);
        var keptId = MockServer.Id(LineRows(id).Single(e => MockServer.Text(e, "Name") == "ハンディ端末"));
        var count = LineRows(id).Count;

        var update = OpenDetail(OpportunityName);
        _driver.WaitUntil(() => update.LineItems.Items.Count == count);
        Lines(update).Single(e => e.Name.Input.Text == "ハンディ端末").Quantity.Input.Edit("60");
        //保存のエラーが出たら待たずに失敗にする (エラーの文を失敗の理由に出す)
        var error = _driver.WaitSavedOrError(() => update.SubmitButton.Submit.Click(), () => MockServer.Text(mock.Mock.GetRow(LineObject, keptId)!, "Quantity") == "60");
        error.IsNull();
        //行は置き換えずに書き換えた (Id はそのまま)
        LineRows(id).Count.Is(count);
    }

    [Test]
    public void 商談品目の行の追加がSalesforceに反映され_数式の合計金額が出る()
    {
        const string OpportunityName = "サンプル商事 保守契約";
        var mock = WebDriverManager.Mock;
        var id = MockServer.Id(mock.FindRow(Object, "Name", OpportunityName)!);
        LineRows(id).Select(e => MockServer.Text(e, "Name")).Is("年間保守");

        var add = OpenDetail(OpportunityName);
        _driver.WaitUntil(() => add.LineItems.Items.Count == 1);
        add.LineItems.Create.Click();
        _driver.WaitUntil(() => add.LineItems.Items.Count == 2);
        var line = Lines(add).Single(e => e.Name.Input.Text.Length == 0);
        line.Name.Input.Edit("保守 (Selenium)");
        line.Quantity.Input.Edit("3");
        line.UnitPrice.Input.Edit("280");
        add.SubmitButton.Submit.Click();
        _driver.WaitUntil(() => LineRows(id).Count == 2);
        var added = LineRows(id).Single(e => MockServer.Text(e, "Name") == "保守 (Selenium)");
        MockServer.Text(added, "Quantity").Is("3");
        MockServer.Text(added, "UnitPrice").Is("280");

        //数式の合計金額は保存のあとで読み直すと出る
        var reopened = OpenDetail(OpportunityName);
        _driver.WaitUntil(() => reopened.LineItems.Items.Count == 2 && Digits(Lines(reopened).Single(e => e.Name.Input.Text == "保守 (Selenium)").TotalPrice.Element.Text) == "840");
    }

    [Test]
    public void 商談品目の行の削除がSalesforceに反映される()
    {
        const string OpportunityName = "ロジスティクス 倉庫管理";
        var mock = WebDriverManager.Mock;
        var id = MockServer.Id(mock.FindRow(Object, "Name", OpportunityName)!);
        var before = LineRows(id).Select(e => MockServer.Text(e, "Name")!).ToList();
        before.Contains("倉庫管理ソフト").IsTrue();

        var detail = OpenDetail(OpportunityName);
        _driver.WaitUntil(() => detail.LineItems.Items.Count == before.Count);
        Lines(detail).Single(e => e.Name.Input.Text == "倉庫管理ソフト").Delete.Click();
        _driver.WaitUntil(() => detail.LineItems.Items.Count == before.Count - 1 || HasMessageBox());
        if (HasMessageBox()) _driver.ClickMessageBoxButton(0);
        _driver.WaitUntil(() => detail.LineItems.Items.Count == before.Count - 1);
        detail.SubmitButton.Submit.Click();
        _driver.WaitUntil(() => LineRows(id).Count == before.Count - 1);
        LineRows(id).Select(e => MockServer.Text(e, "Name")!).OrderBy(e => e, StringComparer.Ordinal).Is(before.Where(e => e != "倉庫管理ソフト").OrderBy(e => e, StringComparer.Ordinal));
    }

    bool HasMessageBox() => _driver.FindElements(By.CssSelector(".modal.show[data-system='message-box']")).Count != 0;

    static string? AccountName(string? accountId)
        => accountId == null ? null : MockServer.Text(WebDriverManager.Mock.Mock.GetRow("Account", accountId)!, "Name");

    //数の表示から桁区切りなどを除く
    static string Digits(string text) => new(text.Where(e => char.IsDigit(e) || e == '.').ToArray());

    static List<(string AccountName, string Name)> Rows(OpportunityListPage page)
        => Enumerable.Range(0, page.List.Items.Count).Select(i => page.List.Items.GetItem(i)).Select(e => (e.AccountName.Text, e.Name.Element.Text)).ToList();

    static List<OpportunityLineItemListLayout> Lines(OpportunityDetailLayout detail)
        => Enumerable.Range(0, detail.LineItems.Items.Count).Select(i => detail.LineItems.Items.GetItem(i)).ToList();

    static List<IReadOnlyDictionary<string, object?>> LineRows(string opportunityId) => WebDriverManager.Mock.FindRows(LineObject, "OpportunityId", opportunityId);

    OpportunityDetailLayout OpenDetail(string name)
    {
        WebDriverManager.Navigate("/Main/Opportunity");
        var page = _driver.AttachOpportunityListPage();
        page.Search.Fields.Name.Text.Edit(name);
        page.Search.Search.Click();
        _driver.WaitUntil(() => page.List.Items.Count == 1 && page.List.Items.GetItem(0).Name.Element.Text == name);
        page.List.Items.GetItem(0).NavigateToDetail.Click();
        var detail = _driver.AttachOpportunityDetailPage().Detail;
        _driver.WaitUntil(() => detail.Name.Input.Text == name);
        return detail;
    }
}
