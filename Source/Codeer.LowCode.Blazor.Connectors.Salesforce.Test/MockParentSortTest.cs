using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Salesforce.Mock;
using static Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>
    /// 先頭の並びが親の項目で、「親の無い行」と「親はあるがその項目が空の行」が混ざるとき。
    /// どちらも並びの列が空の行なので、ひとまとまりで (残りの並びの順に) 昇順の先頭・降順の末尾に来る。
    /// 照会を 2 つに分ける経路・条件に合う行を全部読んでメモリで並べる経路・SQL (SQLite) で同じ順になることを確かめる。
    /// 親の項目の「空でない」を含む条件 (等しくない・どれにも一致しない・含まない・空でない) も、親の無い行での評価に頼らずに SQL と同じ行に合うこと。
    /// </summary>
    [TestFixture(false)]
    [TestFixture(true)]
    public class MockParentSortTest : DifferentialFixture
    {
        public MockParentSortTest(bool reversed) : base(reversed) { }

        //足した取引先責任者 (足した順 = Id の順): 業種と電話が空の取引先を持つ行・親の無い行を交互に
        readonly List<string> _added = new();

        protected override void EditMock(MockSalesforce mock)
        {
            IReadOnlyDictionary<string, object?> Contact(string lastName, string? account)
                => new Dictionary<string, object?> { ["LastName"] = lastName, ["AccountId"] = account };
            //special と noinfo は業種 (Industry) も電話 (Phone) も空の取引先
            _added.Add(mock.AddRow("Contact", Contact("並び 1", "@special")));
            _added.Add(mock.AddRow("Contact", Contact("並び 2", null)));
            _added.Add(mock.AddRow("Contact", Contact("並び 3", "@noinfo")));
            _added.Add(mock.AddRow("Contact", Contact("並び 4", null)));
        }

        protected override void EditDesign(DesignData design)
        {
            design.Modules.Find("Contact")!.Fields.Add(new TextFieldDesign { Name = "Account.Phone", DbColumn = "Phone" });
            //所有者 (OwnerId) は空にできない参照。部署は空にできる項目・氏名は空にできない項目
            design.Modules.Find("Account")!.Fields.Add(new TextFieldDesign { Name = "Owner.Department", DbColumn = "Department" });
        }

        List<string> DataQueries => H.Queries.Where(e => !e.StartsWith("SELECT COUNT()", StringComparison.Ordinal)).ToList();

        //並びの列が空の行 (Id の順): 元からある親の無い行 (c4・c6) と、足した 4 行
        List<string> EmptyIndustry => new[] { IdOf("c4"), IdOf("c6") }.Concat(_added).ToList();

        async Task<List<string>> IdsAsync(SearchCondition search, int page = 0) => (await H.IO.GetListAsync(search, page)).Items.Select(Id).ToList();

        [TestCase(false)]
        [TestCase(true)]
        public async Task 並びの列が空の行は親の有無によらずひとまとまり(bool descending)
        {
            Assert.That(H.Mock.GetRow("Account", IdOf("special"))!["Industry"], Is.Null);
            Assert.That(H.Mock.GetRow("Account", IdOf("noinfo"))!["Industry"], Is.Null);

            //照会を 2 つに分ける経路 (並びの列が空の行・空でない行)
            var split = await IdsAsync(Search("Contact", null, ("Account.Industry.Value", descending)));
            Assert.That(DataQueries, Has.Count.EqualTo(2));
            Assert.That(DataQueries, Has.Some.Contains("WHERE Account.Industry = null ORDER BY Id"));
            Assert.That(DataQueries, Has.Some.Contains("WHERE AccountId != null AND Account.Industry != null ORDER BY Account.Industry"));
            Assert.That(split, Has.Count.EqualTo(11));
            Assert.That(descending ? split.TakeLast(6) : split.Take(6), Is.EqualTo(EmptyIndustry));

            //条件に合う行を全部読んでメモリで並べる経路 (1 回の照会に収まらない条件) と同じ順
            H.Mock.ClearRequests();
            var memory = await IdsAsync(Search("Contact", TooLongToSend("LastName.Value"), ("Account.Industry.Value", descending)));
            Assert.That(DataQueries, Has.None.Contains("ORDER BY"));
            Assert.That(split, Is.EqualTo(memory));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task 参照が空にできなくても項目が空にできる親の項目の並びは分けて読む(bool descending)
        {
            //部署が空のユーザーが所有する取引先と、部署のあるユーザーが所有する取引先がある
            var departments = H.Rows("Account").Select(e => H.Mock.GetRow("User", e.Text("OwnerId")!)!.Text("Department")).ToList();
            Assert.That(departments, Has.Some.Null.And.Some.Not.Null);

            var items = await SameAsync("Account", null, ("Owner.Department.Value", descending));
            Assert.That(DataQueries, Has.Count.EqualTo(2));
            Assert.That(DataQueries, Has.Some.Contains("WHERE Owner.Department = null ORDER BY Id"));
            Assert.That(DataQueries, Has.Some.Contains("WHERE Owner.Department != null ORDER BY Owner.Department"));
            var empty = departments.Count(e => e == null);
            Assert.That((descending ? items.TakeLast(empty) : items.Take(empty)).Select(e => TextOf(e, "Owner.Department")), Has.All.Null);

            for (var page = 0; page < 3; page++)
            {
                var search = Search("Account", null, ("Owner.Department.Value", descending));
                search.LimitCount = 3;
                await SameAsync(search, page);
            }

            //参照も項目も空にできない親の項目 (所有者の氏名) の並びは 1 つの照会
            H.Mock.ClearRequests();
            await SameAsync("Account", null, ("Owner.Name.Value", descending));
            Assert.That(DataQueries, Has.Count.EqualTo(1));
            Assert.That(DataQueries[0], Does.Contain("ORDER BY Owner.Name").And.Not.Contain("WHERE"));
        }

        [Test]
        public async Task 親の項目の空でないを含む条件は参照の全部の段の空でないも書く()
        {
            //親の無い行 (c4・c6・足した 2 行) と、親はあるが業種が空の行 (足した 2 行) は、どれも合わない
            const string guard = "AccountId != null AND Account.Industry != null AND ";
            var notEqual = await SameAsync("Contact", Match("Account.Industry.Value", MatchComparison.NotEqual, Text("Retail")));
            Assert.That(DataQueries, Has.Some.Contains($"({guard}Account.Industry != 'Retail')"));
            Assert.That(notEqual.Select(e => TextOf(e, "Account.Industry")), Has.None.Null.And.None.EqualTo("Retail"));

            H.Mock.ClearRequests();
            var notIn = await SameAsync("Contact", Match("Account.Industry.Value", MatchComparison.NotIn, new ListValue<string> { Value = new List<string> { "Retail", "Technology" } }));
            Assert.That(DataQueries, Has.Some.Contains($"({guard}Account.Industry NOT IN ('Retail', 'Technology'))"));
            Assert.That(notIn.Select(e => TextOf(e, "Account.Industry")), Has.None.Null);

            H.Mock.ClearRequests();
            var notEmpty = await SameAsync("Contact", Match("Account.Industry.Value", MatchComparison.NotEqual, Text(null)));
            Assert.That(DataQueries, Has.Some.Contains("WHERE AccountId != null AND Account.Industry != null"));
            Assert.That(notEmpty.Select(Id), Has.None.AnyOf(EmptyIndustry.ToArray()));
            Assert.That(notEmpty, Has.Count.EqualTo(11 - EmptyIndustry.Count));
            var isEmpty = await SameAsync("Contact", Match("Account.Industry.Value", MatchComparison.Equal, Text(null)));
            Assert.That(isEmpty.Select(Id), Is.EquivalentTo(EmptyIndustry));

            H.Mock.ClearRequests();
            var notLike = await SameAsync("Contact", Not(Match("Account.Name.Value", MatchComparison.Like, Text("サンプル"))));
            Assert.That(DataQueries, Has.Some.Contains("(AccountId != null AND Account.Name != null AND (NOT Account.Name LIKE '%サンプル%'))"));
            Assert.That(notLike.Select(e => TextOf(e, "Account.Name")), Has.None.Null);

            //2 段の親 (取引先は空にできる参照・所有者は空にできない参照)
            H.Mock.ClearRequests();
            var twoLevels = await SameAsync("Contact", Match("Account.Owner.Name.Value", MatchComparison.NotEqual, Text("どのユーザーでもない名前")));
            Assert.That(DataQueries, Has.Some.Contains("(AccountId != null AND Account.Owner.Name != null AND Account.Owner.Name != 'どのユーザーでもない名前')"));
            Assert.That(twoLevels, Has.Count.EqualTo(11 - 4));

            //参照が空にできない親のチェックボックスは、親の有無を書かない (親は必ずある)
            H.Mock.ClearRequests();
            await SameAsync("Account", Match("Owner.IsActive.Value", MatchComparison.Equal, Bool(false)));
            await SameAsync("Account", Match("Owner.IsActive.Value", MatchComparison.NotEqual, Bool(false)));
            Assert.That(DataQueries, Has.Some.Contains("WHERE Owner.IsActive = false").And.Some.Contains("WHERE Owner.IsActive != false"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task 分けて読むページをつなぐと全部の行の順(bool descending)
        {
            var all = await IdsAsync(Search("Contact", null, ("Account.Industry.Value", descending)));
            var paged = new List<string>();
            for (var page = 0; page < 4; page++)
            {
                var search = Search("Contact", null, ("Account.Industry.Value", descending));
                search.LimitCount = 3;
                var result = await H.IO.GetListAsync(search, page);
                Assert.That(result.TotalCount, Is.EqualTo(11));
                paged.AddRange(result.Items.Select(Id));
            }
            Assert.That(paged, Is.EqualTo(all));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task 文字の親の項目の並びは_SQL_と同じ順(bool descending)
        {
            //電話が空の取引先 (obrien・special・noinfo など) を持つ行と、親の無い行が混ざる
            var items = await SameAsync("Contact", null, ("Account.Phone.Value", descending));
            Assert.That(items, Has.Count.EqualTo(11));
            Assert.That(DataQueries, Has.Some.Contains("WHERE Account.Phone = null"));
            var empty = items.Where(e => TextOf(e, "Account.Phone") == null).Select(Id).ToList();
            Assert.That(empty, Is.SupersetOf(EmptyIndustry));
            Assert.That(empty, Is.EqualTo(empty.OrderBy(e => e, StringComparer.Ordinal)));
            Assert.That((descending ? items.TakeLast(empty.Count) : items.Take(empty.Count)).Select(Id), Is.EqualTo(empty));

            for (var page = 0; page < 3; page++)
            {
                var search = Search("Contact", Match("LastName.Value", MatchComparison.NotEqual, Text("伊藤")), ("Account.Phone.Value", descending));
                search.LimitCount = 4;
                await SameAsync(search, page);
            }
        }
    }
}
