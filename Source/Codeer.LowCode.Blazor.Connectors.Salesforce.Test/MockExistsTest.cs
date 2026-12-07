using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Match;
using static Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>
    /// 一覧をまたぐ条件 (半結合・反結合・値を集める経路・3 つ目以降・OR の下) を SQLite (exists) と突き合わせる。
    /// </summary>
    [TestFixture(false)]
    [TestFixture(true)]
    public class MockExistsTest : DifferentialFixture
    {
        public MockExistsTest(bool reversed) : base(reversed) { }

        [Test]
        public async Task 半結合()
        {
            Assert.That(await SameAsync("Account", Match("Opportunities.Amount.Value", MatchComparison.GreaterThan, Number(5000000))), Has.Count.EqualTo(2));
            Assert.That(H.Queries, Has.Some.Contains("Id IN (SELECT AccountId FROM Opportunity WHERE AccountId != null AND Amount > 5000000)"));
            Assert.That(await SameAsync("Opportunity", Match("Lines.Quantity.Value", MatchComparison.GreaterThan, Number(10))), Has.Count.EqualTo(2));
            Assert.That(H.Queries, Has.Some.Contains("Id IN (SELECT OpportunityId FROM OpportunityLineItem WHERE"));
        }

        [Test]
        public async Task 反結合は外の列が_Id_のとき()
        {
            Assert.That(await SameAsync("Account", Not(Match("Opportunities.Amount.Value", MatchComparison.GreaterThan, Number(5000000)))), Has.Count.EqualTo(5));
            Assert.That(H.Queries, Has.Some.Contains("Id NOT IN (SELECT AccountId FROM Opportunity WHERE"));
            //子の無い取引先も合う
            Assert.That(await SameAsync("Account", Not(Match("Contacts.LastName.Value", MatchComparison.Equal, Text(null)))), Has.Count.EqualTo(7));
        }

        [Test]
        public async Task 外の列が参照の否定は値を集める()
        {
            //AccountId で同じ取引先の取引先責任者。親の無い商談 (o5) は否定に合う (SQL の not exists と同じ)
            var positive = await SameAsync("Opportunity", Match("AccountContacts.Title.Value", MatchComparison.Equal, Text("部長")));
            Assert.That(positive, Has.Count.EqualTo(3));
            Assert.That(H.Queries, Has.Some.Contains("AccountId IN (SELECT AccountId FROM Contact WHERE"));
            H.Mock.ClearRequests();
            var negative = await SameAsync("Opportunity", Not(Match("AccountContacts.Title.Value", MatchComparison.Equal, Text("部長"))));
            Assert.That(negative.Select(Id), Does.Contain(IdOf("o5")));
            Assert.That(H.Queries, Has.None.Contains("NOT IN (SELECT"));
            Assert.That(H.Queries, Has.Some.Contains("AccountId = null OR AccountId NOT IN ("));
        }

        [Test]
        public async Task 三つ目以降は値を集める()
        {
            var condition = MultiMatchCondition.And(
                Match("Contacts.LastName.Value", MatchComparison.Like, Text("田")),
                Match("Opportunities.StageName.Value", MatchComparison.Equal, Text("Closed Won")),
                Match("OtherContacts.Email.Value", MatchComparison.Like, Text("example")));
            Assert.That(await SameAsync("Account", condition), Has.Count.EqualTo(1));
            var main = H.Queries.Where(e => e.StartsWith("SELECT Id, Name", StringComparison.Ordinal)).ToList();
            Assert.That(main, Has.Count.EqualTo(1));
            Assert.That(CountOf(main[0], "(SELECT "), Is.EqualTo(2));
            //3 つ目は先に子を読んで値を集める
            Assert.That(H.Queries, Has.Some.Match("^SELECT AccountId, Id FROM Contact WHERE Email LIKE"));
        }

        static int CountOf(string text, string part)
        {
            var count = 0;
            for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + 1, StringComparison.Ordinal)) count++;
            return count;
        }

        [Test]
        public async Task OR_の下は値を集める()
        {
            var condition = MultiMatchCondition.Or(
                Match("Opportunities.Amount.Value", MatchComparison.GreaterThan, Number(5000000)),
                Match("Name.Value", MatchComparison.Like, Text("O'Brien")));
            Assert.That(await SameAsync("Account", condition), Has.Count.EqualTo(3));
            Assert.That(H.Queries, Has.None.Contains("IN (SELECT"));
            //否定つき
            await SameAsync("Account", Not(condition));
        }

        [Test]
        public async Task 子に親の列の条件がある()
        {
            //子の条件に子の親 (商談の取引先) の列: 副照会にドット記法を書くか値を集める
            await SameAsync("Opportunity", Match("Deliveries.Opportunity.Account.Name.Value", MatchComparison.Like, Text("サンプル")));
            await SameAsync("Account", Not(Match("Opportunities.Account.Industry.Value", MatchComparison.Equal, Text("Logistics"))));
        }

        [Test]
        public async Task 親の列と一覧の条件とページ()
        {
            var search = Search("Opportunity", MultiMatchCondition.And(
                Match("Account.Name.Value", MatchComparison.NotEqual, Text(null)),
                Not(Match("Deliveries.Status.Value", MatchComparison.Equal, Text("Delivered")))), ("Account.Name.Value", true));
            search.LimitCount = 2;
            for (var page = 0; page < 4; page++) await SameAsync(search, page);
        }
    }
}
