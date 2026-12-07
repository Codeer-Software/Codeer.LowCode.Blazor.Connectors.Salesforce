using Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.Harness;
using Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.PageObject;
using OpenQA.Selenium;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.Scenario;

/// <summary>
/// 取引先の件数 (フロー): 業種を選んでボタンを押すと、フロー CountAccounts (ExecuteSqlField のストアドプロシージャ = flow/CountAccounts) を実行し、出力の件数を画面に出す。
/// 件数はモックのデータから数えて比べる。
/// </summary>
public class AccountCountFlowTest
{
    IWebDriver _driver = default!;

    [SetUp]
    public void SetUp() => _driver = WebDriverManager.Driver;

    [TearDown]
    public void TearDown() => WebDriverManager.FailedCleanup();

    [Test]
    public void 業種を選んでフローを実行すると取引先の件数が出る()
    {
        var mock = WebDriverManager.Mock;
        var page = Open();
        mock.Mock.ClearRequests();

        //小売 (API 値 Retail) の取引先
        page.Industry.Select.Edit("小売");
        page.RunButton.Submit.Click();
        var retail = mock.FindRows("Account", "Industry", "Retail").Count;
        retail.Is(2);
        _driver.WaitUntil(() => CountText(page) == retail.ToString());
        mock.Mock.Requests.Any(e => e.Path.Contains("/actions/custom/flow/CountAccounts", StringComparison.Ordinal)).IsTrue();

        //業種を選ばなければ全部の取引先
        page = Open();
        page.RunButton.Submit.Click();
        var all = mock.Mock.GetRows("Account").Count;
        _driver.WaitUntil(() => CountText(page) == all.ToString());
    }

    static string CountText(AccountCountFlowLayout page)
    {
        var inputs = page.Count.Element.FindElements(By.TagName("input"));
        var text = inputs.Count != 0 ? inputs[0].GetAttribute("value") ?? string.Empty : page.Count.Element.Text;
        return new string(text.Where(char.IsDigit).ToArray());
    }

    AccountCountFlowLayout Open()
    {
        WebDriverManager.Navigate("/");
        _driver.WaitUntil(() => _driver.FindElements(By.LinkText("取引先の件数 (フロー)")).FirstOrDefault())!.Click();
        WebDriverManager.WaitLoading();
        return _driver.AttachAccountCountFlowPage().Detail;
    }
}
