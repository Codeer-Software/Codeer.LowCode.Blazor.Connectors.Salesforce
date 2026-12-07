using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Match;
using static Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>
    /// リンク先の列 (関係名のドット記法・多段・親の無い行・親の列での並び (照会を 2 つに分ける)・多態の参照 (メモリの突き合わせ)) を SQLite と突き合わせる。
    /// 親の無い行の並びの位置: SQL (left join) では親の列が空なので昇順の先頭・降順の末尾。コネクターも並びの列が空の行の側を並びの向きの順につなぐので同じになる
    /// (親はあるが並びの列が空の行が混ざるときは MockParentSortTest)。
    /// </summary>
    [TestFixture(false)]
    [TestFixture(true)]
    public class MockJoinTest : DifferentialFixture
    {
        public MockJoinTest(bool reversed) : base(reversed) { }

        List<string> DataQueries => H.Queries.Where(e => !e.StartsWith("SELECT COUNT()", StringComparison.Ordinal)).ToList();

        [Test]
        public async Task 親の列をドット記法で読む()
        {
            var items = await SameAsync("Contact", null, ("LastName.Value", false));
            Assert.That(items, Has.Count.EqualTo(7));
            Assert.That(H.Queries.Single(), Does.Contain("Account.Name").And.Contain("Account.Owner.Name"));
            //親の無い行は親の列もリンクの表示名も空
            var c4 = items.Single(e => Id(e) == IdOf("c4"));
            Assert.That(TextOf(c4, "Account.Name"), Is.Null);
            Assert.That(Field<LinkFieldData>(c4, "Account")?.Value, Is.Null.Or.Empty);
        }

        [Test]
        public async Task 二段のリンク先の列()
        {
            var items = await SameAsync("Delivery", null, ("Name.Value", false));
            Assert.That(H.Queries.Single(), Does.Contain("Opportunity__r.Account.Name"));
            Assert.That(items.Single(e => Id(e) == IdOf("d1")).Fields.ContainsKey("Opportunity.Account.Name"), Is.True);
            await SameAsync("Delivery", Match("Opportunity.Account.Name.Value", MatchComparison.Like, Text("サンプル")));
            await SameAsync("Delivery", Match("Opportunity.Account.Name.Value", MatchComparison.Equal, Text(null)));
            await SameAsync("Delivery", Match("Opportunity.Account.Name.Value", MatchComparison.NotEqual, Text("株式会社サンプル商事")));
        }

        [Test]
        public async Task 親の列の条件()
        {
            Assert.That(await SameAsync("Contact", Match("Account.Name.Value", MatchComparison.Like, Text("サンプル"))), Has.Count.EqualTo(2));
            Assert.That(H.Queries, Has.Some.Contains("Account.Name LIKE '%サンプル%'"));
            Assert.That(await SameAsync("Contact", Match("Account.Name.Value", MatchComparison.Equal, Text(null))), Has.Count.EqualTo(2));
            //否定は親のある行だけ
            Assert.That(await SameAsync("Contact", Match("Account.Industry.Value", MatchComparison.NotEqual, Text("Manufacturing"))), Has.Count.EqualTo(3));
            Assert.That(await SameAsync("Contact", Not(Match("Account.Name.Value", MatchComparison.Like, Text("株式会社")))), Has.Count.EqualTo(2));
            Assert.That(await SameAsync("Contact", Match("Account.Owner.Name.Value", MatchComparison.Equal, Text("山田 太郎"))), Has.Count.EqualTo(3));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task 親の列の並びは並びの列が空の行と空でない行に分けて読む(bool descending)
        {
            var items = await SameAsync("Contact", null, ("Account.Name.Value", descending));
            //親の無い行は昇順の先頭・降順の末尾
            var noParent = new[] { IdOf("c4"), IdOf("c6") };
            var ids = items.Select(Id).ToList();
            Assert.That(descending ? ids.TakeLast(2) : ids.Take(2), Is.EquivalentTo(noParent));
            //空の側は並びの列そのものの空の判定 (親の無い行も合う)。空でない側は親があることも書く (親の無い行での != に頼らない)
            Assert.That(DataQueries, Has.Some.Contains("WHERE Account.Name = null ORDER BY"));
            Assert.That(DataQueries, Has.Some.Contains("WHERE AccountId != null AND Account.Name != null ORDER BY"));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public async Task 親の列の並びのページ(int page)
        {
            foreach (var descending in new[] { false, true })
            {
                var search = Search("Contact", null, ("Account.Name.Value", descending));
                search.LimitCount = 2;
                Assert.That(await SameAsync(search, page), Has.Count.EqualTo(page < 3 ? 2 : 1));
            }
        }

        [Test]
        public async Task 二段の親の列の並び()
        {
            await SameAsync("Delivery", null, ("Opportunity.Account.Name.Value", false));
            await SameAsync("Delivery", null, ("Opportunity.Account.Name.Value", true));
            var search = Search("Delivery", Match("Quantity.Value", MatchComparison.GreaterThan, Number(0)), ("Opportunity.Account.Name.Value", true));
            search.LimitCount = 2;
            await SameAsync(search, 1);
        }

        [Test]
        public async Task 必ず親がある参照の列の並びは分けない()
        {
            await SameAsync("Account", null, ("Owner.Name.Value", false));
            Assert.That(DataQueries, Has.Count.EqualTo(1));
            Assert.That(DataQueries[0], Does.Contain("ORDER BY Owner.Name ASC NULLS FIRST"));
        }

        [Test]
        public async Task 二番目以降の親の列の並びは全部読んでメモリで並べる()
        {
            var search = Search("Contact", null, ("LastName.Value", false), ("Account.Name.Value", true));
            search.LimitCount = 3;
            await SameAsync(search, 1);
            //選択リスト (StageName) は Salesforce では設定の順なので、ここでは文字の列で並べる
            await SameAsync("Opportunity", null, ("Name.Value", false), ("Account.Industry.Value", false));
        }

        [Test]
        public async Task 多態の参照はメモリで突き合わせる()
        {
            var items = await SameAsync("Task", null, ("Subject.Value", false));
            //取引先を指す行だけ表示名が入る (商談を指す行・空の行は空)
            Assert.That(items.Count(e => TextOf(e, "What.Name") != null), Is.EqualTo(1));
            Assert.That(H.Queries, Has.None.Contains("What.Name"));
            Assert.That(await SameAsync("Task", Match("What.Name.Value", MatchComparison.Like, Text("サンプル"))), Has.Count.EqualTo(1));
            await SameAsync("Task", Match("What.Name.Value", MatchComparison.Equal, Text(null)));
            await SameAsync("Task", null, ("What.Name.Value", true));
            var search = Search("Task", null, ("What.Name.Value", false));
            search.LimitCount = 3;
            await SameAsync(search, 1);
        }
    }
}
