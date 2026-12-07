using Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.Harness;
using Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.PageObject;
using OpenQA.Selenium;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.Scenario;

/// <summary>
/// 取引先 (Account) の一覧・検索・ページ送り・詳細 (取引先責任者と商談の一覧)・作成・更新・削除・楽観ロックの競合。保存の結果はモックのデータで確かめる。
/// 一覧と検索はモックの初期データ (mock-data.json) を前提にする。
/// </summary>
public class AccountTest
{
    const string Object = "Account";
    IWebDriver _driver = default!;

    [SetUp]
    public void SetUp()
    {
        _driver = WebDriverManager.Driver;
        WebDriverManager.Navigate("/Main/Account");
    }

    [TearDown]
    public void TearDown() => WebDriverManager.FailedCleanup();

    [Test]
    public void 一覧にモックの取引先が出る()
    {
        //Web アプリはテストが立てたモックから読む (テストを動かす環境の実物の組織の接続文字列は使わない)
        var mock = WebDriverManager.Mock;
        mock.Mock.ClearRequests();
        WebDriverManager.Navigate("/Main/Account");
        var page = _driver.AttachAccountListPage();
        var count = mock.Mock.GetRows(Object).Count;
        _driver.WaitUntil(() => page.List.Items.Count == count);
        mock.Mock.Queries.Any(e => e.Contains("FROM Account", StringComparison.Ordinal)).IsTrue();

        //選択リストは Enum の表示ラベル (Salesforce には API 値)
        var row = FindRow(page, "株式会社サンプル商事");
        row.Type.Element.Text.Is("顧客 - 直販");
        row.Industry.Element.Text.Is("製造");
        row.Phone.Element.Text.Is("03-1234-5678");
    }

    [Test]
    public void 取引先名の部分一致と種別で検索できる()
    {
        var page = _driver.AttachAccountListPage();
        _driver.WaitUntil(() => page.List.Items.Count > 0);

        page.Search.Fields.Name.Text.Edit("ロジスティクス");
        page.Search.Search.Click();
        _driver.WaitUntil(() => page.List.Items.Count == 1);
        page.List.Items.GetItem(0).Name.Element.Text.Is("東京ロジスティクス株式会社");

        //選択リストの等しい (Salesforce と同じく大文字小文字を区別しない = API 値 prospect の行も合う)
        WebDriverManager.Navigate("/Main/Account");
        page = _driver.AttachAccountListPage();
        _driver.WaitUntil(() => page.List.Items.Count > 2);
        page.Search.Fields.Type.Select.Edit("見込み客");
        page.Search.Search.Click();
        _driver.WaitUntil(() => page.List.Items.Count == 2);
        Names(page).OrderBy(e => e, StringComparer.Ordinal).Is("O'Brien & Co.", "sample trading");
    }

    [Test]
    public void 一覧は50件ずつページを送れる()
    {
        //メニューの一覧の既定は 1 ページ 50 件。モックに行を足して 2 ページにする (終わったら消す)
        var mock = WebDriverManager.Mock;
        var prefix = "CLB-PAGE-" + Guid.NewGuid().ToString("N")[..8] + "-";
        var added = mock.Mock.AddRows(Object, Enumerable.Range(1, 50).Select(i => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?> { ["Name"] = $"{prefix}{i:00}" }));
        try
        {
            var all = mock.Mock.GetRows(Object).Select(e => MockServer.Text(e, "Name")!).ToList();
            all.Count.Is(57);

            WebDriverManager.Navigate("/Main/Account");
            var page = _driver.AttachAccountListPage();
            _driver.WaitUntil(() => page.List.Items.Count == 50);
            var first = Names(page);

            page.List.Pager.Next.Click();
            WebDriverManager.WaitLoading();
            _driver.WaitUntil(() => page.List.Items.Count == 7);
            var second = Names(page);

            //2 ページで全部の行がちょうど 1 回ずつ出る
            first.Concat(second).OrderBy(e => e, StringComparer.Ordinal).Is(all.OrderBy(e => e, StringComparer.Ordinal));
        }
        finally
        {
            foreach (var id in added) mock.Mock.DeleteRow(Object, id);
        }
    }

