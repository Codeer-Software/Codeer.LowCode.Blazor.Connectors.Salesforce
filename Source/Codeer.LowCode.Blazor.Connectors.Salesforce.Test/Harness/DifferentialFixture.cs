using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Match;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness
{
    /// <summary>
    /// モック + コネクターと、同じデータの SQLite (本体の SQL の経路) を並べる読み出しのテストの基底。
    /// 読み出しは行を変えないので、モックと SQLite はフィクスチャで 1 回だけ作る (要求の記録はテストごとに消す)。
    /// 引数 reversed = true はモックの切り替えを全部逆 (<see cref="Salesforce.Mock.SalesforceMockOptions.Reversed"/>) にして同じ期待値で流す。
    /// </summary>
    public abstract class DifferentialFixture
    {
        protected readonly bool Reversed;
        protected MockHarness H = null!;
        protected SqliteMirror Sql = null!;

        protected DifferentialFixture(bool reversed) => Reversed = reversed;

        /// <summary>メタ情報を読む前にモックを変える (行を足すなど)。SQLite には変えた後のデータが入る。</summary>
        protected virtual void EditMock(global::Salesforce.Mock.MockSalesforce mock) { }

        /// <summary>モジュールを足す・変える (コネクターの側と SQLite の側の両方に同じ変更をする)。</summary>
        protected virtual void EditDesign(DesignData design) { }

        [OneTimeSetUp]
        public async Task StartAsync()
        {
            H = await MockHarness.StartAsync(Reversed, editDesign: EditDesign, editMock: EditMock);
            Sql = new SqliteMirror(H.Mock, EditDesign);
        }

        [OneTimeTearDown]
        public async Task StopAsync()
        {
            Sql.Dispose();
            await H.DisposeAsync();
        }

        [SetUp]
        public void ClearRequests() => H.Mock.ClearRequests();

        protected static SearchCondition Search(string module, MatchConditionBase? condition, params (string Variable, bool Descending)[] sorts)
        {
            var search = new SearchCondition(module) { Condition = condition };
            foreach (var (variable, descending) in sorts) search.SortConditions.Add(new SortCondition { Variable = variable, IsDescending = descending });
            //並びを決め切る (同じ値の行の順は Salesforce と SQL で違いうる)
            search.SortConditions.Add(new SortCondition { Variable = "Id.Value" });
            return search;
        }

        protected static MultiMatchCondition Not(MatchConditionBase condition)
        {
            return new MultiMatchCondition { IsNot = true, Children = new() { condition } };
        }

        /// <summary>同じ検索をコネクターと SQLite で行い、行 (全部のフィールド) と件数が同じことを確かめる。コネクターの結果を返す。</summary>
        protected async Task<List<ModuleData>> SameAsync(SearchCondition search, int page = 0)
        {
            var sf = await H.IO.GetListAsync(search, page);
            var sql = await Sql.IO.GetListAsync(search, page);
            Assert.Multiple(() =>
            {
                Assert.That(sf.Items.Select(e => SqliteMirror.Normalize(e)), Is.EqualTo(sql.Items.Select(e => SqliteMirror.Normalize(e))), "rows");
                Assert.That(sf.TotalCount, Is.EqualTo(sql.TotalCount), "TotalCount");
            });
            return sf.Items;
        }

        protected Task<List<ModuleData>> SameAsync(string module, MatchConditionBase? condition, params (string Variable, bool Descending)[] sorts)
            => SameAsync(Search(module, condition, sorts));

        protected string IdOf(string key) => H.Mock.GetId(key);
    }
}
