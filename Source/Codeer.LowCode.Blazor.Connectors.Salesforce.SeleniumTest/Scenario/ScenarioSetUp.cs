namespace Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.Scenario;

/// <summary>モックのシナリオ (この名前空間) の前にモック・Web アプリ・Chrome を立て、終わったら止める。</summary>
[SetUpFixture]
public class ScenarioSetUp
{
    [OneTimeSetUp]
    public Task SetUp() => WebDriverManager.StartAsync();

    [OneTimeTearDown]
    public Task TearDown() => WebDriverManager.StopAsync();
}
