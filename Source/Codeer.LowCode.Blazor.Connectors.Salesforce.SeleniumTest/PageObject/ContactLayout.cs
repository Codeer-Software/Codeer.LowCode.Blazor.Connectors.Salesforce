using Codeer.LowCode.Blazor.SeleniumDrivers;
using OpenQA.Selenium;
using Selenium.StandardControls;
using Selenium.StandardControls.PageObjectUtility;
using Selenium.StandardControls.TestAssistant.GeneratorToolKit;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.PageObject
{
    //取引先責任者 (Example/Design/Modules/Contact.mod.json)。取引先の詳細の一覧の行から開く
    public class ContactDetailLayout : ComponentBase
    {
        public TextFieldDriver LastName => this.GetField("LastName").Wait();
        public TextFieldDriver FirstName => this.GetField("FirstName").Wait();
        public LinkFieldDriver<AccountListLayout, AccountSearchLayout> Account => this.GetField("Account").Wait();
        public TextFieldDriver Email => this.GetField("Email").Wait();

        public ContactDetailLayout(IWebElement element) : base(element) { }

        public static implicit operator ContactDetailLayout(ElementFinder finder) => finder.Find<ContactDetailLayout>();
    }

    public class ContactListLayout : ListLayoutBase
    {
        public TextFieldDriver LastName => this.GetField("LastName").Wait();
        public TextFieldDriver FirstName => this.GetField("FirstName").Wait();
        /// <summary>リンク越しの項目 (取引先の取引先名) のセル。</summary>
        public IWebElement AccountName => this.GetField("Account.Name").Wait().Find();

        public ContactListLayout(IWebElement element) : base(element) { }

        public static implicit operator ContactListLayout(ElementFinder finder) => finder.Find<ContactListLayout>();
    }

    public class ContactDetailPage : DetailPage<ContactDetailLayout>
    {
        public ContactDetailPage(IWebDriver driver) : base(driver) { }
    }

    public static class ContactPageExtensions
    {
        [PageObjectIdentify(UrlCompareType.Contains, "/Contact/")]
        public static ContactDetailPage AttachContactDetailPage(this IWebDriver driver)
        {
            driver.WaitForUrl(UrlCompareType.Contains, "/Contact/");
            return new ContactDetailPage(driver);
        }
    }
}
