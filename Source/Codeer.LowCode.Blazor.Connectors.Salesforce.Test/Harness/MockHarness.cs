using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Salesforce.Mock;
using System.Reflection;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness
{
    /// <summary>
    /// モック (Salesforce.Mock) をプロセスの中で立て (実ポートは開かない)、本物のコネクターと本体の ModuleDataIO をつなぐ。
    /// データは mock-data.json (架空のサンプル。テストごとに作り直す)。データソース名は "SF"。
    /// メタ情報はモックの describe から作る (メタ情報の更新と同じ: 読んだ定義 → ファイルの形 → 読み直し)。
    /// </summary>
    public sealed class MockHarness : IAsyncDisposable
    {
        public const string Url = "http://localhost";

        static int _tenantNumber;

        WebApplication _app = null!;
        string _tenant = string.Empty;
        public MockSalesforce Mock { get; private set; } = null!;
        public HttpMessageHandler Handler { get; private set; } = null!;
        internal SalesforceConnection Connection { get; private set; } = null!;
        /// <summary>やり直しで待とうとした時間 (実際には待たない)。</summary>
        public List<TimeSpan> Delays { get; } = new();
        public SalesforceConnector Connector { get; private set; } = null!;
        public DbAccessor Accessor { get; private set; } = null!;
        public DesignData Design { get; private set; } = null!;
        public ModuleDataIO IO { get; private set; } = null!;

        MockHarness() { }

        public class Auth : IAuthenticationContext
        {
            public Task<string> GetCurrentUserIdAsync() => Task.FromResult("U1");
        }

        public static string DataPath => Path.Combine(AppContext.BaseDirectory, "mock-data.json");

        /// <param name="reversed">モックの切り替えを逆 (<see cref="SalesforceMockOptions.Reversed"/>) にする。</param>
        /// <param name="edit">接続の設定を変えるとき。</param>
        /// <param name="editDesign">モジュールを足す・変えるとき。</param>
        /// <param name="editMock">メタ情報を読む前にモックを変えるとき (項目のフラグなど)。</param>
        /// <param name="mock">mock-data.json 以外のデータのモックを使うとき。</param>
        /// <param name="wrapHandler">コネクターとモックの間に挟むハンドラー (要求の合間にモックの行を変えるなど)。</param>
        public static async Task<MockHarness> StartAsync(bool reversed = false, Action<SalesforceConnectionSettings>? edit = null, Action<DesignData>? editDesign = null, Action<MockSalesforce>? editMock = null,
            MockSalesforce? mock = null, Func<HttpMessageHandler, HttpMessageHandler>? wrapHandler = null)
        {
            var h = new MockHarness { Mock = mock ?? MockSalesforce.FromFile(DataPath) };
            if (reversed) h.Mock.Options = SalesforceMockOptions.Reversed();
            editMock?.Invoke(h.Mock);

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            h._app = builder.Build();
            h._app.MapMockSalesforce(h.Mock);
            await h._app.StartAsync();
            h.Handler = new AbortAsHttpRequestExceptionHandler(h._app.GetTestServer().CreateHandler());
            if (wrapHandler != null) h.Handler = wrapHandler(h.Handler);

            var settings = new SalesforceConnectionSettings
            {
                Name = TestConnections.DataSourceName,
                Url = Url,
                ClientId = h.Mock.ClientId,
                ClientSecret = h.Mock.ClientSecret,
                ApiVersion = h.Mock.ApiVersion,
            };
            edit?.Invoke(settings);
            h.Connection = h.CreateConnection(settings);
            var tables = await h.Connection.ReadTableDefinitionsAsync();
            var json = System.Text.Encoding.UTF8.GetString(SalesforceMetadataFile.Serialize(settings.ApiVersion, tables));
            h.Connector = new SalesforceConnector(h.Connection, SalesforceMetadataFile.FromContent(json));
            h.Mock.ClearRequests();

            h._tenant = "sf-mock-" + Interlocked.Increment(ref _tenantNumber);
            h.Accessor = new DbAccessor(new[] { TestConnections.DataSource(string.Empty) }, h._tenant) { Connectors = new[] { h.Connector } };
            h.Design = CreateDesign();
            editDesign?.Invoke(h.Design);
            AdjustDesign(h.Design);
            h.IO = new ModuleDataIO(h.Design, new Auth(), h.Accessor, null!);
            return h;
        }

        public async ValueTask DisposeAsync()
        {
            DbAccessor.ClearTableDefinitionCache(_tenant);
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        internal SalesforceConnection CreateConnection(SalesforceConnectionSettings settings)
            => new(settings, Handler)
            {
                Delay = e =>
                {
                    lock (Delays) Delays.Add(e);
                    return Task.CompletedTask;
                },
            };

        /// <summary>同じ設計で ModuleDataIO を作り直す (設計を変えたあと)。</summary>
        public void Rebuild(Action<DesignData> editDesign)
        {
            Design = CreateDesign();
            editDesign(Design);
            AdjustDesign(Design);
            IO = new ModuleDataIO(Design, new Auth(), Accessor, null!);
        }

        static ModuleDesign Module(string name, string table)
            => new() { Name = name, DataSourceName = TestConnections.DataSourceName, DbTable = table, CanCreate = true, CanUpdate = true, CanDelete = true };

        static LinkFieldDesign Link(string name, string column, string module, string display)
            => new() { Name = name, DbColumn = column, SearchCondition = new SearchCondition(module), ValueVariable = "Id.Value", DisplayTextVariable = display };

        static ListFieldDesign List(string name, string module, string parentLink)
            => new()
            {
                Name = name,
                SearchCondition = new SearchCondition(module)
                {
                    Condition = MultiMatchCondition.And(new FieldVariableMatchCondition { SearchTargetVariable = parentLink, Comparison = MatchComparison.Equal, Variable = "Id.Value" }),
                },
            };

        /// <summary>
        /// モジュール: User / Account (親取引先・所有者へのリンク・一覧 Contacts / Opportunities) / Contact (Account・Account.Owner の 2 段) /
        /// Opportunity (Account・一覧 Lines / Deliveries) / LineItem / Delivery (Opportunity・Opportunity.Account の 2 段) /
        /// Task (多態の参照 WhatId を Account へのリンクとして) / OpportunityLocked (LastModifiedDate で楽観ロック) / OpportunityModstamp (SystemModstamp で楽観ロック)。
        /// フィールド名を UpdatedAt・CreatedAt などにすると本体のシステムフィールドになるので避ける。
        /// </summary>
        internal static DesignData CreateDesign()
        {
            var d = new DesignData();
            var modules = (IEditableModuleDesign)d.Modules;

            var user = Module("User", "User");
            user.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            user.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            user.Fields.Add(new TextFieldDesign { Name = "Department", DbColumn = "Department" });
            user.Fields.Add(new BooleanFieldDesign { Name = "IsActive", DbColumn = "IsActive" });
            modules.Add(user);

            var account = Module("Account", "Account");
            account.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            account.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            account.Fields.Add(new TextFieldDesign { Name = "Type", DbColumn = "Type" });
            account.Fields.Add(new TextFieldDesign { Name = "Industry", DbColumn = "Industry" });
            account.Fields.Add(new TextFieldDesign { Name = "Phone", DbColumn = "Phone" });
            account.Fields.Add(new NumberFieldDesign { Name = "AnnualRevenue", DbColumn = "AnnualRevenue" });
            account.Fields.Add(new NumberFieldDesign { Name = "NumberOfEmployees", DbColumn = "NumberOfEmployees" });
            account.Fields.Add(new TextFieldDesign { Name = "Description", DbColumn = "Description" });
            account.Fields.Add(new TextFieldDesign { Name = "AccountCode", DbColumn = "AccountCode__c" });
            account.Fields.Add(new DateTimeFieldDesign { Name = "Modified", DbColumn = "LastModifiedDate", SaveAsUtc = true });
            account.Fields.Add(Link("Parent", "ParentId", "Account", "Name.Value"));
            account.Fields.Add(Link("Owner", "OwnerId", "User", "Name.Value"));
            account.Fields.Add(new TextFieldDesign { Name = "Parent.Name", DbColumn = "Name" });
            account.Fields.Add(new TextFieldDesign { Name = "Owner.Name", DbColumn = "Name" });
            account.Fields.Add(new BooleanFieldDesign { Name = "Owner.IsActive", DbColumn = "IsActive" });
            account.Fields.Add(List("Contacts", "Contact", "Account.Value"));
            account.Fields.Add(List("Opportunities", "Opportunity", "Account.Value"));
            //同じ子モジュールの 2 つ目の一覧 (一覧をまたぐ条件を 3 つ並べるため)
            account.Fields.Add(List("OtherContacts", "Contact", "Account.Value"));
            modules.Add(account);

            var contact = Module("Contact", "Contact");
            contact.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            contact.Fields.Add(new TextFieldDesign { Name = "LastName", DbColumn = "LastName" });
            contact.Fields.Add(new TextFieldDesign { Name = "FirstName", DbColumn = "FirstName" });
            contact.Fields.Add(new TextFieldDesign { Name = "Title", DbColumn = "Title" });
            contact.Fields.Add(new TextFieldDesign { Name = "Email", DbColumn = "Email" });
            contact.Fields.Add(new DateFieldDesign { Name = "Birthdate", DbColumn = "Birthdate" });
            contact.Fields.Add(new BooleanFieldDesign { Name = "DoNotCall", DbColumn = "DoNotCall" });
            contact.Fields.Add(Link("Account", "AccountId", "Account", "Name.Value"));
            contact.Fields.Add(new TextFieldDesign { Name = "Account.Name", DbColumn = "Name" });
            contact.Fields.Add(new TextFieldDesign { Name = "Account.Industry", DbColumn = "Industry" });
            contact.LinkFieldNames.Add("Account.Owner");
            contact.Fields.Add(new TextFieldDesign { Name = "Account.Owner.Name", DbColumn = "Name" });
            modules.Add(contact);

            var opportunity = Module("Opportunity", "Opportunity");
            opportunity.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            opportunity.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            opportunity.Fields.Add(new TextFieldDesign { Name = "StageName", DbColumn = "StageName" });
            opportunity.Fields.Add(new NumberFieldDesign { Name = "Amount", DbColumn = "Amount" });
            opportunity.Fields.Add(new NumberFieldDesign { Name = "Probability", DbColumn = "Probability" });
            opportunity.Fields.Add(new DateFieldDesign { Name = "CloseDate", DbColumn = "CloseDate" });
            opportunity.Fields.Add(new NumberFieldDesign { Name = "AmountWithTax", DbColumn = "AmountWithTax__c" });
            opportunity.Fields.Add(new BooleanFieldDesign { Name = "IsPrivate", DbColumn = "IsPrivate" });
            opportunity.Fields.Add(Link("Account", "AccountId", "Account", "Name.Value"));
            opportunity.Fields.Add(new TextFieldDesign { Name = "Account.Name", DbColumn = "Name" });
            opportunity.Fields.Add(new TextFieldDesign { Name = "Account.Industry", DbColumn = "Industry" });
            opportunity.Fields.Add(List("Lines", "LineItem", "Opportunity.Value"));
            opportunity.Fields.Add(List("Deliveries", "Delivery", "Opportunity.Value"));
            //外の列が参照 (AccountId) の一覧: 同じ取引先の取引先責任者
            opportunity.Fields.Add(new ListFieldDesign
            {
                Name = "AccountContacts",
                SearchCondition = new SearchCondition("Contact")
                {
                    Condition = MultiMatchCondition.And(new FieldVariableMatchCondition { SearchTargetVariable = "Account.Value", Comparison = MatchComparison.Equal, Variable = "Account.Value" }),
                },
            });
            modules.Add(opportunity);

            var line = Module("LineItem", "OpportunityLineItem");
            line.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            line.Fields.Add(Link("Opportunity", "OpportunityId", "Opportunity", "Name.Value"));
            line.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            line.Fields.Add(new NumberFieldDesign { Name = "Quantity", DbColumn = "Quantity" });
            line.Fields.Add(new NumberFieldDesign { Name = "UnitPrice", DbColumn = "UnitPrice" });
            line.Fields.Add(new NumberFieldDesign { Name = "TotalPrice", DbColumn = "TotalPrice" });
            line.Fields.Add(new DateFieldDesign { Name = "ServiceDate", DbColumn = "ServiceDate" });
            modules.Add(line);

            var delivery = Module("Delivery", "Delivery__c");
            delivery.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            delivery.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            delivery.Fields.Add(Link("Opportunity", "Opportunity__c", "Opportunity", "Name.Value"));
            delivery.Fields.Add(new TextFieldDesign { Name = "Code", DbColumn = "DeliveryCode__c" });
            delivery.Fields.Add(new DateFieldDesign { Name = "ScheduledDate", DbColumn = "ScheduledDate__c" });
            delivery.Fields.Add(new DateTimeFieldDesign { Name = "DeliveredAt", DbColumn = "DeliveredAt__c", SaveAsUtc = true });
            delivery.Fields.Add(new TimeFieldDesign { Name = "DeliveryTime", DbColumn = "DeliveryTime__c" });
            delivery.Fields.Add(new BooleanFieldDesign { Name = "IsUrgent", DbColumn = "IsUrgent__c" });
            delivery.Fields.Add(new NumberFieldDesign { Name = "DiscountRate", DbColumn = "DiscountRate__c" });
            delivery.Fields.Add(new NumberFieldDesign { Name = "Quantity", DbColumn = "Quantity__c" });
            delivery.Fields.Add(new TextFieldDesign { Name = "Options", DbColumn = "Options__c" });
            delivery.Fields.Add(new TextFieldDesign { Name = "Status", DbColumn = "Status__c" });
            delivery.Fields.Add(new TextFieldDesign { Name = "Notes", DbColumn = "Notes__c" });
            delivery.Fields.Add(new TextFieldDesign { Name = "Opportunity.Name", DbColumn = "Name" });
            delivery.Fields.Add(new NumberFieldDesign { Name = "Opportunity.Amount", DbColumn = "Amount" });
            delivery.Fields.Add(new BooleanFieldDesign { Name = "Opportunity.IsPrivate", DbColumn = "IsPrivate" });
            delivery.LinkFieldNames.Add("Opportunity.Account");
            delivery.Fields.Add(new TextFieldDesign { Name = "Opportunity.Account.Name", DbColumn = "Name" });
            modules.Add(delivery);

            //多態の参照 (WhatId は Account か Opportunity)。取引先へのリンクとして読む (商談を指す行は結合先が無い = 空)
            var task = Module("Task", "Task");
            task.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            task.Fields.Add(new TextFieldDesign { Name = "Subject", DbColumn = "Subject" });
            task.Fields.Add(new TextFieldDesign { Name = "Status", DbColumn = "Status" });
            task.Fields.Add(new DateFieldDesign { Name = "ActivityDate", DbColumn = "ActivityDate" });
            task.Fields.Add(Link("What", "WhatId", "Account", "Name.Value"));
            task.Fields.Add(new TextFieldDesign { Name = "What.Name", DbColumn = "Name" });
            modules.Add(task);

            var locked = Module("OpportunityLocked", "Opportunity");
            locked.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            locked.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            locked.Fields.Add(new NumberFieldDesign { Name = "Amount", DbColumn = "Amount" });
            locked.Fields.Add(new OptimisticLockingFieldDesign { Name = SystemFieldNames.OptimisticLocking, DbColumn = "LastModifiedDate" });
            modules.Add(locked);

            var modstamp = Module("OpportunityModstamp", "Opportunity");
            modstamp.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            modstamp.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            modstamp.Fields.Add(new OptimisticLockingFieldDesign { Name = SystemFieldNames.OptimisticLocking, DbColumn = "SystemModstamp" });
            modules.Add(modstamp);
            return d;
        }

        //実行時のデザインの読み込みと同じ正規化 (リンク先のリンクのフィールドを合成する)。本体の internal なのでテストだけリフレクションで呼ぶ
        internal static void AdjustDesign(DesignData d)
        {
            var adjust = typeof(DesignData).Assembly.GetType("Codeer.LowCode.Blazor.DesignLogic.ModuleDesignConsistencyLogic")!
                .GetMethod("Adjust", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, new[] { typeof(DesignData) })!;
            adjust.Invoke(null, new object[] { d });
        }

        // ---------------------------------------------------------------- 確かめる道具

        public IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows(string objectName) => Mock.GetRows(objectName);

        /// <summary>照会 (SOQL) の一覧 (トークン・describe を除く)。</summary>
        public List<string> Queries => Mock.Requests.Where(e => e.Soql != null).Select(e => e.Soql!).ToList();

        /// <summary>書き込みの要求 (POST / PATCH / DELETE。トークンと composite を除く)。</summary>
        public List<MockRecordedRequest> WriteRequests
            => Mock.Requests.Where(e => e.Method is "POST" or "PATCH" or "DELETE" && e.Path.Contains("/sobjects/")).ToList();
    }

    /// <summary>
    /// TestServer はサーバーが接続を切ると OperationCanceledException を投げる。実際の通信で接続が切れたときと同じ HttpRequestException にする。
    /// </summary>
    sealed class AbortAsHttpRequestExceptionHandler : DelegatingHandler
    {
        public AbortAsHttpRequestExceptionHandler(HttpMessageHandler inner) : base(inner) { }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                return await base.SendAsync(request, cancellationToken);
            }
            catch (Exception e) when (e is not HttpRequestException && !cancellationToken.IsCancellationRequested)
            {
                throw new HttpRequestException("The connection was closed by the server: " + e.Message, e);
            }
        }
    }

    /// <summary>要求をモックへ送る直前に処理を挟む (照会と書き込みの間にほかの人が行を更新する、など)。</summary>
    public sealed class BeforeSendHandler : DelegatingHandler
    {
        readonly Action<HttpRequestMessage> _beforeSend;

        public BeforeSendHandler(HttpMessageHandler inner, Action<HttpRequestMessage> beforeSend) : base(inner) => _beforeSend = beforeSend;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _beforeSend(request);
            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>モックを相手にしたテストの共通の道具。</summary>
    public static class MockTestUtil
    {
        public static FieldValueMatchCondition Match(string variable, MatchComparison comparison, MultiTypeValue value)
            => new() { SearchTargetVariable = variable, Comparison = comparison, Value = value };

        public static StringValue Text(string? value) => new() { Value = value };
        public static DecimalValue Number(decimal? value) => new() { Value = value };
        public static BooleanValue Bool(bool? value) => new() { Value = value };
        public static DateOnlyValue Date(DateOnly? value) => new() { Value = value };
        public static DateTimeValue DateTimeV(DateTime? value) => new() { Value = value };

        /// <summary>
        /// どの行にも合う、1 回の照会の URL に収まらない条件 (文字の列がたくさんの値のどれとも違う)。
        /// これを and で足すと、条件に合う行を全部読んでメモリで並べる・メモリで評価する経路になる。列は全部の行に値がある文字の列。
        /// </summary>
        public static FieldValueMatchCondition TooLongToSend(string variable)
            => Match(variable, MatchComparison.NotIn, new ListValue<string> { Value = Enumerable.Range(0, 400).Select(i => "どの行にも無い値-" + i.ToString("D5") + new string('x', 20)).ToList() });

        /// <summary>本体の文言 (本体の internal のリソース。テストだけリフレクションで読む)。</summary>
        public static string CoreMessage(string name)
            => (string)typeof(DesignData).Assembly.GetType("Codeer.LowCode.Blazor.Properties.Resources")!
                .GetProperty(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(null)!;

        public static string Id(ModuleData data) => ((IdFieldData)data.Fields["Id"]).Value!;

        public static T? Field<T>(ModuleData data, string name) where T : FieldDataBase
            => data.Fields.TryGetValue(name, out var value) ? (T)value : null;

        public static string? TextOf(ModuleData data, string name) => Field<TextFieldData>(data, name)?.Value;
        public static decimal? NumberOf(ModuleData data, string name) => Field<NumberFieldData>(data, name)?.Value;

        public static string? Text(this IReadOnlyDictionary<string, object?> row, string name) => (string?)row[name];
        public static decimal? Number(this IReadOnlyDictionary<string, object?> row, string name) => (decimal?)row[name];
    }
}
