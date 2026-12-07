using Codeer.LowCode.Blazor.SeleniumDrivers;
using OpenQA.Selenium;
using Selenium.StandardControls;
using Selenium.StandardControls.PageObjectUtility;
using Selenium.StandardControls.TestAssistant.GeneratorToolKit;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.PageObject
{
    //商談 (Example/Design/Modules/Opportunity.mod.json)。商談品目は詳細の中で編集する一覧 (OpportunityLineItem の行)、納品は見るだけの一覧
    public class OpportunityDetailLayout : ComponentBase
    {
        public TextFieldDriver Name => this.GetField("Name").Wait();
        public LinkFieldDriver<AccountListLayout, AccountSearchLayout> Account => this.GetField("Account").Wait();
        public SelectFieldDriver StageName => this.GetField("StageName").Wait();
        public NumberFieldDriver Amount => this.GetField("Amount").Wait();
        public DateFieldDriver CloseDate => this.GetField("CloseDate").Wait();
        public NumberFieldDriver AmountWithTax => this.GetField("AmountWithTax").Wait();
        public ListFieldDriver<OpportunityLineItemListLayout> LineItems => this.GetField("LineItems").Wait();
        public ListFieldDriver<DeliveryListLayout> Deliveries => this.GetField("Deliveries").Wait();
        public SubmitButtonFieldDriver SubmitButton => this.GetField("SubmitButton").Wait();

        public OpportunityDetailLayout(IWebElement element) : base(element) { }

        public static implicit operator OpportunityDetailLayout(ElementFinder finder) => finder.Find<OpportunityDetailLayout>();
    }

    //商談品目の行 (OpportunityLineItem の一覧の行。詳細の中で編集する)
    public class OpportunityLineItemListLayout : ListLayoutBase
    {
        public TextFieldDriver Name => this.GetField("Name").Wait();
        public NumberFieldDriver Quantity => this.GetField("Quantity").Wait();
        public NumberFieldDriver UnitPrice => this.GetField("UnitPrice").Wait();
        public NumberFieldDriver TotalPrice => this.GetField("TotalPrice").Wait();

        public OpportunityLineItemListLayout(IWebElement element) : base(element) { }

        public static implicit operator OpportunityLineItemListLayout(ElementFinder finder) => finder.Find<OpportunityLineItemListLayout>();
    }

    //納品の行 (Delivery の一覧の行)
    public class DeliveryListLayout : ListLayoutBase
    {
        public IWebElement Name => this.GetField("Name").Wait().Find();

        public DeliveryListLayout(IWebElement element) : base(element) { }

        public static implicit operator DeliveryListLayout(ElementFinder finder) => finder.Find<DeliveryListLayout>();
    }

    public class OpportunityListLayout : ListLayoutBase
    {
        public TextFieldDriver Name => this.GetField("Name").Wait();
        /// <summary>リンク越しの項目 (取引先の取引先名) のセル。</summary>
        public IWebElement AccountName => this.GetField("Account.Name").Wait().Find();
        public SelectFieldDriver StageName => this.GetField("StageName").Wait();

        public OpportunityListLayout(IWebElement element) : base(element) { }

        public static implicit operator OpportunityListLayout(ElementFinder finder) => finder.Find<OpportunityListLayout>();
    }

    public class OpportunitySearchLayout : ComponentBase
    {
        public TextFieldSearchDriver Name => this.GetField("Name").Wait();
        public TextFieldSearchDriver AccountName => this.GetField("Account.Name").Wait();

        public OpportunitySearchLayout(IWebElement element) : base(element) { }

        public static implicit operator OpportunitySearchLayout(ElementFinder finder) => finder.Find<OpportunitySearchLayout>();
    }

    public class OpportunityDetailPage : DetailPage<OpportunityDetailLayout>
    {
        public OpportunityDetailPage(IWebDriver driver) : base(driver) { }
    }

    public class OpportunityListPage : ListPage<OpportunityListLayout, OpportunitySearchLayout>
    {
        public OpportunityListPage(IWebDriver driver) : base(driver) { }
    }

    public static class OpportunityPageExtensions
    {
        [PageObjectIdentify(UrlCompareType.Contains, "/Opportunity/")]
        public static OpportunityDetailPage AttachOpportunityDetailPage(this IWebDriver driver)
        {
            driver.WaitForUrl(UrlCompareType.Contains, "/Opportunity/");
            return new OpportunityDetailPage(driver);
        }

        [PageObjectIdentify(UrlCompareType.IgnoreQueryEndsWith, "/Opportunity")]
        public static OpportunityListPage AttachOpportunityListPage(this IWebDriver driver)
        {
            driver.WaitForUrl(UrlCompareType.IgnoreQueryEndsWith, "/Opportunity");
            return new OpportunityListPage(driver);
        }
    }
}
