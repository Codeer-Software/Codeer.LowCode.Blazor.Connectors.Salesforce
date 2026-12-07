using Codeer.LowCode.Blazor.SeleniumDrivers;
using OpenQA.Selenium;
using Selenium.StandardControls;
using Selenium.StandardControls.PageObjectUtility;
using Selenium.StandardControls.TestAssistant.GeneratorToolKit;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.PageObject
{
    //取引先 (Example/Design/Modules/Account.mod.json)。ファイルは Salesforce のファイルのフィールド、取引先責任者と商談は一覧
    public class AccountDetailLayout : ComponentBase
    {
        public TextFieldDriver Name => this.GetField("Name").Wait();
        public TextFieldDriver AccountCode => this.GetField("AccountCode").Wait();
        public SelectFieldDriver Type => this.GetField("Type").Wait();
        public SelectFieldDriver Industry => this.GetField("Industry").Wait();
        public TextFieldDriver Phone => this.GetField("Phone").Wait();
        public NumberFieldDriver AnnualRevenue => this.GetField("AnnualRevenue").Wait();
        public NumberFieldDriver NumberOfEmployees => this.GetField("NumberOfEmployees").Wait();
        public TextFieldDriver Description => this.GetField("Description").Wait();
        public ListFieldDriver<ContactListLayout> Contacts => this.GetField("Contacts").Wait();
        public ListFieldDriver<OpportunityListLayout> Opportunities => this.GetField("Opportunities").Wait();
        public SubmitButtonFieldDriver SubmitButton => this.GetField("SubmitButton").Wait();

        public AccountDetailLayout(IWebElement element) : base(element) { }

        public static implicit operator AccountDetailLayout(ElementFinder finder) => finder.Find<AccountDetailLayout>();
    }

    public class AccountListLayout : ListLayoutBase
    {
        public TextFieldDriver Name => this.GetField("Name").Wait();
        public TextFieldDriver AccountCode => this.GetField("AccountCode").Wait();
        public SelectFieldDriver Type => this.GetField("Type").Wait();
        public SelectFieldDriver Industry => this.GetField("Industry").Wait();
        public TextFieldDriver Phone => this.GetField("Phone").Wait();

        public AccountListLayout(IWebElement element) : base(element) { }

        public static implicit operator AccountListLayout(ElementFinder finder) => finder.Find<AccountListLayout>();
    }

    public class AccountSearchLayout : ComponentBase
    {
        public TextFieldSearchDriver Name => this.GetField("Name").Wait();
        public SelectFieldSearchDriver Type => this.GetField("Type").Wait();
        public SelectFieldSearchDriver Industry => this.GetField("Industry").Wait();

        public AccountSearchLayout(IWebElement element) : base(element) { }

        public static implicit operator AccountSearchLayout(ElementFinder finder) => finder.Find<AccountSearchLayout>();
    }

    public class AccountDetailPage : DetailPage<AccountDetailLayout>
    {
        public AccountDetailPage(IWebDriver driver) : base(driver) { }
    }

    public class AccountListPage : ListPage<AccountListLayout, AccountSearchLayout>
    {
        public AccountListPage(IWebDriver driver) : base(driver) { }
    }

    public static class AccountPageExtensions
    {
        [PageObjectIdentify(UrlCompareType.Contains, "/Account/")]
        public static AccountDetailPage AttachAccountDetailPage(this IWebDriver driver)
        {
            driver.WaitForUrl(UrlCompareType.Contains, "/Account/");
            return new AccountDetailPage(driver);
        }

        [PageObjectIdentify(UrlCompareType.IgnoreQueryEndsWith, "/Account")]
        public static AccountListPage AttachAccountListPage(this IWebDriver driver)
        {
            driver.WaitForUrl(UrlCompareType.IgnoreQueryEndsWith, "/Account");
            return new AccountListPage(driver);
        }
    }
}