    [Test]
    public void 詳細に取引先責任者と商談の一覧が出て_行から取引先責任者の詳細へ移れる()
    {
        var detail = OpenDetail("株式会社サンプル商事");
        detail.AccountCode.Input.Text.Is(MockServer.Text(WebDriverManager.Mock.FindRow(Object, "Name", "株式会社サンプル商事")!, "AccountCode__c") ?? string.Empty);
        _driver.WaitUntil(() => detail.Contacts.Items.Count == 2);
        Enumerable.Range(0, 2).Select(i => detail.Contacts.Items.GetItem(i).LastName.Element.Text).OrderBy(e => e, StringComparer.Ordinal).Is("田中", "高橋");
        _driver.WaitUntil(() => detail.Opportunities.Items.Count == 3);

        var row = Enumerable.Range(0, 2).Select(i => detail.Contacts.Items.GetItem(i)).Single(e => e.LastName.Element.Text == "田中");
        row.NavigateToDetail.Click();
        var contact = _driver.AttachContactDetailPage().Detail;
        _driver.WaitUntil(() => contact.LastName.Input.Text == "田中");
        contact.FirstName.Input.Text.Is("一郎");
        contact.Account.Input.Text.Is("株式会社サンプル商事");
    }

    [Test]
    public void 作成_更新_削除がSalesforceに反映される()
    {
        var name = "CLB-SEL-" + Guid.NewGuid().ToString("N")[..8];

        //作成
        _driver.AttachAccountListPage().Create.Click();
        var create = _driver.AttachAccountDetailPage().Detail;
        create.Name.Input.Edit(name);
        create.AccountCode.Input.Edit("sel-001");
        create.Type.Select.Edit("顧客 - 直販");
        create.Industry.Select.Edit("IT");
        create.AnnualRevenue.Input.Edit("1000");
        create.SubmitButton.Submit.Click();

        var created = _driver.WaitUntil(() => WebDriverManager.Mock.FindRow(Object, "Name", name))!;
        MockServer.Text(created, "AccountCode__c").Is("sel-001");
        MockServer.Text(created, "Type").Is("Customer - Direct");
        MockServer.Text(created, "Industry").Is("Technology");
        MockServer.Text(created, "AnnualRevenue").Is("1000");

        //更新
        var update = OpenDetail(name);
        update.Phone.Input.Edit("03-0000-1111");
        update.SubmitButton.Submit.Click();
        _driver.WaitUntil(() => MockServer.Text(WebDriverManager.Mock.FindRow(Object, "Name", name)!, "Phone") == "03-0000-1111");

        //削除 (一覧の削除)
        var list = SearchByName(name);
        list.List.Items.GetItem(0).Delete.Click();
        _driver.ClickMessageBoxButton(0);
        _driver.WaitUntil(() => WebDriverManager.Mock.FindRow(Object, "Name", name) == null);
    }

    [Test]
    public void 開いている間に別の経路で更新されたレコードを保存すると競合のエラーになり上書きしない()
    {
        var mock = WebDriverManager.Mock;
        var id = MockServer.Id(mock.FindRow(Object, "Name", "O'Brien & Co.")!);
        var detail = OpenDetail("O'Brien & Co.");

        //画面で開いたあとに、別の利用者が Salesforce で更新した (最終更新日時が進む)
        var later = DateTime.SpecifyKind(DateTime.UtcNow.AddMinutes(5), DateTimeKind.Utc);
        mock.Mock.SetValues(Object, id, new Dictionary<string, object?> { ["Phone"] = "06-9999-0000", ["LastModifiedDate"] = later, ["SystemModstamp"] = later });

        detail.Phone.Input.Edit("06-1111-2222");

        //競合のメッセージが出て、Salesforce のデータは別の経路の更新のまま
        _driver.WaitErrorMessage(() => detail.SubmitButton.Submit.Click()).Contains("他のユーザーが更新しています").IsTrue();
        _driver.CloseErrorToasts();
        MockServer.Text(mock.Mock.GetRow(Object, id)!, "Phone").Is("06-9999-0000");
    }

    static AccountListLayout FindRow(AccountListPage page, string name)
    {
        var items = page.List.Items;
        for (var i = 0; i < items.Count; i++)
        {
            var row = items.GetItem(i);
            if (row.Name.Element.Text == name) return row;
        }
        throw new AssertionException($"No row '{name}'.");
    }

    static List<string> Names(AccountListPage page)
        => Enumerable.Range(0, page.List.Items.Count).Select(i => page.List.Items.GetItem(i).Name.Element.Text).ToList();

    AccountListPage SearchByName(string name)
    {
        WebDriverManager.Navigate("/Main/Account");
        var page = _driver.AttachAccountListPage();
        page.Search.Fields.Name.Text.Edit(name);
        page.Search.Search.Click();
        _driver.WaitUntil(() => page.List.Items.Count == 1 && page.List.Items.GetItem(0).Name.Element.Text == name);
        return page;
    }

    //一覧から詳細を開く (取引先名の部分一致で 1 行に絞る)
    AccountDetailLayout OpenDetail(string name)
    {
        SearchByName(name).List.Items.GetItem(0).NavigateToDetail.Click();
        var detail = _driver.AttachAccountDetailPage().Detail;
        _driver.WaitUntil(() => detail.Name.Input.Text == name);
        return detail;
    }
}
