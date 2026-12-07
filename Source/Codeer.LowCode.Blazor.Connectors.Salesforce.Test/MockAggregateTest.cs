using Codeer.LowCode.Blazor.Aggregation;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Match;
using static Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>
    /// 集計 (軸と指標・日付の丸め・メモリに落ちる経路・WithinGroupsOf) を SQLite (本体の SQL の集計) と突き合わせる。値の型 (MultiTypeValue の種類) も比べる。
    /// 文字の軸の並び: SQL は文字の順、Salesforce の選択リストは設定の順なので、選択リストの軸で並べる集計は突き合わせず期待値を書く。
    /// </summary>
    [TestFixture(false)]
    [TestFixture(true)]
    public class MockAggregateTest : DifferentialFixture
    {
        public MockAggregateTest(bool reversed) : base(reversed) { }

        //平均は SQLite が double で計算するので、桁の多い小数は 10 桁で比べる (Salesforce の経路は decimal)
        static string Value(object? value) => SqliteMirror.Format(value is decimal d ? Math.Round(d, 10) : value);

        static string Normalize(AggregateResult result)
        {
            var rows = result.Rows.Select(row =>
                string.Join(" | ", row.Keys.Select(k => k.Value.GetType().Name + ":" + Value(k.Value.GetValue()) + "(" + k.DisplayText + ")"))
                + " => " + string.Join(", ", row.Values.Select(v => v.GetType().Name + ":" + Value(v.GetValue()))));
            return string.Join("\n", rows) + $"\nTotal={result.TotalCount} Groups={result.GroupCount} Limited={result.IsLimited}";
        }

        async Task<AggregateResult> SameAsync(AggregateCondition condition)
        {
            var sf = (await H.IO.AggregateAsync(new() { condition }))[0];
            var sql = (await Sql.IO.AggregateAsync(new() { condition }))[0];
            Assert.That(Normalize(sf), Is.EqualTo(Normalize(sql)));
            return sf;
        }

        List<string> AggregateQueries => H.Queries.Where(e => e.Contains("GROUP BY", StringComparison.Ordinal) || e.Contains("COUNT(Id)", StringComparison.Ordinal)).ToList();

        static AggregateMeasure M(AggregateFunction function, string variable = "") => new() { Function = function, Variable = variable };

        [Test]
        public async Task 軸と指標と集計後の条件と並びと上限()
        {
            var condition = new AggregateCondition("Opportunity") { LimitCount = 2 };
            condition.Groups.Add(new ValueGroup { Variable = "Account.Value" });
            condition.Measures.Add(M(AggregateFunction.Count));
            condition.Measures.Add(M(AggregateFunction.Sum, "Amount.Value"));
            condition.Measures.Add(M(AggregateFunction.Avg, "Probability.Value"));
            condition.Measures.Add(M(AggregateFunction.Min, "CloseDate.Value"));
            condition.Measures.Add(M(AggregateFunction.Max, "Amount.Value"));
            condition.Measures.Add(M(AggregateFunction.CountDistinct, "CloseDate.Value"));
            //合計が空の組 (金額が空の商談だけの取引先) は並びの位置がデータソースによって違う (下の別のテスト) ので外す
            condition.Condition = MultiMatchCondition.And(Match("Probability.Value", MatchComparison.GreaterThan, Number(0)), Match("Amount.Value", MatchComparison.NotEqual, Number(null)));
            condition.Having.Add(new AggregateHaving { MeasureIndex = 0, Comparison = MatchComparison.GreaterThanOrEqual, Value = 1 });
            condition.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Measure, Index = 1, IsDescending = true });
            var result = await SameAsync(condition);
            Assert.That(result.Rows, Has.Count.EqualTo(2));
            Assert.That(result.IsLimited, Is.True);
            Assert.That(AggregateQueries, Has.Some.Contains("GROUP BY AccountId"));
        }

        [Test]
        public async Task 軸なしは行が無くても_1_行()
        {
            var condition = new AggregateCondition("Opportunity");
            condition.Measures.Add(M(AggregateFunction.Count));
            condition.Measures.Add(M(AggregateFunction.Sum, "Amount.Value"));
            condition.Measures.Add(M(AggregateFunction.Max, "CloseDate.Value"));
            await SameAsync(condition);
            condition.Condition = Match("Amount.Value", MatchComparison.GreaterThan, Number(999999999999));
            var empty = await SameAsync(condition);
            Assert.That(empty.Rows, Has.Count.EqualTo(1));
            Assert.That(empty.Rows[0].Number(0), Is.EqualTo(0));
        }

        [Test]
        public async Task 親の列の軸と表示名()
        {
            var condition = new AggregateCondition("Opportunity");
            condition.Condition = Match("Amount.Value", MatchComparison.NotEqual, Number(null));
            condition.Groups.Add(new ValueGroup { Variable = "Account.Industry.Value" });
            condition.Measures.Add(M(AggregateFunction.Count));
            condition.Measures.Add(M(AggregateFunction.Sum, "Amount.Value"));
            condition.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Measure, Index = 1 });
            await SameAsync(condition);
            Assert.That(AggregateQueries, Has.Some.Contains("GROUP BY Account.Industry"));

            var byAccount = new AggregateCondition("Contact");
            byAccount.Groups.Add(new ValueGroup { Variable = "Account.Value" });
            byAccount.Measures.Add(M(AggregateFunction.Count));
            byAccount.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Measure, Index = 0, IsDescending = true });
            await SameAsync(byAccount);
        }

        [Test]
        public async Task 日付の列を月と四半期と年度に丸める()
        {
            foreach (var bucket in new[] { DateBucket.Month, DateBucket.Quarter, DateBucket.Year, DateBucket.Week, DateBucket.Day })
            {
                var condition = new AggregateCondition("Opportunity");
                condition.Groups.Add(new DateGroup { Variable = "CloseDate.Value", Bucket = bucket, FiscalYearStartMonth = 4 });
                condition.Measures.Add(M(AggregateFunction.Count));
                condition.Measures.Add(M(AggregateFunction.Sum, "Amount.Value"));
                condition.Measures.Add(M(AggregateFunction.Max, "Amount.Value"));
                await SameAsync(condition);
            }
            //平均はまとめ直せないので行を読む
            var avg = new AggregateCondition("Opportunity");
            avg.Groups.Add(new DateGroup { Variable = "CloseDate.Value", Bucket = DateBucket.Quarter });
            avg.Measures.Add(M(AggregateFunction.Avg, "Amount.Value"));
            avg.Measures.Add(M(AggregateFunction.CountDistinct, "StageName.Value"));
            await SameAsync(avg);
        }

        [TestCase(DateBucket.Day, 540)]
        [TestCase(DateBucket.Day, 0)]
        [TestCase(DateBucket.Hour, 540)]
        [TestCase(DateBucket.Month, -300)]
        [TestCase(DateBucket.Day, 330)]
        public async Task 日時の列は_UTC_の日と時で読んで時差を足して丸める(DateBucket bucket, int offset)
        {
            var condition = new AggregateCondition("Delivery") { UtcOffsetMinutes = offset };
            condition.Groups.Add(new DateGroup { Variable = "DeliveredAt.Value", Bucket = bucket });
            condition.Measures.Add(M(AggregateFunction.Count));
            condition.Measures.Add(M(AggregateFunction.Sum, "Quantity.Value"));
            await SameAsync(condition);
            if (offset % 60 == 0) Assert.That(AggregateQueries, Has.Some.Contains("DAY_ONLY(DeliveredAt__c)").And.Contains("HOUR_IN_DAY(DeliveredAt__c)"));
        }

        [Test]
        public async Task 集計できない列はメモリで集計する()
        {
            //通貨の軸 (groupable でない)・チェックボックスの軸・複数選択リストの重なりなしの件数
            var byAmount = new AggregateCondition("Opportunity");
            byAmount.Groups.Add(new ValueGroup { Variable = "Amount.Value" });
            byAmount.Measures.Add(M(AggregateFunction.Count));
            byAmount.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 0 });
            await SameAsync(byAmount);

            var byFlag = new AggregateCondition("Delivery");
            byFlag.Groups.Add(new ValueGroup { Variable = "IsUrgent.Value" });
            byFlag.Measures.Add(M(AggregateFunction.Count));
            byFlag.Measures.Add(M(AggregateFunction.CountDistinct, "Options.Value"));
            await SameAsync(byFlag);
        }

        [Test]
        public async Task 時刻の最小と最大は秒まで()
        {
            //時刻は Salesforce で集計できないのでメモリで集計する。期待値は d1 (10:30:00) と d5 (23:45:30.500)。
            //(2026-12-06 時点で失敗: コネクターは TimeOnly を返すが、本体の AggregateSqlCreator.ToFieldValue が TimeOnly を文字 ("23:45") にしてから読み直して秒を落とす)
            var byTime = new AggregateCondition("Delivery");
            byTime.Groups.Add(new ValueGroup { Variable = "IsUrgent.Value" });
            byTime.Measures.Add(M(AggregateFunction.Min, "DeliveryTime.Value"));
            byTime.Measures.Add(M(AggregateFunction.Max, "DeliveryTime.Value"));
            byTime.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 0 });
            var time = (await H.IO.AggregateAsync(new() { byTime }))[0];
            Assert.That(time.Rows.Select(e => e.Key(0)), Is.EqualTo(new object[] { false, true }));
            Assert.That(time.Rows.Select(e => e.Value(0)), Is.EqualTo(new object[] { new TimeOnly(23, 45, 30, 500), new TimeOnly(10, 30) }));
            Assert.That(time.Rows.Select(e => e.Value(1)), Is.EqualTo(new object[] { new TimeOnly(23, 45, 30, 500), new TimeOnly(10, 30) }));
        }

        [Test]
        public async Task 選択リストの最小と最大は値の順()
        {
            //SOQL の MIN / MAX は選択リストの設定の順になるので、値としての最小・最大はメモリで集計する (SQL と同じ文字の順)
            var condition = new AggregateCondition("Opportunity");
            condition.Groups.Add(new ValueGroup { Variable = "Account.Value" });
            condition.Measures.Add(M(AggregateFunction.Min, "StageName.Value"));
            condition.Measures.Add(M(AggregateFunction.Max, "StageName.Value"));
            await SameAsync(condition);
        }

        [Test]
        public async Task 文字の軸は大文字小文字を区別せずにまとめる()
        {
            //Type は "Prospect" と "prospect" (区別しない列)。Salesforce と SQL (NOCASE) は 1 つの組にする
            var condition = new AggregateCondition("Account");
            condition.Groups.Add(new ValueGroup { Variable = "Type.Value" });
            condition.Measures.Add(M(AggregateFunction.Count));
            var result = (await H.IO.AggregateAsync(new() { condition }))[0];
            var prospect = result.Rows.Where(e => string.Equals(e.Key(0) as string, "prospect", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.That(prospect, Has.Count.EqualTo(1));
            Assert.That(prospect[0].Number(0), Is.EqualTo(2));

            //メモリで集計する経路 (指標が集計できない列) でも同じ
            condition.Measures.Add(M(AggregateFunction.CountDistinct, "Description.Value"));
            result = (await H.IO.AggregateAsync(new() { condition }))[0];
            prospect = result.Rows.Where(e => string.Equals(e.Key(0) as string, "prospect", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.That(prospect, Has.Count.EqualTo(1));
            Assert.That(prospect[0].Number(0), Is.EqualTo(2));
        }

        [Test]
        public async Task 大文字小文字だけ違う軸の値の平均と重複なしの件数()
        {
            //Salesforce の GROUP BY が "Prospect" と "prospect" を 1 つのグループで返しても別のグループで返しても (モックの切り替え GroupByCaseSensitive)、
            //1 つの組の平均・重複なしの件数になる (別のグループで返ったときは細かい集計値からまとめ直せないので、行を読んでメモリで集計する)
            var condition = new AggregateCondition("Account");
            condition.Groups.Add(new ValueGroup { Variable = "Type.Value" });
            condition.Measures.Add(M(AggregateFunction.Count));
            condition.Measures.Add(M(AggregateFunction.Avg, "NumberOfEmployees.Value"));
            condition.Measures.Add(M(AggregateFunction.CountDistinct, "NumberOfEmployees.Value"));
            condition.Measures.Add(M(AggregateFunction.Sum, "NumberOfEmployees.Value"));
            var result = (await H.IO.AggregateAsync(new() { condition }))[0];
            Assert.That(AggregateQueries, Has.Some.Contains("AVG(NumberOfEmployees)").And.Contains("GROUP BY Type"));

            //期待値はモックの行から (種別が大文字小文字を区別せずに同じ行をまとめる)
            var expected = H.Rows("Account").GroupBy(e => e.Text("Type")?.ToUpperInvariant()).ToDictionary(e => e.Key ?? string.Empty, e =>
            {
                var employees = e.Select(row => row["NumberOfEmployees"]).Where(v => v != null).Select(v => Convert.ToDecimal(v)).ToList();
                return (Count: (decimal)e.Count(), Avg: employees.Count == 0 ? (decimal?)null : employees.Sum() / employees.Count,
                    Distinct: (decimal)employees.Distinct().Count(),
                    Sum: employees.Count == 0 ? (decimal?)null : employees.Sum());
            });
            Assert.That(expected["PROSPECT"].Count, Is.EqualTo(2));
            Assert.That(result.Rows, Has.Count.EqualTo(expected.Count));
            Assert.That(result.GroupCount, Is.EqualTo(expected.Count));
            foreach (var row in result.Rows)
            {
                var e = expected[(row.Key(0) as string)?.ToUpperInvariant() ?? string.Empty];
                Assert.That(row.Number(0), Is.EqualTo(e.Count), $"Count of {row.Key(0)}");
                Assert.That(row.Number(1), Is.EqualTo(e.Avg), $"Avg of {row.Key(0)}");
                Assert.That(row.Number(2), Is.EqualTo(e.Distinct), $"CountDistinct of {row.Key(0)}");
                Assert.That(row.Number(3), Is.EqualTo(e.Sum), $"Sum of {row.Key(0)}");
            }
        }

        [Test]
        public async Task 軸なしと区別する列の軸は_GROUP_BY_のまま平均を読む()
        {
            //まとめ直しが起きない集計 (軸なし・Id の軸) は、平均・重複なしの件数も GROUP BY の照会の値を使う (行を読まない)
            var total = new AggregateCondition("Opportunity");
            total.Measures.Add(M(AggregateFunction.Avg, "Probability.Value"));
            total.Measures.Add(M(AggregateFunction.CountDistinct, "CloseDate.Value"));
            total.Measures.Add(M(AggregateFunction.CountDistinct, "Account.Value"));
            await SameAsync(total);
            Assert.That(H.Queries, Has.All.Contains("AVG(Probability)").And.Contains("COUNT_DISTINCT(CloseDate)").And.Contains("COUNT_DISTINCT(AccountId)"));

            H.Mock.ClearRequests();
            var byAccount = new AggregateCondition("Opportunity");
            byAccount.Groups.Add(new ValueGroup { Variable = "Account.Value" });
            byAccount.Measures.Add(M(AggregateFunction.Avg, "Probability.Value"));
            byAccount.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 0 });
            await SameAsync(byAccount);
            Assert.That(H.Queries.Where(e => e.Contains("FROM Opportunity", StringComparison.Ordinal)), Has.All.Contains("GROUP BY AccountId"));
        }

        [Test]
        public async Task 区別しない文字の列の重複なしの件数は行を読んで数える()
        {
            //Salesforce が大文字小文字だけ違う値 ("Prospect" と "prospect") を 1 つと数えるか分からないので、COUNT_DISTINCT を書かずに行を読んで数える (区別しない = 1 つ)
            var total = new AggregateCondition("Account");
            total.Measures.Add(M(AggregateFunction.CountDistinct, "Type.Value"));
            total.Measures.Add(M(AggregateFunction.Count));
            var result = await SameAsync(total);
            Assert.That(H.Queries, Has.None.Contains("COUNT_DISTINCT"));
            var types = H.Rows("Account").Select(e => e.Text("Type")).Where(e => e != null).ToList();
            Assert.That(types.Distinct(StringComparer.Ordinal).Count(), Is.GreaterThan(types.Distinct(StringComparer.OrdinalIgnoreCase).Count()));
            Assert.That(result.Rows[0].Number(0), Is.EqualTo(types.Distinct(StringComparer.OrdinalIgnoreCase).Count()));

            //軸つき・選択リストも同じ
            H.Mock.ClearRequests();
            var byAccount = new AggregateCondition("Opportunity");
            byAccount.Groups.Add(new ValueGroup { Variable = "Account.Value" });
            byAccount.Measures.Add(M(AggregateFunction.CountDistinct, "StageName.Value"));
            byAccount.Measures.Add(M(AggregateFunction.CountDistinct, "Name.Value"));
            byAccount.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 0 });
            await SameAsync(byAccount);
            Assert.That(H.Queries, Has.None.Contains("COUNT_DISTINCT").And.None.Contains("GROUP BY"));
        }

        [Test]
        public async Task 区別しない文字の列の最小と最大は行を読んで選ぶ()
        {
            //Salesforce が大文字小文字だけ違う値のどれを最小・最大として返すか分からないので、MIN / MAX を書かずに行を読んで選ぶ
            var byAccount = new AggregateCondition("Opportunity");
            byAccount.Groups.Add(new ValueGroup { Variable = "Account.Value" });
            byAccount.Measures.Add(M(AggregateFunction.Min, "Name.Value"));
            byAccount.Measures.Add(M(AggregateFunction.Max, "Name.Value"));
            byAccount.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 0 });
            await SameAsync(byAccount);
            Assert.That(H.Queries, Has.None.Contains("MIN(").And.None.Contains("MAX(").And.None.Contains("GROUP BY"));

            //区別する文字の列 (caseSensitive)・数・日付の最小と最大は GROUP BY の照会で読む
            H.Mock.ClearRequests();
            var total = new AggregateCondition("Account");
            total.Measures.Add(M(AggregateFunction.Min, "AccountCode.Value"));
            total.Measures.Add(M(AggregateFunction.Max, "AccountCode.Value"));
            total.Measures.Add(M(AggregateFunction.Max, "NumberOfEmployees.Value"));
            await SameAsync(total);
            Assert.That(H.Queries, Has.All.Contains("MIN(AccountCode__c)").And.Contains("MAX(AccountCode__c)").And.Contains("MAX(NumberOfEmployees)"));

            //軸の表示名 (グループの中で同じ値) のための MIN はそのまま書く
            H.Mock.ClearRequests();
            var withDisplay = new AggregateCondition("Opportunity");
            withDisplay.Groups.Add(new ValueGroup { Variable = "Account.Value" });
            withDisplay.Measures.Add(M(AggregateFunction.Count));
            await SameAsync(withDisplay);
            Assert.That(AggregateQueries, Has.Some.Contains("MIN(Account.Name)").And.Contains("GROUP BY AccountId"));
        }

        [Test]
        public async Task 親の無い行がありうる親のチェックボックスの軸は行を読んで集計()
        {
            //納品の商談 (Opportunity__c) は空にできる参照。親の無い納品をどのグループに入れるかを Salesforce に任せない (空の組にする)
            var condition = new AggregateCondition("Delivery");
            condition.Groups.Add(new ValueGroup { Variable = "Opportunity.IsPrivate.Value" });
            condition.Measures.Add(M(AggregateFunction.Count));
            condition.Measures.Add(M(AggregateFunction.Sum, "Quantity.Value"));
            var result = await SameAsync(condition);
            Assert.That(H.Queries, Has.None.Contains("GROUP BY"));
            var missing = H.Rows("Delivery__c").Count(e => e["Opportunity__c"] == null);
            Assert.That(missing, Is.GreaterThan(0));
            Assert.That(result.Rows.Single(e => e.Key(0) == null).Number(0), Is.EqualTo(missing));

            //参照が空にできない親のチェックボックス (取引先の所有者) の軸は GROUP BY に書く
            H.Mock.ClearRequests();
            var byOwner = new AggregateCondition("Account");
            byOwner.Groups.Add(new ValueGroup { Variable = "Owner.IsActive.Value" });
            byOwner.Measures.Add(M(AggregateFunction.Count));
            await SameAsync(byOwner);
            Assert.That(AggregateQueries, Has.Some.Contains("GROUP BY Owner.IsActive"));
        }

        [Test]
        public async Task 空の集計値は昇順で後ろ()
        {
            //並びはメモリで行う。本体の約束 (ConnectorMeasureOrder: 手元で並べるなら空は昇順で後ろ) のとおり、空の合計は昇順で後ろ・降順で先。
            //SQL (SQLite) は空を最小として並べるので、ここは突き合わせずに期待値を書く
            var condition = new AggregateCondition("Opportunity");
            condition.Groups.Add(new ValueGroup { Variable = "Account.Value" });
            condition.Measures.Add(M(AggregateFunction.Sum, "Amount.Value"));
            condition.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Measure, Index = 0 });
            var asc = (await H.IO.AggregateAsync(new() { condition }))[0];
            Assert.That(asc.Rows.Last().Key(0), Is.EqualTo(IdOf("obrien")));
            Assert.That(asc.Rows.Last().Number(0), Is.Null);
            condition.SortConditions[0].IsDescending = true;
            var desc = (await H.IO.AggregateAsync(new() { condition }))[0];
            Assert.That(desc.Rows.First().Key(0), Is.EqualTo(IdOf("obrien")));
            Assert.That(desc.Rows.Skip(1).Select(e => e.Number(0)), Is.Ordered.Descending);
        }

        [Test]
        public async Task 行を選ぶ集計()
        {
            var top = new AggregateCondition("Opportunity") { LimitCount = 2, Condition = Match("Amount.Value", MatchComparison.NotEqual, Number(null)) };
            top.Groups.Add(new ValueGroup { Variable = "Account.Value" });
            top.Measures.Add(M(AggregateFunction.Sum, "Amount.Value"));
            top.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Measure, Index = 0, IsDescending = true });

            var condition = new AggregateCondition("Opportunity") { WithinGroupsOf = top };
            condition.Groups.Add(new ValueGroup { Variable = "Account.Value" });
            condition.Groups.Add(new DateGroup { Variable = "CloseDate.Value", Bucket = DateBucket.Month });
            condition.Measures.Add(M(AggregateFunction.Count));
            condition.Measures.Add(M(AggregateFunction.Sum, "Amount.Value"));
            var result = await SameAsync(condition);
            Assert.That(result.Rows.Select(e => e.Key(0)).Distinct().Count(), Is.EqualTo(2));
        }
    }
}
