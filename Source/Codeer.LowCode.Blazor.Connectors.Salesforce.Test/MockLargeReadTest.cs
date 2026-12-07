using Codeer.LowCode.Blazor.Aggregation;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Match;
using static Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>
    /// 2,000 行を超える読み出し (続きをたどる・OFFSET が 2,000 を超えるページ・MaxRows・値を集めた IN の URL の長さでの分割) を SQLite と突き合わせる。
    /// </summary>
    [TestFixture(false)]
    [TestFixture(true)]
    public class MockLargeReadTest
    {
        const int Count = 2105;
        readonly bool _reversed;
        MockHarness _h = null!;
        SqliteMirror _sql = null!;

        public MockLargeReadTest(bool reversed) => _reversed = reversed;

        [OneTimeSetUp]
        public async Task StartAsync()
        {
            _h = await MockHarness.StartAsync(_reversed, edit: e => e.MaxRows = 3000);
            _h.Mock.AddRows("Contact", Enumerable.Range(0, Count).Select(i => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
            {
                ["LastName"] = "大量" + (i % 97).ToString("D3"),
                ["FirstName"] = "No." + i.ToString("D4"),
                ["AccountId"] = i % 3 == 0 ? null : "@" + (i % 2 == 0 ? "acme" : "logi"),
                ["Title"] = i % 5 == 0 ? "主任" : null,
            }));
            _sql = new SqliteMirror(_h.Mock);
        }

        [OneTimeTearDown]
        public async Task StopAsync()
        {
            _sql.Dispose();
            await _h.DisposeAsync();
        }

        [SetUp]
        public void ClearRequests() => _h.Mock.ClearRequests();

        async Task SameAsync(SearchCondition search, int page)
        {
            var sf = await _h.IO.GetListAsync(search, page);
            var sql = await _sql.IO.GetListAsync(search, page);
            Assert.That(sf.Items.Select(e => SqliteMirror.Normalize(e)), Is.EqualTo(sql.Items.Select(e => SqliteMirror.Normalize(e))));
            Assert.That(sf.TotalCount, Is.EqualTo(sql.TotalCount));
        }

        static SearchCondition Search(MatchConditionBase? condition, int? limit, params (string Variable, bool Descending)[] sorts)
        {
            var search = new SearchCondition("Contact") { Condition = condition, LimitCount = limit };
            foreach (var (variable, descending) in sorts) search.SortConditions.Add(new SortCondition { Variable = variable, IsDescending = descending });
            search.SortConditions.Add(new SortCondition { Variable = "Id.Value" });
            return search;
        }

        [Test]
        public async Task ページなしは続きをたどって全部読む()
        {
            await SameAsync(Search(null, null, ("LastName.Value", false)), 0);
            var main = _h.Mock.Requests.Where(e => e.Path.Contains("/query")).ToList();
            //2,000 行 (逆の切り替えでは 5 行) ごとに続きを読む
            Assert.That(main.Count(e => e.Soql == null), Is.GreaterThanOrEqualTo(1));
        }

        [TestCase(0)]
        [TestCase(19)]
        [TestCase(20)]
        [TestCase(21)]
        public async Task OFFSET_が_2000_を超えるページ(int page)
        {
            await SameAsync(Search(null, 100, ("LastName.Value", true)), page);
            //OFFSET は 2,000 まで (超えると Salesforce は NUMBER_OUTSIDE_VALID_RANGE)
            var offsets = _h.Queries.SelectMany(e => System.Text.RegularExpressions.Regex.Matches(e, @"OFFSET (\d+)").Select(m => int.Parse(m.Groups[1].Value))).ToList();
            Assert.That(offsets, Has.All.LessThanOrEqualTo(2000));
            if (page * 100 > 2000)
            {
                Assert.That(_h.Queries, Has.Some.Contains($"LIMIT {page * 100 + 100}").And.None.Contains("OFFSET 2100"));
            }
        }

        [Test]
        public async Task 親の列の並びで_OFFSET_が_2000_を超えるページ()
        {
            await SameAsync(Search(null, 100, ("Account.Name.Value", false)), 15);
            await SameAsync(Search(null, 100, ("Account.Name.Value", true)), 20);
        }

        [Test]
        public void 行の上限を超えたらエラー()
        {
            var e = Assert.ThrowsAsync<SalesforceException>(async () =>
            {
                await using var small = await MockHarness.StartAsync(_reversed, edit: s => s.MaxRows = 100);
                small.Mock.AddRows("Contact", Enumerable.Range(0, 150).Select(i => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?> { ["LastName"] = "x" + i }));
                await small.IO.GetListAsync(Search(null, null), 0);
            });
            Assert.That(e!.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
        }

        [Test]
        public async Task 値を集めた_IN_は_URL_の長さで分ける()
        {
            //取引先の一覧の条件 (OR の下) は子を先に読んで値を集める。値が多い (取引先責任者の Id が 2,000 を超える) と 1 つの照会の URL に収まらない
            var search = new SearchCondition("Account")
            {
                Condition = MultiMatchCondition.Or(Match("Contacts.FirstName.Value", MatchComparison.Like, Text("No.")), Match("Name.Value", MatchComparison.Equal, Text("未分類の取引先"))),
            };
            search.SortConditions.Add(new SortCondition { Variable = "Id.Value" });
            var sf = await _h.IO.GetListAsync(search, 0);
            var sql = await _sql.IO.GetListAsync(search, 0);
            Assert.That(sf.Items.Select(e => SqliteMirror.Normalize(e)), Is.EqualTo(sql.Items.Select(e => SqliteMirror.Normalize(e))));
            foreach (var request in _h.Mock.Requests) Assert.That(request.PathAndQuery.Length, Is.LessThanOrEqualTo(Soql.MaxUrlBytes));

            //値の多い一致 (取引先責任者の Id の In) は組に分けて読む
            var ids = _h.Rows("Contact").Select(e => (string)e["Id"]!).ToList();
            var byIds = new SearchCondition("Contact") { Condition = Match("Id.Value", MatchComparison.In, new ListValue<string> { Value = ids }) };
            byIds.SortConditions.Add(new SortCondition { Variable = "LastName.Value" });
            byIds.SortConditions.Add(new SortCondition { Variable = "Id.Value" });
            _h.Mock.ClearRequests();
            byIds.LimitCount = 50;
            await SameAsync(byIds, 3);
            Assert.That(_h.Mock.Requests.Where(e => e.Soql != null).Count(), Is.GreaterThan(1));
            foreach (var request in _h.Mock.Requests) Assert.That(request.PathAndQuery.Length, Is.LessThanOrEqualTo(Soql.MaxUrlBytes));
        }

        static string Normalize(AggregateResult result)
            => string.Join("\n", result.Rows.Select(row => string.Join(" | ", row.Keys.Select(k => SqliteMirror.Format(k.Value.GetValue()) + "(" + k.DisplayText + ")"))
                + " => " + string.Join(", ", row.Values.Select(v => SqliteMirror.Format(v.GetValue()))))) + $"\nTotal={result.TotalCount} Groups={result.GroupCount}";

        [TestCase("FirstName.Value")]
        [TestCase("LastName.Value")]
        public async Task 一回の応答に収まらない_GROUP_BY_は行を読んでメモリで集計する(string variable)
        {
            //FirstName は 2,000 組を超える (GROUP BY の照会は続きを読めない)。LastName は 97 組 (逆の切り替えでは 1 回の応答が 5 行)
            var condition = new AggregateCondition("Contact");
            condition.Groups.Add(new ValueGroup { Variable = variable });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.CountDistinct, Variable = "Account.Value" });
            condition.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 0 });
            var sf = (await _h.IO.AggregateAsync(new() { condition }))[0];
            var sql = (await _sql.IO.AggregateAsync(new() { condition }))[0];
            Assert.That(Normalize(sf), Is.EqualTo(Normalize(sql)));
            Assert.That(sf.Rows.Sum(e => e.Number(0)), Is.EqualTo(Count + 7));
            var queries = _h.Mock.Requests.Where(e => e.Soql != null).Select(e => e.Soql!).ToList();
            Assert.That(queries, Has.Some.Contains("GROUP BY"));
            //GROUP BY の応答が 1 回に収まらなければ、行を読み直す
            if (variable == "FirstName.Value" || _reversed) Assert.That(queries, Has.Some.Matches<string>(e => e.Contains("FROM Contact") && !e.Contains("GROUP BY")));
        }
    }
}
