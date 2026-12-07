using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Salesforce.Mock;
using static Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>
    /// 副照会 (半結合) の FROM に書けないオブジェクト (Salesforce の制限。モックも断る) の一覧をまたぐ条件は、子を読んで値を集める。
    /// データは架空のオブジェクト (Meeting__c と、それを指す EventAttendee)。
    /// </summary>
    [TestFixture(false)]
    [TestFixture(true)]
    public class MockSemiJoinObjectTest
    {
        readonly bool _reversed;
        MockHarness _h = null!;

        public MockSemiJoinObjectTest(bool reversed) => _reversed = reversed;

        static MockSalesforce CreateMock() => MockSalesforce.FromObject(new
        {
            objects = new Dictionary<string, object>
            {
                ["Meeting__c"] = new { label = "会議", keyPrefix = "a01", custom = true, fields = new Dictionary<string, object> { ["Name"] = new { type = "string", label = "名前", length = 80, nameField = true, nillable = false } } },
                ["EventAttendee"] = new
                {
                    label = "出席者",
                    keyPrefix = "020",
                    fields = new Dictionary<string, object>
                    {
                        ["Status"] = new { type = "string", label = "状況", length = 40 },
                        ["Meeting__c"] = new { type = "reference", label = "会議", referenceTo = "Meeting__c", relationshipName = "Meeting__r" },
                    },
                },
            },
            records = new Dictionary<string, object>
            {
                ["Meeting__c"] = new List<object> { new Dictionary<string, object?> { ["$key"] = "m1", ["Name"] = "定例" }, new Dictionary<string, object?> { ["$key"] = "m2", ["Name"] = "臨時" }, new Dictionary<string, object?> { ["$key"] = "m3", ["Name"] = "出席者なし" } },
                ["EventAttendee"] = new List<object>
                {
                    new Dictionary<string, object?> { ["Status"] = "Accepted", ["Meeting__c"] = "@m1" },
                    new Dictionary<string, object?> { ["Status"] = "Declined", ["Meeting__c"] = "@m1" },
                    new Dictionary<string, object?> { ["Status"] = "Declined", ["Meeting__c"] = "@m2" },
                    new Dictionary<string, object?> { ["Status"] = "Accepted", ["Meeting__c"] = null },
                },
            },
        });

        static void EditDesign(DesignData design)
        {
            var modules = (IEditableModuleDesign)design.Modules;
            var attendee = new ModuleDesign { Name = "Attendee", DataSourceName = TestConnections.DataSourceName, DbTable = "EventAttendee" };
            attendee.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            attendee.Fields.Add(new TextFieldDesign { Name = "Status", DbColumn = "Status" });
            attendee.Fields.Add(new LinkFieldDesign { Name = "Meeting", DbColumn = "Meeting__c", SearchCondition = new SearchCondition("Meeting"), ValueVariable = "Id.Value", DisplayTextVariable = "Name.Value" });
            modules.Add(attendee);

            var meeting = new ModuleDesign { Name = "Meeting", DataSourceName = TestConnections.DataSourceName, DbTable = "Meeting__c" };
            meeting.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            meeting.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            meeting.Fields.Add(new ListFieldDesign
            {
                Name = "Attendees",
                SearchCondition = new SearchCondition("Attendee")
                {
                    Condition = MultiMatchCondition.And(new FieldVariableMatchCondition { SearchTargetVariable = "Meeting.Value", Comparison = MatchComparison.Equal, Variable = "Id.Value" }),
                },
            });
            modules.Add(meeting);
        }

        [OneTimeSetUp]
        public async Task StartAsync() => _h = await MockHarness.StartAsync(_reversed, editDesign: EditDesign, mock: CreateMock());

        [OneTimeTearDown]
        public async Task StopAsync() => await _h.DisposeAsync();

        [SetUp]
        public void ClearRequests() => _h.Mock.ClearRequests();

        async Task<List<string?>> NamesAsync(MatchConditionBase condition)
        {
            var search = new SearchCondition("Meeting") { Condition = condition };
            search.SortConditions.Add(new SortCondition { Variable = "Name.Value" });
            return (await _h.IO.GetListAsync(search, 0)).Items.Select(e => TextOf(e, "Name")).ToList();
        }

        [Test]
        public async Task EventAttendee_の一覧をまたぐ条件は副照会にしないで値を集める()
        {
            var accepted = Match("Attendees.Status.Value", MatchComparison.Equal, Text("Accepted"));
            Assert.That(await NamesAsync(accepted), Is.EqualTo(new[] { "定例" }));
            Assert.That(_h.Queries, Has.None.Contains("(SELECT"));
            Assert.That(_h.Queries, Has.Some.Contains(" FROM EventAttendee WHERE "));

            //否定 (出席者のいない会議も合う)
            _h.Mock.ClearRequests();
            var not = new MultiMatchCondition { IsNot = true };
            not.Children.Add(accepted);
            Assert.That(await NamesAsync(not), Is.EqualTo(new[] { "出席者なし", "臨時" }));
            Assert.That(_h.Queries, Has.None.Contains("(SELECT"));
        }
    }
}
