using OpenQA.Selenium;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.Scenario;

/// <summary>
/// 取引先別の商談金額 (商談の金額を 取引先 × フェーズ でクロス集計し、金額の多い 5 社を出す。集計は Salesforce の GROUP BY)。
/// モックの初期データでは、金額の合計は 株式会社サンプル商事 (153,400,000)・東京ロジスティクス株式会社 (6,500,000.5)・大阪"テクノ"有限会社 (3,000,000) の順。
/// </summary>
public class SalesByAccountTest
{
    IWebDriver _driver = default!;

    [SetUp]
    public void SetUp() => _driver = WebDriverManager.Driver;

    [TearDown]
    public void TearDown() => WebDriverManager.FailedCleanup();

    [Test]
    public void 取引先とフェーズのクロス集計に金額の多い取引先が出る()
    {
        WebDriverManager.Navigate("/");
        _driver.WaitUntil(() => _driver.FindElements(By.LinkText("取引先別の商談金額")).FirstOrDefault())!.Click();
        WebDriverManager.WaitLoading();

        var table = _driver.WaitUntil(() => _driver.FindElement(By.CssSelector("[data-name='Sales'] table")));
        _driver.WaitUntil(() => table.Text.Contains("株式会社サンプル商事"));
        TestContext.Out.WriteLine(table.Text);

        //行の見出し (取引先) は金額の多い順
        var text = table.Text;
        var names = new[] { "株式会社サンプル商事", "東京ロジスティクス株式会社", "大阪\"テクノ\"有限会社" };
        var positions = names.Select(e => text.IndexOf(e, StringComparison.Ordinal)).ToList();
        positions.All(e => 0 <= e).IsTrue(string.Join(" / ", names));
        positions.Is(positions.OrderBy(e => e));
        //列の見出し (フェーズ) は Enum の表示ラベル
        foreach (var stage in new[] { "評価", "交渉", "成立", "提案", "不成立" }) text.Contains(stage).IsTrue($"フェーズの表示ラベル {stage} が見出しに無い");
        //金額の合計 (サンプル商事の 3 件)
        text.Replace(",", string.Empty).Contains("153400000").IsTrue();
    }
}
