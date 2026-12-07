using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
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
    /// SOQL の親へのドット記法で書けず、結合先を別に読んでメモリで突き合わせる結合:
    /// 数の列と文字の列の結合 (文字にして比べる)・Id を入れた文字の列と Id の結合 (18 桁の Id だけ・大文字小文字を区別しない)・ドット記法の段数 (5 段) を超える結合。
    /// 表示 (結合先の行の突き合わせ)・条件 (結合先の列での絞り込み)・一覧をまたぐ条件・集計が同じ行を結ぶこと。
    /// </summary>
    [TestFixture(false)]
    [TestFixture(true)]
    public class MockMemoryJoinTest : DifferentialFixture
    {
        public MockMemoryJoinTest(bool reversed) : base(reversed) { }

        const string Deepest = "Account.Parent.Parent.Parent.Parent.Parent.Name";
        const string FifthLevel = "Account.Parent.Parent.Parent.Parent.Name";

        const string DeliveryName = "Id の納品";
        string _delivery = string.Empty;
        //納品の Id と先頭 15 文字が大文字小文字だけ違う、別のレコードの 18 桁の Id (その行は無い)
        string _otherRecordId = string.Empty;
        string _longIdContact = string.Empty;
        string _upperIdContact = string.Empty;
        string _shortIdContact = string.Empty;
        string _shortUpperIdContact = string.Empty;
        string _otherRecordContact = string.Empty;
        string _deepContact = string.Empty;

        static IReadOnlyDictionary<string, object?> Row(params (string Name, object? Value)[] values) => values.ToDictionary(e => e.Name, e => e.Value);

        protected override void EditMock(MockSalesforce mock)
        {
            //納品コード (文字) が数の文字の表現そのもの ("1"・"1.5"・"12") と、数としては同じでも文字が違うもの ("01"・"1.50")
            foreach (var code in new[] { "1", "01", "1.5", "1.50", "12" })
                mock.AddRow("Delivery__c", Row(("Name", "コード " + code), ("DeliveryCode__c", code)));

            //役職 (文字) に納品の Id を入れた取引先責任者: 18 桁・18 桁を大文字にしたもの・15 桁・大文字小文字だけ違う 15 桁・その 18 桁 (別のレコードの Id)
            _delivery = mock.AddRow("Delivery__c", Row(("Name", DeliveryName)));
            _otherRecordId = Soql.ToLongId(_delivery[..15].ToUpperInvariant());
            _longIdContact = mock.AddRow("Contact", Row(("LastName", "役職 18 桁"), ("Title", _delivery)));
            _upperIdContact = mock.AddRow("Contact", Row(("LastName", "役職 18 桁 大文字"), ("Title", _delivery.ToUpperInvariant())));
            _shortIdContact = mock.AddRow("Contact", Row(("LastName", "役職 15 桁"), ("Title", _delivery[..15])));
            _shortUpperIdContact = mock.AddRow("Contact", Row(("LastName", "役職 15 桁 大文字"), ("Title", _delivery[..15].ToUpperInvariant())));
            _otherRecordContact = mock.AddRow("Contact", Row(("LastName", "役職 別のレコード"), ("Title", _otherRecordId)));

            //6 段の親取引先 (階層 1 がいちばん上) と、いちばん下の取引先の取引先責任者
            string? parent = null;
            for (var level = 1; level <= 6; level++) parent = mock.AddRow("Account", Row(("Name", "階層 " + level), ("ParentId", parent)));
            _deepContact = mock.AddRow("Contact", Row(("LastName", "深い"), ("AccountId", parent)));
        }

        static ModuleDesign Module(string name, string table) => new() { Name = name, DataSourceName = TestConnections.DataSourceName, DbTable = table };

        static LinkFieldDesign Link(string name, string column, string module, string valueVariable)
            => new() { Name = name, DbColumn = column, SearchCondition = new SearchCondition(module), ValueVariable = valueVariable, DisplayTextVariable = "Name.Value" };

        //一覧: 子の childVariable = 親の parentVariable
        static ListFieldDesign List(string name, string module, string childVariable, string parentVariable)
            => new()
            {
                Name = name,
                SearchCondition = new SearchCondition(module)
                {
                    Condition = MultiMatchCondition.And(new FieldVariableMatchCondition { SearchTargetVariable = childVariable, Comparison = MatchComparison.Equal, Variable = parentVariable }),
                },
            };

        protected override void EditDesign(DesignData design)
        {
            var modules = (IEditableModuleDesign)design.Modules;

            //商談品目の数量 (数) → 納品の納品コード (文字)。本体は数の側を文字にして比べる結合 (ConnectorJoin.CompareAsText) にする
            var line = Module("LineByCode", "OpportunityLineItem");
            line.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            line.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            line.Fields.Add(Link("Delivery", "Quantity", "Delivery", "Code.Value"));
            line.Fields.Add(new TextFieldDesign { Name = "Delivery.Name", DbColumn = "Name" });
            modules.Add(line);

            //商談品目の数量 (小数の数) → 取引先の従業員数 (整数)
            var byEmployees = Module("LineByEmployees", "OpportunityLineItem");
            byEmployees.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            byEmployees.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            byEmployees.Fields.Add(Link("Employees", "Quantity", "Account", "NumberOfEmployees.Value"));
            byEmployees.Fields.Add(new TextFieldDesign { Name = "Employees.Name", DbColumn = "Name" });
            modules.Add(byEmployees);

            //突き合わせられない組: 文字と複数選択リスト・日付と文字・チェックボックスどうし
            var byOptions = Module("LineByOptions", "OpportunityLineItem");
            byOptions.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            byOptions.Fields.Add(Link("Delivery", "Name", "Delivery", "Options.Value"));
            byOptions.Fields.Add(new TextFieldDesign { Name = "Delivery.Name", DbColumn = "Name" });
            modules.Add(byOptions);

            var byDate = Module("LineByDate", "OpportunityLineItem");
            byDate.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            byDate.Fields.Add(Link("Delivery", "ServiceDate", "Delivery", "Code.Value"));
            byDate.Fields.Add(new TextFieldDesign { Name = "Delivery.Name", DbColumn = "Name" });
            modules.Add(byDate);
            var byFlag = Module("DeliveryByFlag", "Delivery__c");
            byFlag.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            byFlag.Fields.Add(Link("Private", "IsUrgent__c", "Opportunity", "IsPrivate.Value"));
            byFlag.Fields.Add(new TextFieldDesign { Name = "Private.Name", DbColumn = "Name" });
            modules.Add(byFlag);

            //取引先責任者の役職 (文字) → 納品の Id。一覧をまたぐ条件は両方の向き (納品 → 役職がその Id の取引先責任者・取引先責任者 → Id が役職の納品)
            var byTitle = Module("ContactByTitle", "Contact");
            byTitle.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            byTitle.Fields.Add(new TextFieldDesign { Name = "LastName", DbColumn = "LastName" });
            byTitle.Fields.Add(Link("TitleDelivery", "Title", "Delivery", "Id.Value"));
            byTitle.Fields.Add(new TextFieldDesign { Name = "TitleDelivery.Name", DbColumn = "Name" });
            byTitle.Fields.Add(List("TitleDeliveries", "Delivery", "Id.Value", "TitleDelivery.Value"));
            modules.Add(byTitle);
            design.Modules.Find("Delivery")!.Fields.Add(List("TitleContacts", "ContactByTitle", "TitleDelivery.Value", "Id.Value"));

            //取引先 → 親取引先を 5 回 (関係は 6 段。ドット記法は 5 段まで)
            var deep = Module("ContactDeep", "Contact");
            deep.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            deep.Fields.Add(new TextFieldDesign { Name = "LastName", DbColumn = "LastName" });
            deep.Fields.Add(Link("Account", "AccountId", "Account", "Id.Value"));
            for (var path = "Account.Parent"; path.Length <= "Account.Parent.Parent.Parent.Parent.Parent".Length; path += ".Parent") deep.LinkFieldNames.Add(path);
            deep.Fields.Add(new TextFieldDesign { Name = FifthLevel, DbColumn = "Name" });
            deep.Fields.Add(new TextFieldDesign { Name = Deepest, DbColumn = "Name" });
            modules.Add(deep);
        }

        // ---------------------------------------------------------------- 数の列と文字の列 (文字にして比べる)

        [Test]
        public async Task 数と文字の結合は数の文字の表現とちょうど同じ値だけを結ぶ()
        {
            var items = await SameAsync("LineByCode", null, ("Name.Value", false));
            //数量 1 (2 行)・1.5・12 の行だけ結ばれる ("01"・"1.50" の納品はどの行とも結ばれない)
            var joined = items.Where(e => TextOf(e, "Delivery.Name") != null).Select(e => TextOf(e, "Delivery.Name")).OrderBy(e => e, StringComparer.Ordinal).ToList();
            Assert.That(joined, Is.EqualTo(new[] { "コード 1", "コード 1", "コード 1.5", "コード 12" }));
        }

        [TestCase("コード 1", 2)]
        [TestCase("コード 1.5", 1)]
        [TestCase("コード 12", 1)]
        //数としては 1・1.5 でも文字が違う納品は、結合先として表示されないので、条件でも合う行は無い
        [TestCase("コード 01", 0)]
        [TestCase("コード 1.50", 0)]
        public async Task 数と文字の結合先の列での条件は表示と同じ行に合う(string deliveryName, int count)
        {
            var items = await SameAsync("LineByCode", Match("Delivery.Name.Value", MatchComparison.Equal, Text(deliveryName)));
            Assert.That(items, Has.Count.EqualTo(count));
            Assert.That(items.Select(e => TextOf(e, "Delivery.Name")), Has.All.EqualTo(deliveryName));
        }

        [Test]
        public async Task 数と文字の結合先の列での部分一致と空の判定()
        {
            Assert.That(await SameAsync("LineByCode", Match("Delivery.Name.Value", MatchComparison.Like, Text("コード"))), Has.Count.EqualTo(4));
            var none = await SameAsync("LineByCode", Match("Delivery.Name.Value", MatchComparison.Equal, Text(null)));
            Assert.That(none.Select(e => TextOf(e, "Delivery.Name")), Has.All.Null);
            Assert.That(none, Has.Count.EqualTo(H.Rows("OpportunityLineItem").Count - 4));
        }

        [Test]
        public async Task 小数の値は整数の列のどの行とも結ばない()
        {
            //従業員数 (整数) が 1 と 12 の取引先を足す。数量 1.5 の品目はどの取引先とも結ばず、整数の列の照会に 1.5 を書かない
            H.Mock.SetValues("Account", IdOf("special"), Row(("NumberOfEmployees", 1m)));
            H.Mock.SetValues("Account", IdOf("noinfo"), Row(("NumberOfEmployees", 12m)));
            try
            {
                var items = (await H.IO.GetListAsync(Search("LineByEmployees", null), 0)).Items;
                var read = H.Queries.Single(e => e.Contains(" FROM Account WHERE NumberOfEmployees IN (", StringComparison.Ordinal));
                Assert.That(read, Does.Not.Contain("1.5"));
                Assert.That(read, Does.Contain("IN (").And.Contain("12"));
                var names = H.Rows("OpportunityLineItem").ToDictionary(e => e.Text("Id")!, e => e.Number("Quantity"));
                foreach (var item in items)
                {
                    var expected = names[Id(item)] switch { 1m => H.Mock.GetRow("Account", IdOf("special"))!.Text("Name"), 12m => H.Mock.GetRow("Account", IdOf("noinfo"))!.Text("Name"), _ => null };
                    if (names[Id(item)] is 1m or 12m or 1.5m) Assert.That(TextOf(item, "Employees.Name"), Is.EqualTo(expected), Id(item));
                }
                Assert.That(items.Where(e => names[Id(e)] == 1.5m).Select(e => TextOf(e, "Employees.Name")), Has.Exactly(1).Null);

                //結合先の列での条件も同じ行
                var matched = (await H.IO.GetListAsync(Search("LineByEmployees", Match("Employees.Name.Value", MatchComparison.NotEqual, Text(null))), 0)).Items;
                Assert.That(matched.Select(e => names[Id(e)]), Has.None.EqualTo(1.5m).And.Some.EqualTo(1m).And.Some.EqualTo(12m));
            }
            finally
            {
                H.Mock.SetValues("Account", IdOf("special"), Row(("NumberOfEmployees", null)));
                H.Mock.SetValues("Account", IdOf("noinfo"), Row(("NumberOfEmployees", null)));
            }
        }

        [TestCase("LineByDate", "ServiceDate", "DeliveryCode__c")]
        [TestCase("DeliveryByFlag", "IsUrgent__c", "IsPrivate")]
        [TestCase("LineByOptions", "Name", "Options__c")]
        public void 突き合わせられない列の組の結合は断る(string module, string from, string to)
        {
            var e = Assert.ThrowsAsync<SalesforceException>(() => H.IO.GetListAsync(Search(module, null), 0));
            Assert.That(e!.Message, Does.Contain($"'{from}'").And.Contain($"'{to}'").And.Contain("not supported"));
            Assert.That(H.Queries, Is.Empty);
        }

        // ---------------------------------------------------------------- Id を入れた文字の列

        async Task<List<ModuleData>> ByTitleAsync(MatchConditionBase? condition)
            => (await H.IO.GetListAsync(Search("ContactByTitle", condition), 0)).Items;

        //文字の列の値が Id の列の値と等しい行 (18 桁の Id。文字の列は大文字小文字を区別しない) だけ
        string[] Joined => new[] { _longIdContact, _upperIdContact };

        [Test]
        public void 足した行の役職は大文字小文字だけ違う_Id()
        {
            //納品の Id は a01 で始まる (先頭 15 文字に小文字がある)。先頭を大文字にした 15 桁は別のレコードの Id の形
            Assert.That(_delivery, Does.StartWith("a01").And.Length.EqualTo(18));
            Assert.That(Soql.ToLongId(_delivery[..15]), Is.EqualTo(_delivery));
            Assert.That(_otherRecordId, Is.Not.EqualTo(_delivery.ToUpperInvariant()));
            Assert.That(_otherRecordId[..15], Is.EqualTo(_delivery[..15].ToUpperInvariant()));
        }

        [Test]
        public async Task 文字の列の_Id_は_18_桁のときだけ_Id_の行と結ぶ()
        {
            //SQL では文字と Id の比べ方が違うので、ここは突き合わせずに期待値を書く
            var items = await ByTitleAsync(null);
            string? NameOf(string id) => TextOf(items.Single(e => Id(e) == id), "TitleDelivery.Name");
            Assert.That(NameOf(_longIdContact), Is.EqualTo(DeliveryName));
            //文字の列は大文字小文字を区別しない (18 桁の Id には大文字小文字だけ違う別の Id が無い)
            Assert.That(NameOf(_upperIdContact), Is.EqualTo(DeliveryName));
            Assert.That(Field<LinkFieldData>(items.Single(e => Id(e) == _upperIdContact), "TitleDelivery")!.DisplayText, Is.EqualTo(DeliveryName));
            //15 桁の値は結ばない (大文字小文字だけ違う 15 桁は別のレコードなので、区別しない文字の列では取り違える)。別のレコードの 18 桁の Id も結ばない
            Assert.That(NameOf(_shortIdContact), Is.Null);
            Assert.That(NameOf(_shortUpperIdContact), Is.Null);
            Assert.That(NameOf(_otherRecordContact), Is.Null);
            Assert.That(items.Where(e => TextOf(e, "TitleDelivery.Name") != null).Select(Id), Is.EquivalentTo(Joined));

            //Id の列に書くのは 18 桁の正しい Id だけ (大文字小文字は末尾 3 文字から戻す)
            var read = H.Queries.Single(e => e.Contains(" FROM Delivery__c WHERE Id IN (", StringComparison.Ordinal));
            Assert.That(read, Does.Contain($"'{_delivery}'").And.Contain($"'{_otherRecordId}'"));
            Assert.That(read, Does.Not.Contain($"'{_delivery[..15]}'").And.Not.Contain($"'{_delivery.ToUpperInvariant()}'").And.Not.Contain("'部長'"));
        }

        [Test]
        public async Task 文字の列の_Id_の結合先の列での条件は表示と同じ行に合う()
        {
            var items = await ByTitleAsync(Match("TitleDelivery.Name.Value", MatchComparison.Like, Text("Id の")));
            Assert.That(items.Select(Id), Is.EquivalentTo(Joined));
            Assert.That(items.Select(e => TextOf(e, "TitleDelivery.Name")), Has.All.EqualTo(DeliveryName));

            //結合先が無い行 (空の判定) は残りの全部
            var none = await ByTitleAsync(Match("TitleDelivery.Name.Value", MatchComparison.Equal, Text(null)));
            Assert.That(none.Select(Id), Is.EquivalentTo(H.Rows("Contact").Select(e => e.Text("Id")!).Except(Joined)));
            Assert.That(none.Select(e => TextOf(e, "TitleDelivery.Name")), Has.All.Null);

            //1 回の照会に収まらない条件 (メモリでの評価) でも同じ
            items = await ByTitleAsync(MultiMatchCondition.And(Match("TitleDelivery.Name.Value", MatchComparison.Like, Text("Id の")), TooLongToSend("LastName.Value")));
            Assert.That(items.Select(Id), Is.EquivalentTo(Joined));
        }

        [Test]
        public async Task 文字の列と_Id_の一覧をまたぐ条件は表示と同じ行に合う()
        {
            async Task<List<string>> IdsAsync(string module, MatchConditionBase condition) => (await H.IO.GetListAsync(Search(module, condition), 0)).Items.Select(Id).ToList();

            //外が Id・子が文字の列 (納品 → 役職がその納品の Id の取引先責任者)
            var child = Match("TitleContacts.LastName.Value", MatchComparison.Like, Text("役職"));
            Assert.That(await IdsAsync("Delivery", child), Is.EqualTo(new[] { _delivery }));
            Assert.That(await IdsAsync("Delivery", Not(child)), Is.EquivalentTo(H.Rows("Delivery__c").Select(e => e.Text("Id")!).Except(new[] { _delivery })));
            Assert.That(await IdsAsync("Delivery", Match("TitleContacts.LastName.Value", MatchComparison.Equal, Text("役職 15 桁"))), Is.Empty);
            Assert.That(await IdsAsync("Delivery", Match("TitleContacts.LastName.Value", MatchComparison.Equal, Text("役職 18 桁 大文字"))), Is.EqualTo(new[] { _delivery }));

            //外が文字の列・子が Id (取引先責任者 → Id が役職の納品)
            var parent = Match("TitleDeliveries.Name.Value", MatchComparison.Like, Text("の納品"));
            Assert.That(await IdsAsync("ContactByTitle", parent), Is.EquivalentTo(Joined));
            Assert.That(await IdsAsync("ContactByTitle", Not(parent)), Is.EquivalentTo(H.Rows("Contact").Select(e => e.Text("Id")!).Except(Joined)));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task 文字の列の_Id_の結合先の列での集計は表示と同じ行をまとめる(bool inMemory)
        {
            var condition = new AggregateCondition("ContactByTitle");
            condition.Groups.Add(new ValueGroup { Variable = "TitleDelivery.Name.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            //1 回の照会に収まらない条件を付けると、行を読んでメモリで集計する
            if (inMemory) condition.Condition = TooLongToSend("LastName.Value");
            var result = (await H.IO.AggregateAsync(new() { condition }))[0];
            Assert.That(H.Queries.Any(e => e.Contains("GROUP BY Title", StringComparison.Ordinal)), Is.EqualTo(!inMemory));

            var groups = result.Rows.ToDictionary(e => e.Key(0) as string ?? string.Empty, e => e.Number(0));
            Assert.That(groups.Keys, Is.EquivalentTo(new[] { DeliveryName, string.Empty }));
            Assert.That(groups[DeliveryName], Is.EqualTo(Joined.Length));
            Assert.That(groups[string.Empty], Is.EqualTo(H.Rows("Contact").Count - Joined.Length));
        }

        // ---------------------------------------------------------------- ドット記法の段数を超える結合

        List<string> DataQueries => H.Queries.Where(e => !e.StartsWith("SELECT COUNT()", StringComparison.Ordinal)).ToList();

        [Test]
        public async Task 六段目の親の列は別に読んで突き合わせる()
        {
            var items = await SameAsync("ContactDeep", null, ("LastName.Value", false));
            var deep = items.Single(e => Id(e) == _deepContact);
            Assert.That(TextOf(deep, FifthLevel), Is.EqualTo("階層 2"));
            Assert.That(TextOf(deep, Deepest), Is.EqualTo("階層 1"));

            //5 段目まではドット記法、6 段目は書かない (Salesforce の制限)。6 段目は取引先を Id で読む
            var main = DataQueries.Single(e => e.Contains(" FROM Contact", StringComparison.Ordinal));
            Assert.That(main, Does.Contain("Account.Parent.Parent.Parent.Parent.Name"));
            Assert.That(main, Does.Contain("Account.Parent.Parent.Parent.Parent.ParentId"));
            Assert.That(main, Does.Not.Contain("Account.Parent.Parent.Parent.Parent.Parent."));
            Assert.That(DataQueries, Has.Some.Matches<string>(e => e.Contains(" FROM Account WHERE Id IN (", StringComparison.Ordinal)));
        }

        [Test]
        public async Task 六段目の親の列での条件と並びとページ()
        {
            var items = await SameAsync("ContactDeep", Match(Deepest + ".Value", MatchComparison.Equal, Text("階層 1")));
            Assert.That(items.Select(Id), Is.EqualTo(new[] { _deepContact }));
            Assert.That(await SameAsync("ContactDeep", Match(Deepest + ".Value", MatchComparison.Like, Text("階層 2"))), Is.Empty);
            await SameAsync("ContactDeep", Match(Deepest + ".Value", MatchComparison.Equal, Text(null)));

            foreach (var descending in new[] { false, true })
            {
                var sorted = await SameAsync("ContactDeep", null, (Deepest + ".Value", descending));
                Assert.That(Id(descending ? sorted.First() : sorted.Last()), Is.EqualTo(_deepContact));
                var search = Search("ContactDeep", null, (Deepest + ".Value", descending));
                search.LimitCount = 4;
                await SameAsync(search, 1);
            }
        }
    }
}
