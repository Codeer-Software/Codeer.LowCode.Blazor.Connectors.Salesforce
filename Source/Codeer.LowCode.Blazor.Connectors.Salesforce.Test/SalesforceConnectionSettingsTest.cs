using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>接続文字列の読み取りと設定の確かめ。値は架空のもの。</summary>
    public class SalesforceConnectionSettingsTest
    {
        static SalesforceConnectionSettings? Parse(string cs) => SalesforceConnectionSettings.FromDataSource(TestConnections.DataSource(cs));

        [Test]
        public void 接続文字列を読む()
        {
            var s = Parse("Provider=salesforce;Url=https://example.my.salesforce.com/;ClientId=id-1;ClientSecret=secret-1;ApiVersion= 62.0 ;Objects=Account, Contact,Account,Delivery__c;MaxRows=500;TimeoutSeconds=30")!;
            Assert.That(s.Name, Is.EqualTo("SF"));
            Assert.That(s.Url, Is.EqualTo("https://example.my.salesforce.com"));
            Assert.That(s.ClientId, Is.EqualTo("id-1"));
            Assert.That(s.ClientSecret, Is.EqualTo("secret-1"));
            Assert.That(s.ApiVersion, Is.EqualTo("62.0"));
            Assert.That(s.Objects, Is.EqualTo(new[] { "Account", "Contact", "Delivery__c" }));
            Assert.That(s.MaxRows, Is.EqualTo(500));
            Assert.That(s.TimeoutSeconds, Is.EqualTo(30));
            Assert.DoesNotThrow(s.Validate);
        }

        [Test]
        public void 省略した値は既定値()
        {
            var s = Parse("Provider=Salesforce;Url=https://example.my.salesforce.com;ClientId=a;ClientSecret=b;MaxRows=-1;TimeoutSeconds=x")!;
            Assert.That(s.ApiVersion, Is.EqualTo("68.0"));
            Assert.That(s.Objects, Is.Empty);
            Assert.That(s.MaxRows, Is.EqualTo(10000));
            Assert.That(s.TimeoutSeconds, Is.EqualTo(100));
        }

        [TestCase("")]
        [TestCase("Provider=FileMaker;Url=https://example.com")]
        [TestCase("Data Source=x.db")]
        [TestCase("Provider=Salesforce;=;;\"")]
        public void Salesforce_用でなければ_null(string cs) => Assert.That(Parse(cs), Is.Null);

        static SalesforceException? Invalid(Action<SalesforceConnectionSettings> edit)
        {
            var settings = TestConnections.CreateSettings(edit);
            return Assert.Throws<SalesforceException>(settings.Validate);
        }

        [Test]
        public void 必須の値()
        {
            Assert.That(Invalid(e => e.Url = " ")!.Message, Does.Contain("Url is required"));
            Assert.That(Invalid(e => e.ClientId = "")!.Message, Does.Contain("ClientId is required"));
            Assert.That(Invalid(e => e.ClientSecret = "")!.Message, Does.Contain("ClientSecret is required"));
        }

        [TestCase("http://example.my.salesforce.com")]
        [TestCase("ftp://example.my.salesforce.com")]
        [TestCase("example.my.salesforce.com")]
        public void Url_は_https(string url) => Assert.That(Invalid(e => e.Url = url)!.Message, Does.Contain("https"));

        [TestCase("https://example.my.salesforce.com/path")]
        [TestCase("https://example.my.salesforce.com/?q=1")]
        [TestCase("https://example.my.salesforce.com/#a")]
        [TestCase("https://user:pass@example.my.salesforce.com")]
        public void Url_にパスや問い合わせは書けない(string url) => Assert.That(Invalid(e => e.Url = url)!.Message, Does.Contain("without a path"));

        [TestCase("http://localhost")]
        [TestCase("http://localhost:5000")]
        [TestCase("http://127.0.0.1:8080")]
        public void このマシンのモックだけ_http_を許す(string url)
            => Assert.DoesNotThrow(TestConnections.CreateSettings(e => e.Url = url).Validate);

        [TestCase("v62.0")]
        [TestCase("62")]
        [TestCase("62.0.1")]
        [TestCase("12345.0")]
        public void ApiVersion_の形(string version)
            => Assert.That(Invalid(e => e.ApiVersion = version)!.Message, Does.Contain("ApiVersion"));

        [Test]
        public void 誤りの文言に出す値は安全な短い文字だけ()
        {
            Assert.That(Invalid(e => e.ApiVersion = "v62")!.Message, Does.Contain("('v62')"));
            //秘密を書き間違えたような値 (記号を含む・長い) は出さない
            var message = Invalid(e => e.ApiVersion = "s3cr3t/value+=")!.Message;
            Assert.That(message, Does.Not.Contain("s3cr3t"));
            Assert.That(Invalid(e => e.Objects = new() { "Account", "Bad Name" })!.Message, Does.Contain("Objects").And.Not.Contain("Bad Name"));
        }

        [Test]
        public void タイムアウトの上限()
        {
            Assert.That(Invalid(e => e.TimeoutSeconds = int.MaxValue)!.Message, Does.Contain("TimeoutSeconds"));
            Assert.DoesNotThrow(TestConnections.CreateSettings(e => e.TimeoutSeconds = int.MaxValue / 1000).Validate);
        }

        [Test]
        public void 同じ設定は同じ接続で秘密が違えば別の接続()
        {
            var cs = "Provider=Salesforce;Url=https://example.my.salesforce.com;ClientId=a;ClientSecret=b";
            var first = SalesforceConnection.FromDataSources(new[] { TestConnections.DataSource(cs) }).Single();
            var second = SalesforceConnection.FromDataSources(new[] { TestConnections.DataSource(cs) }).Single();
            var other = SalesforceConnection.FromDataSources(new[] { TestConnections.DataSource(cs.Replace("ClientSecret=b", "ClientSecret=c")) }).Single();
            Assert.That(second, Is.SameAs(first));
            Assert.That(other, Is.Not.SameAs(first));
            //Salesforce 用でないデータソースは外す・正しくない設定は例外
            Assert.That(SalesforceConnection.FromDataSources(new[] { TestConnections.DataSource("Data Source=x.db") }), Is.Empty);
            Assert.Throws<SalesforceException>(() => SalesforceConnection.FromDataSources(new[] { TestConnections.DataSource("Provider=Salesforce;Url=http://example.com;ClientId=a;ClientSecret=b") }));
        }
    }
}
