using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Match;
using static Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>
    /// 一覧 (条件の種類・否定・並び・ページ・件数) を、モック + コネクター + 本体の ModuleDataIO で読み、同じデータの SQLite (本体の SQL の経路) と突き合わせる。
    /// モックの切り替えを逆にしても (reversed) 同じ期待値。
    /// </summary>
    [TestFixture(false)]
    [TestFixture(true)]
    public class MockListTest : DifferentialFixture
    {
        public MockListTest(bool reversed) : base(reversed) { }

        static IEnumerable<string> Names(List<Codeer.LowCode.Blazor.Repository.Data.ModuleData> items) => items.Select(e => TextOf(e, "Name")!);

        [Test]
        public async Task 条件なしの全部の行を名前の順で()
        {
            var items = await SameAsync("Account", null, ("Name.Value", false));
            Assert.That(items, Has.Count.EqualTo(7));
            //ページなしは件数を別に読まない
            Assert.That(H.Queries, Has.None.StartWith("SELECT COUNT()"));
            //ページつきの件数は COUNT() で読む
            var search = Search("Account", null, ("Name.Value", false));
            search.LimitCount = 3;
            await SameAsync(search);
            Assert.That(H.Queries, Has.Some.EqualTo("SELECT COUNT() FROM Account"));
        }

        [Test]
        public async Task 文字の一致は大文字小文字を区別しない()
        {
            var items = await SameAsync("Account", Match("Name.Value", MatchComparison.Equal, Text("SAMPLE TRADING")));
            Assert.That(Names(items), Is.EqualTo(new[] { "sample trading" }));
            Assert.That(H.Queries, Has.Some.Contains("WHERE Name = 'SAMPLE TRADING'"));
        }

        [Test]
        public async Task 大文字小文字を区別する列の一致()
        {
            var items = await SameAsync("Account", Match("AccountCode.Value", MatchComparison.Equal, Text("ACC-002")));
            Assert.That(items.Select(Id), Is.EqualTo(new[] { IdOf("logi") }));
        }

        [Test]
        public async Task 部分一致の特別な文字と引用符()
        {
            Assert.That(Names(await SameAsync("Account", Match("Name.Value", MatchComparison.Like, Text("%_達成")))), Is.EqualTo(new[] { "100%_達成ストア\\本店" }));
            Assert.That(H.Queries, Has.Some.Contains(@"Name LIKE '%\%\_達成%'"));
            Assert.That(Names(await SameAsync("Account", Match("Name.Value", MatchComparison.Like, Text("ア\\本")))), Is.EqualTo(new[] { "100%_達成ストア\\本店" }));
            Assert.That(Names(await SameAsync("Account", Match("Name.Value", MatchComparison.Like, Text("o'brien")))), Is.EqualTo(new[] { "O'Brien & Co." }));
            Assert.That(Names(await SameAsync("Account", Match("Name.Value", MatchComparison.Equal, Text("大阪\"テクノ\"有限会社")))), Is.EqualTo(new[] { "大阪\"テクノ\"有限会社" }));
        }

        [Test]
        public async Task 否定の比較は空の行を含まない()
        {
            var items = await SameAsync("Account", Match("Industry.Value", MatchComparison.NotEqual, Text("Retail")), ("Name.Value", false));
            Assert.That(items, Has.Count.EqualTo(3));
            Assert.That(H.Queries, Has.Some.Contains("(Industry != null AND Industry != 'Retail')"));
            //条件の否定も同じ (本体が葉に押し下げる)
            Assert.That(await SameAsync("Account", Not(Match("Industry.Value", MatchComparison.Equal, Text("Retail")))), Has.Count.EqualTo(3));
            Assert.That(await SameAsync("Account", Not(Match("Name.Value", MatchComparison.Like, Text("株式会社")))), Has.Count.EqualTo(5));
            Assert.That(await SameAsync("Opportunity", Not(Match("Amount.Value", MatchComparison.GreaterThan, Number(3000000)))), Has.Count.EqualTo(4));
        }

        [TestCase(MatchComparison.Equal, 2400000)]
        [TestCase(MatchComparison.NotEqual, 2400000)]
        [TestCase(MatchComparison.LessThan, 3000000)]
        [TestCase(MatchComparison.LessThanOrEqual, 3000000)]
        [TestCase(MatchComparison.GreaterThan, 5500000.5)]
        [TestCase(MatchComparison.GreaterThanOrEqual, 5500000.5)]
        public async Task 数の比較(MatchComparison comparison, decimal value)
            => await SameAsync("Opportunity", Match("Amount.Value", comparison, Number(value)), ("Amount.Value", false));

        [Test]
        public async Task 値の並びと否定の値の並び()
        {
            var values = new ListValue<string> { Value = new List<string> { "Closed Won", "Proposal" } };
            Assert.That(await SameAsync("Opportunity", Match("StageName.Value", MatchComparison.In, values)), Has.Count.EqualTo(3));
            Assert.That(H.Queries, Has.Some.Contains("StageName IN ('Closed Won', 'Proposal')"));
            Assert.That(await SameAsync("Opportunity", Match("StageName.Value", MatchComparison.NotIn, values)), Has.Count.EqualTo(5));
            //文字の列の値の並び (大文字小文字を区別しない)
            Assert.That(await SameAsync("Account", Match("Industry.Value", MatchComparison.In, new ListValue<string> { Value = new List<string> { "retail", "LOGISTICS" } })), Has.Count.EqualTo(3));
        }

        [Test]
        public async Task 空の判定()
        {
            Assert.That(await SameAsync("Account", Match("Industry.Value", MatchComparison.Equal, Text(null))), Has.Count.EqualTo(2));
            Assert.That(H.Queries, Has.Some.Contains("Industry = null"));
            Assert.That(await SameAsync("Account", Match("Industry.Value", MatchComparison.NotEqual, Text(null))), Has.Count.EqualTo(5));
            Assert.That(await SameAsync("Opportunity", Match("Amount.Value", MatchComparison.Equal, Number(null))), Has.Count.EqualTo(1));
            Assert.That(await SameAsync("Contact", Match("Birthdate.Value", MatchComparison.Equal, Date(null))), Has.Count.EqualTo(4));
        }

        [Test]
        public async Task 日付の比較()
        {
            Assert.That(await SameAsync("Opportunity", Match("CloseDate.Value", MatchComparison.GreaterThanOrEqual, Date(new DateOnly(2026, 3, 31))), ("CloseDate.Value", false)), Has.Count.EqualTo(4));
            Assert.That(H.Queries, Has.Some.Contains("CloseDate >= 2026-03-31"));
            Assert.That(await SameAsync("Contact", Match("Birthdate.Value", MatchComparison.Equal, Date(new DateOnly(1990, 12, 24)))), Has.Count.EqualTo(2));
            Assert.That(await SameAsync("Opportunity", Match("CloseDate.Value", MatchComparison.NotEqual, Date(new DateOnly(2026, 1, 15)))), Has.Count.EqualTo(6));
        }

        [Test]
        public async Task 日時の比較は秒まで()
        {
            var t = new DateTime(2026, 1, 20, 1, 30, 0, DateTimeKind.Utc);
            Assert.That(await SameAsync("Delivery", Match("DeliveredAt.Value", MatchComparison.Equal, DateTimeV(t))), Has.Count.EqualTo(2));
            Assert.That(H.Queries, Has.Some.Contains("DeliveredAt__c = 2026-01-20T01:30:00Z"));
            H.Mock.ClearRequests();
            Assert.That(await SameAsync("Delivery", Match("DeliveredAt.Value", MatchComparison.GreaterThanOrEqual, DateTimeV(t))), Has.Count.EqualTo(2));
            Assert.That(await SameAsync("Delivery", Match("DeliveredAt.Value", MatchComparison.LessThan, DateTimeV(t))), Has.Count.EqualTo(2));
        }

        static readonly DateTime SubSecond = new DateTime(2026, 1, 15, 14, 59, 59, DateTimeKind.Utc).AddMilliseconds(500);

        //秒未満のある値との比較は同じ意味の秒の比較に直す (Salesforce の日時は秒まで)。d6 は 14:59:59 ちょうど
        [TestCase(MatchComparison.GreaterThan, "DeliveredAt__c > 2026-01-15T14:59:59Z", 3)]
        [TestCase(MatchComparison.GreaterThanOrEqual, "DeliveredAt__c > 2026-01-15T14:59:59Z", 3)]
        [TestCase(MatchComparison.LessThan, "DeliveredAt__c <= 2026-01-15T14:59:59Z", 1)]
        [TestCase(MatchComparison.LessThanOrEqual, "DeliveredAt__c <= 2026-01-15T14:59:59Z", 1)]
        [TestCase(MatchComparison.NotEqual, "DeliveredAt__c != null", 4)]
        public async Task 秒未満のある日時の比較(MatchComparison comparison, string soql, int count)
        {
            Assert.That(await SameAsync("Delivery", Match("DeliveredAt.Value", comparison, DateTimeV(SubSecond))), Has.Count.EqualTo(count));
            Assert.That(H.Queries, Has.Some.Contains(soql));
        }

        [Test]
        public async Task 秒未満のある日時との一致は要求を送らずに合う行なし()
        {
            Assert.That(await SameAsync("Delivery", Match("DeliveredAt.Value", MatchComparison.Equal, DateTimeV(SubSecond))), Is.Empty);
            Assert.That(H.Queries, Is.Empty);
        }

        [Test]
        public async Task チェックボックスの比較と空の判定()
        {
            Assert.That(await SameAsync("Delivery", Match("IsUrgent.Value", MatchComparison.Equal, Bool(true))), Has.Count.EqualTo(2));
            Assert.That(await SameAsync("Delivery", Match("IsUrgent.Value", MatchComparison.Equal, Bool(false))), Has.Count.EqualTo(4));
            //自分の表のチェックボックスは空にならない: 空は合う行なし (要求を送らない)・空でないは全部
            H.Mock.ClearRequests();
            Assert.That(await SameAsync("Delivery", Match("IsUrgent.Value", MatchComparison.Equal, Bool(null))), Is.Empty);
            Assert.That(H.Queries, Is.Empty);
            Assert.That(await SameAsync("Delivery", Match("IsUrgent.Value", MatchComparison.NotEqual, Bool(null))), Has.Count.EqualTo(6));
            Assert.That(H.Queries, Has.None.Contains("IsUrgent__c = null").And.None.Contains("IsUrgent__c != null"));
        }

        [Test]
        public async Task 親のチェックボックスの空の判定は参照の列で()
        {
            H.Mock.ClearRequests();
            var empty = await SameAsync("Delivery", Match("Opportunity.IsPrivate.Value", MatchComparison.Equal, Bool(null)));
            Assert.That(empty.Select(Id), Is.EqualTo(new[] { IdOf("d4") }));
            Assert.That(H.Queries, Has.Some.Contains("Opportunity__c = null"));
            Assert.That(H.Queries, Has.None.Contains("Opportunity__r.IsPrivate = null"));
            Assert.That(await SameAsync("Delivery", Match("Opportunity.IsPrivate.Value", MatchComparison.NotEqual, Bool(null))), Has.Count.EqualTo(5));
            //false の一致は親のある行だけ
            Assert.That(await SameAsync("Delivery", Match("Opportunity.IsPrivate.Value", MatchComparison.Equal, Bool(false))), Has.Count.EqualTo(5));
        }

        [Test]
        public async Task 選択リストと複数選択リスト()
        {
            Assert.That(await SameAsync("Delivery", Match("Status.Value", MatchComparison.Equal, Text("delivered"))), Has.Count.EqualTo(2));
            Assert.That(await SameAsync("Delivery", Match("Options.Value", MatchComparison.Equal, Text("Fragile"))), Has.Count.EqualTo(1));
            Assert.That(await SameAsync("Delivery", Match("Options.Value", MatchComparison.Equal, Text(null))), Has.Count.EqualTo(2));
        }

        [Test]
        public async Task 複数選択リストの複数の値との一致()
        {
            //値は API 値を ; でつないだ文字のまま比べる (等しい・等しくない・空の判定だけ)
            var equal = await SameAsync("Delivery", Match("Options.Value", MatchComparison.Equal, Text("Gift;Express")));
            Assert.That(equal.Select(Id), Is.EqualTo(new[] { IdOf("d1") }));
            Assert.That(H.Queries, Has.Some.Contains("Options__c = 'Gift;Express'"));
            var notEqual = await SameAsync("Delivery", Match("Options.Value", MatchComparison.NotEqual, Text("Gift;Express")));
            Assert.That(notEqual.Select(Id), Is.EquivalentTo(new[] { IdOf("d2"), IdOf("d4"), IdOf("d6") }));
            Assert.That(H.Queries, Has.Some.Contains("(Options__c != null AND Options__c != 'Gift;Express')"));

            //値の並びとの一致 (In) は使えない (要求を送らずにエラー)
            H.Mock.ClearRequests();
            var values = new ListValue<string> { Value = new List<string> { "Gift;Express", "Fragile" } };
            var e = Assert.ThrowsAsync<SalesforceException>(() => H.IO.GetListAsync(Search("Delivery", Match("Options.Value", MatchComparison.In, values)), 0));
            Assert.That(e!.Message, Does.Contain("Options__c"));
            Assert.ThrowsAsync<SalesforceException>(() => H.IO.GetListAsync(Search("Delivery", Match("Options.Value", MatchComparison.NotIn, values)), 0));
            Assert.That(H.Queries, Is.Empty);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task 選択リストの並びは設定の順(bool descending)
        {
            //期待値はモックの定義 (describe の値の順) から。文字の順とは違う
            var order = H.Mock.GetObject("Opportunity").FindField("StageName")!.PicklistValues.Select(e => e.Value).ToList();
            Assert.That(order, Is.Not.EqualTo(order.OrderBy(e => e, StringComparer.Ordinal)));
            var rows = H.Rows("Opportunity").Select(e => (Id: e.Text("Id")!, Rank: order.IndexOf(e.Text("StageName")!))).ToList();
            Assert.That(rows.Select(e => e.Rank), Has.None.EqualTo(-1));
            var expected = (descending ? rows.OrderByDescending(e => e.Rank) : rows.OrderBy(e => e.Rank)).ThenBy(e => e.Id, StringComparer.Ordinal).Select(e => e.Id).ToList();

            //SOQL の ORDER BY に書く経路
            var soql = (await H.IO.GetListAsync(Search("Opportunity", null, ("StageName.Value", descending)), 0)).Items.Select(Id).ToList();
            Assert.That(H.Queries.Single(), Does.Contain("ORDER BY StageName " + (descending ? "DESC NULLS LAST" : "ASC NULLS FIRST")));
            Assert.That(soql, Is.EqualTo(expected));

            //条件に合う行を全部読んでメモリで並べる経路 (1 回の照会に収まらない条件)
            H.Mock.ClearRequests();
            var memory = (await H.IO.GetListAsync(Search("Opportunity", TooLongToSend("Name.Value"), ("StageName.Value", descending)), 0)).Items.Select(Id).ToList();
            Assert.That(H.Queries, Has.None.Contains("ORDER BY"));
            Assert.That(memory, Is.EqualTo(expected));
        }

        [Test]
        public async Task Id_と参照の列は_15_桁の値でも同じ行に合う()
        {
            //SQL では 15 桁の文字と 18 桁の Id は別の値なので、ここは突き合わせずに期待値を書く
            var acme = IdOf("acme");
            var shortId = acme[..15];
            async Task<List<string>> IdsAsync(MatchConditionBase condition) => (await H.IO.GetListAsync(Search("Contact", condition), 0)).Items.Select(Id).ToList();

            //SOQL に書く経路 (Salesforce が 15 桁を受け付ける)
            Assert.That(await IdsAsync(Match("Account.Value", MatchComparison.Equal, Text(shortId))), Is.EqualTo(new[] { IdOf("c1"), IdOf("c2") }));
            Assert.That(await IdsAsync(Match("Account.Value", MatchComparison.In, new ListValue<string> { Value = new List<string> { shortId, acme } })), Is.EqualTo(new[] { IdOf("c1"), IdOf("c2") }));
            Assert.That(await IdsAsync(Match("Id.Value", MatchComparison.Equal, Text(IdOf("c3")[..15]))), Is.EqualTo(new[] { IdOf("c3") }));

            //メモリで評価する経路 (値の並びが 1 回の照会に収まらない): 15 桁の値を、Salesforce が返す 18 桁の値と突き合わせる
            var many = new List<string> { shortId };
            many.AddRange(Enumerable.Range(0, 500).Select(i => "001ZZZZZZZZZ" + i.ToString("D3") + "AAA"));
            H.Mock.ClearRequests();
            Assert.That(await IdsAsync(Match("Account.Value", MatchComparison.NotIn, new ListValue<string> { Value = many })), Is.EqualTo(new[] { IdOf("c3"), IdOf("c5"), IdOf("c7") }));
            Assert.That(H.Queries, Has.None.Contains(shortId));
            Assert.That(await IdsAsync(MultiMatchCondition.And(
                Match("Account.Value", MatchComparison.In, new ListValue<string> { Value = many }),
                Match("LastName.Value", MatchComparison.NotIn, new ListValue<string> { Value = many }))), Is.EqualTo(new[] { IdOf("c1"), IdOf("c2") }));
        }

        [Test]
        public void 書けない条件は要求を送らずにエラー()
        {
            //選択リストの部分一致・複数選択リストの部分一致・絞り込みできない列 (長いテキストエリア)
            Assert.ThrowsAsync<SalesforceException>(() => H.IO.GetListAsync(Search("Delivery", Match("Status.Value", MatchComparison.Like, Text("Deliv"))), 0));
            Assert.ThrowsAsync<SalesforceException>(() => H.IO.GetListAsync(Search("Delivery", Match("Options.Value", MatchComparison.Like, Text("Gift"))), 0));
            var e = Assert.ThrowsAsync<SalesforceException>(() => H.IO.GetListAsync(Search("Delivery", Match("Notes.Value", MatchComparison.Like, Text("受領"))), 0));
            Assert.That(e!.Message, Does.Contain("Notes__c"));
            Assert.That(H.Queries, Is.Empty);
        }

        [Test]
        public async Task かつとまたはの入れ子()
        {
            var condition = MultiMatchCondition.Or(
                MultiMatchCondition.And(Match("StageName.Value", MatchComparison.Equal, Text("Closed Won")), Match("Amount.Value", MatchComparison.GreaterThan, Number(1500000))),
                Match("Name.Value", MatchComparison.Like, Text("案件")),
                Not(MultiMatchCondition.Or(Match("Probability.Value", MatchComparison.LessThan, Number(50)), Match("CloseDate.Value", MatchComparison.GreaterThan, Date(new DateOnly(2026, 2, 1))))));
            Assert.That(await SameAsync("Opportunity", condition, ("Name.Value", true)), Has.Count.EqualTo(5));
        }

        [TestCase("Name.Value", false)]
        [TestCase("Name.Value", true)]
        [TestCase("Amount.Value", false)]
        [TestCase("Amount.Value", true)]
        [TestCase("CloseDate.Value", true)]
        [TestCase("IsPrivate.Value", false)]
        public async Task 並び(string variable, bool descending)
        {
            await SameAsync("Opportunity", null, (variable, descending));
            Assert.That(H.Queries, Has.Some.Contains(descending ? " DESC NULLS LAST" : " ASC NULLS FIRST"));
        }

        [Test]
        public async Task ページと件数()
        {
            for (var page = 0; page < 4; page++)
            {
                var search = Search("Opportunity", Match("Amount.Value", MatchComparison.GreaterThan, Number(0)), ("Amount.Value", true));
                search.LimitCount = 2;
                var items = await SameAsync(search, page);
                Assert.That(items, Has.Count.EqualTo(page < 3 ? 2 : 1));
            }
            Assert.That(H.Queries, Has.Some.EndsWith("LIMIT 2 OFFSET 6"));
        }
    }
}
