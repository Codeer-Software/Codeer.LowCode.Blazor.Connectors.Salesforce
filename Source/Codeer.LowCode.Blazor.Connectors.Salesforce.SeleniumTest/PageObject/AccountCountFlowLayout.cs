using Codeer.LowCode.Blazor.SeleniumDrivers;
using OpenQA.Selenium;
using Selenium.StandardControls;
using Selenium.StandardControls.PageObjectUtility;
using Selenium.StandardControls.TestAssistant.GeneratorToolKit;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.PageObject
{
    //取引先の件数 (フロー) (Example/Design/Modules/AccountCountFlow.mod.json)。ボタンでフロー CountAccounts を実行し、出力を件数に受ける
    public class AccountCountFlowLayout : ComponentBase
    {
        public SelectFieldDriver Industry => this.GetField("Industry").Wait();
        public NumberFieldDriver Count => this.GetField("Count").Wait();
        public SubmitButtonFieldDriver RunButton => this.GetField("RunButton").Wait();

        public AccountCountFlowLayout(IWebElement element) : base(element) { }

        public static implicit operator AccountCountFlowLayout(ElementFinder finder) => finder.Find<AccountCountFlowLayout>();
    }

    public class AccountCountFlowPage : DetailPage<AccountCountFlowLayout>
    {
        public AccountCountFlowPage(IWebDriver driver) : base(driver) { }
    }

    public static class AccountCountFlowPageExtensions
    {
        [PageObjectIdentify(UrlCompareType.Contains, "/AccountCountFlow")]
        public static AccountCountFlowPage AttachAccountCountFlowPage(this IWebDriver driver)
        {
            driver.WaitForUrl(UrlCompareType.Contains, "/AccountCountFlow");
            return new AccountCountFlowPage(driver);
        }
    }
}
