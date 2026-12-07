using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Salesforce.Mock;
using System.Text.RegularExpressions;
using static Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>
    /// 1 つの照会に書ける親への関係は 55 個まで (Salesforce の制限。モックも 56 個目を断る)。
    /// 参照の項目が 60 個あるオブジェクトを全部の参照先の名前つきで読む: 55 個まではドット記法、残りは参照先を別に読んでメモリで突き合わせる。
    /// データは架空のオブジェクト (Wide__c が Target__c を 60 個の項目で指す) で、SQLite とは突き合わせない (期待値を書く)。
    /// </summary>
    [TestFixture(false)]
    [TestFixture(true)]
    public class MockRelationshipLimitTest
    {
        const int References = 60;
        const int MaxRelationships = 55;

        readonly bool _reversed;
        MockHarness _h = null!;

        public MockRelationshipLimitTest(bool reversed) => _reversed = reversed;

        static string No(int i) => i.ToString("D2");
        static string RefField(int i) => $"Ref{No(i)}__c";
        static string Relationship(int i) => $"Ref{No(i)}__r";
        static string TargetName(int i) => "参照先 " + No(i);

        static MockSalesforce CreateMock()
        {
            var wideFields = new Dictionary<string, object> { ["Name"] = new { type = "string", label = "名前", length = 80, nameField = true, nillable = false } };
            for (var i = 1; i <= References; i++)
                wideFields[RefField(i)] = new { type = "reference", label = "参照 " + No(i), referenceTo = "Target__c", relationshipName = Relationship(i) };

            //full は全部の参照に値がある行 (i 番目の参照は i 番目の参照先)、half は奇数番目だけ、none は全部が空
            Dictionary<string, object?> Wide(string key, Func<int, bool> hasValue)
            {
                var row = new Dictionary<string, object?> { ["$key"] = key, ["Name"] = key };
                for (var i = 1; i <= References; i++) row[RefField(i)] = hasValue(i) ? "@t" + No(i) : null;
                return row;
            }
            return MockSalesforce.FromObject(new
            {
                objects = new Dictionary<string, object>
                {
                    ["Target__c"] = new { label = "参照先", keyPrefix = "a01", custom = true, fields = new Dictionary<string, object> { ["Name"] = new { type = "string", label = "名前", length = 80, nameField = true, nillable = false } } },
                    ["Wide__c"] = new { label = "参照の多いオブジェクト", keyPrefix = "a02", custom = true, fields = wideFields },
                },
                records = new Dictionary<string, object>
                {
                    ["Target__c"] = Enumerable.Range(1, References).Select(i => new Dictionary<string, object?> { ["$key"] = "t" + No(i), ["Name"] = TargetName(i) }).ToList(),
                    ["Wide__c"] = new List<object> { Wide("full", _ => true), Wide("half", i => i % 2 == 1), Wide("none", _ => false) },
                },
            });
        }

        static void EditDesign(DesignData design)
        {
            var modules = (IEditableModuleDesign)design.Modules;
            var target = new ModuleDesign { Name = "Target", DataSourceName = TestConnections.DataSourceName, DbTable = "Target__c" };
            target.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            target.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            modules.Add(target);

            var wide = new ModuleDesign { Name = "Wide", DataSourceName = TestConnections.DataSourceName, DbTable = "Wide__c" };
            wide.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            wide.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            for (var i = 1; i <= References; i++)
            {
                wide.Fields.Add(new LinkFieldDesign { Name = "Ref" + No(i), DbColumn = RefField(i), SearchCondition = new SearchCondition("Target"), ValueVariable = "Id.Value", DisplayTextVariable = "Name.Value" });
                wide.Fields.Add(new TextFieldDesign { Name = $"Ref{No(i)}.Name", DbColumn = "Name" });
            }
            modules.Add(wide);
        }

        [OneTimeSetUp]
        public async Task StartAsync() => _h = await MockHarness.StartAsync(_reversed, editDesign: EditDesign, mock: CreateMock());

        [OneTimeTearDown]
        public async Task StopAsync() => await _h.DisposeAsync();

        [SetUp]
        public void ClearRequests() => _h.Mock.ClearRequests();

        static SearchCondition Search(MatchConditionBase? condition, params (string Variable, bool Descending)[] sorts)
        {
            var search = new SearchCondition("Wide") { Condition = condition };
            foreach (var (variable, descending) in sorts) search.SortConditions.Add(new SortCondition { Variable = variable, IsDescending = descending });
            search.SortConditions.Add(new SortCondition { Variable = "Name.Value" });
            return search;
        }

        async Task<List<ModuleData>> ListAsync(MatchConditionBase? condition, params (string Variable, bool Descending)[] sorts)
            => (await _h.IO.GetListAsync(Search(condition, sorts), 0)).Items;

        //照会に書かれた親への関係 (RefNN__r.) の種類
        static List<string> RelationshipsIn(string soql)
            => Regex.Matches(soql, @"Ref[0-9]{2}__r(?=\.)").Select(e => e.Value).Distinct(StringComparer.Ordinal).ToList();

        [Test]
        public async Task 関係が_55_個を超える分は別に読んで突き合わせる()
        {
            var items = await ListAsync(null);
            Assert.That(items.Select(e => TextOf(e, "Name")), Is.EqualTo(new[] { "full", "half", "none" }));

            //主表の照会に書く関係はちょうど 55 個。残りの 5 個の参照先は別の照会で読む
            var main = _h.Queries.Single(e => e.Contains(" FROM Wide__c", StringComparison.Ordinal));
            var written = RelationshipsIn(main);
            Assert.That(written, Has.Count.EqualTo(MaxRelationships));
            Assert.That(_h.Queries.Where(e => e.Contains(" FROM Target__c WHERE Id IN (", StringComparison.Ordinal)).ToList(), Has.Count.EqualTo(References - MaxRelationships));

            //どちらの読み方の列も同じ値 (参照先の名前とリンクの表示名)
            var full = items[0];
            var half = items[1];
            var none = items[2];
            for (var i = 1; i <= References; i++)
            {
                var name = $"Ref{No(i)}.Name";
                Assert.That(TextOf(full, name), Is.EqualTo(TargetName(i)), name);
                Assert.That(Field<LinkFieldData>(full, "Ref" + No(i))!.DisplayText, Is.EqualTo(TargetName(i)), name);
                Assert.That(TextOf(half, name), Is.EqualTo(i % 2 == 1 ? TargetName(i) : null), name);
                Assert.That(TextOf(none, name), Is.Null, name);
            }
        }

        [Test]
        public async Task 別に読む参照先の列での条件と並び()
        {
            await ListAsync(null);
            var written = RelationshipsIn(_h.Queries.Single(e => e.Contains(" FROM Wide__c", StringComparison.Ordinal)));
            //ドット記法で書かれた参照と、別に読む参照を 1 つずつ (どちらも奇数番目 = half にも値がある)
            var dotted = Enumerable.Range(1, References).First(i => i % 2 == 1 && written.Contains(Relationship(i)));
            var separate = Enumerable.Range(1, References).First(i => i % 2 == 1 && !written.Contains(Relationship(i)));

            foreach (var i in new[] { dotted, separate })
            {
                var variable = $"Ref{No(i)}.Name.Value";
                var matched = await ListAsync(Match(variable, MatchComparison.Equal, Text(TargetName(i))));
                Assert.That(matched.Select(e => TextOf(e, "Name")), Is.EqualTo(new[] { "full", "half" }), variable);
                var empty = await ListAsync(Match(variable, MatchComparison.Equal, Text(null)));
                Assert.That(empty.Select(e => TextOf(e, "Name")), Is.EqualTo(new[] { "none" }), variable);
                var notEqual = await ListAsync(Match(variable, MatchComparison.NotEqual, Text("どれでもない名前")));
                Assert.That(notEqual.Select(e => TextOf(e, "Name")), Is.EqualTo(new[] { "full", "half" }), variable);

                //空は昇順で先・降順で後
                var asc = await ListAsync(null, (variable, false));
                Assert.That(asc.Select(e => TextOf(e, "Name")), Is.EqualTo(new[] { "none", "full", "half" }), variable);
                var desc = await ListAsync(null, (variable, true));
                Assert.That(desc.Select(e => TextOf(e, "Name")), Is.EqualTo(new[] { "full", "half", "none" }), variable);
            }
        }
    }
}
