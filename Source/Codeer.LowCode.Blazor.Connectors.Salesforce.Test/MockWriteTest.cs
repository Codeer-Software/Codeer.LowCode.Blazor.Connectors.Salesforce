using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Text.Json;
using static Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>
    /// モック + コネクター + 本体の ModuleDataIO で、作成・更新・削除・楽観ロック (412 と先の照会)・失敗したときの戻せなかった行を確かめる。
    /// </summary>
    [TestFixture(false)]
    [TestFixture(true)]
    public class MockWriteTest
    {
        readonly bool _reversed;
        MockHarness _h = null!;
        //コネクターの要求をモックへ送る直前に挟む処理 (照会と書き込みの間のほかの人の更新)
        Action<HttpRequestMessage>? _beforeSend;

        public MockWriteTest(bool reversed) => _reversed = reversed;

        [SetUp]
        public async Task SetUp()
        {
            _beforeSend = null;
            _h = await MockHarness.StartAsync(_reversed, wrapHandler: inner => new BeforeSendHandler(inner, e => _beforeSend?.Invoke(e)));
        }

        [TearDown]
        public async Task TearDown() => await _h.DisposeAsync();

        Task<List<ModuleSubmitResult>> SubmitAsync(params ModuleSubmitData[] data) => _h.IO.SubmitWithTransactionAsync(data.ToList());

        static ModuleSubmitData AddData(string module, Action<ModuleData> fill)
        {
            var tempId = IdFieldData.NewId();
            var data = new ModuleData { Name = module };
            data.Fields["Id"] = tempId;
            fill(data);
            return new ModuleSubmitData { ModuleName = module, Id = tempId.Value!, Add = new() { data } };
        }

        static ModuleSubmitData UpdateData(string module, string id, Action<ModuleData> fill)
        {
            var data = new ModuleData { Name = module };
            data.Fields["Id"] = new IdFieldData { Value = id };
            fill(data);
            return new ModuleSubmitData { ModuleName = module, Id = id, Update = new() { data } };
        }

        async Task<ModuleSubmitResult> AddAsync(string module, Action<ModuleData> fill) => (await SubmitAsync(AddData(module, fill))).Single();

        async Task<ModuleSubmitResult> UpdateAsync(string module, string id, Action<ModuleData> fill) => (await SubmitAsync(UpdateData(module, id, fill))).Single();

        async Task<ModuleSubmitResult> DeleteAsync(string module, string id, OptimisticLockingFieldData? locking = null)
            => (await SubmitAsync(new ModuleSubmitData { ModuleName = module, Id = id, Delete = new() { new ModuleDeleteInfo { ModuleName = module, Id = id, OptimisticLockingFieldData = locking } } })).Single();

        async Task<ModuleData?> DetailAsync(string module, string id)
            => (await _h.IO.GetListAsync(new SearchCondition(module) { Condition = Match("Id.Value", MatchComparison.Equal, Text(id)) }, 0)).Items.SingleOrDefault();

        static void AssertSucceeded(ModuleSubmitResult result) => Assert.That(result.ExceptionMessage, Is.Empty, result.ExceptionMessage);

        static SalesforceException? FindSalesforceException(Exception? e)
        {
            for (; e != null; e = e.InnerException) if (e is SalesforceException sf) return sf;
            return null;
        }

        static Dictionary<string, JsonElement> Body(global::Salesforce.Mock.MockRecordedRequest request) => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(request.Body!)!;

        // ---------------------------------------------------------------- 作成

        [Test]
        public async Task 作成は返った_Id_の行ができる()
        {
            var result = await AddAsync("Opportunity", e =>
            {
                e.Fields["Name"] = new TextFieldData { Value = "新規 'テスト' 案件" };
                e.Fields["StageName"] = new TextFieldData { Value = "Prospecting" };
                e.Fields["Amount"] = new NumberFieldData { Value = 1234.5m };
                e.Fields["CloseDate"] = new DateFieldData { Value = new DateOnly(2026, 12, 31) };
                e.Fields["IsPrivate"] = new BooleanFieldData { Value = true };
                e.Fields["Account"] = new LinkFieldData { Value = _h.Mock.GetId("acme") };
                //数式の項目 (作成できない) は黙って外す
                e.Fields["AmountWithTax"] = new NumberFieldData { Value = 1 };
                //空の値は送らない (既定値を潰さない)
                e.Fields["Probability"] = new NumberFieldData { Value = null };
            });
            AssertSucceeded(result);
            var row = _h.Mock.GetRow("Opportunity", result.DestinationId)!;
            Assert.That(row["Name"], Is.EqualTo("新規 'テスト' 案件"));
            Assert.That(row["Amount"], Is.EqualTo(1234.5m));
            Assert.That(row["CloseDate"], Is.EqualTo(new DateOnly(2026, 12, 31)));
            Assert.That(row["IsPrivate"], Is.EqualTo(true));
            //数式の項目 (金額 × 1.1。小数 0 桁) はモックが計算する
            Assert.That(row["AmountWithTax__c"], Is.EqualTo(1358m));
            var post = _h.WriteRequests.Single();
            Assert.That(post.Method, Is.EqualTo("POST"));
            Assert.That(post.Path, Does.EndWith("/sobjects/Opportunity"));
            Assert.That(Body(post).Keys, Is.EquivalentTo(new[] { "Name", "StageName", "Amount", "CloseDate", "IsPrivate", "AccountId" }));
            //読み直し (リンクの表示名)
            var read = (await DetailAsync("Opportunity", result.DestinationId))!;
            Assert.That(Field<LinkFieldData>(read, "Account")!.DisplayText, Is.EqualTo("株式会社サンプル商事"));
        }

        [Test]
        public async Task 日時と時刻の作成()
        {
            var at = new DateTime(2026, 2, 3, 4, 5, 6, 789, DateTimeKind.Utc);
            var result = await AddAsync("Delivery", e =>
            {
                e.Fields["Name"] = new TextFieldData { Value = "新しい納品" };
                e.Fields["DeliveredAt"] = new DateTimeFieldData { Value = at };
                e.Fields["DeliveryTime"] = new TimeFieldData { Value = new TimeOnly(8, 9, 10, 500) };
                e.Fields["Options"] = new TextFieldData { Value = "Gift;Weekend" };
            });
            AssertSucceeded(result);
            var body = Body(_h.WriteRequests.Single());
            Assert.That(body["DeliveredAt__c"].GetString(), Is.EqualTo("2026-02-03T04:05:06.789Z"));
            Assert.That(body["DeliveryTime__c"].GetString(), Is.EqualTo("08:09:10.500Z"));
            var row = _h.Mock.GetRow("Delivery__c", result.DestinationId)!;
            Assert.That(row["DeliveryTime__c"], Is.EqualTo(new TimeOnly(8, 9, 10, 500)));
        }

        [Test]
        public async Task 作成の失敗は本文のエラーで()
        {
            //制限つきの選択リストに無い値
            var result = await AddAsync("Opportunity", e =>
            {
                e.Fields["Name"] = new TextFieldData { Value = "x" };
                e.Fields["StageName"] = new TextFieldData { Value = "NoSuchStage" };
                e.Fields["CloseDate"] = new DateFieldData { Value = new DateOnly(2026, 12, 31) };
            });
            var error = FindSalesforceException(result.Exception);
            Assert.That(error, Is.Not.Null, result.ExceptionMessage);
            Assert.That(error!.ErrorCode, Is.EqualTo("INVALID_OR_NULL_FOR_RESTRICTED_PICKLIST"));
            Assert.That(error.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
        }

        [Test]
        public async Task 作成の後に応答が失われたら結果不明で送り直さない()
        {
            var before = _h.Rows("Account").Count;
            _h.Mock.DisconnectAfterWrite(method: "POST");
            var result = await AddAsync("Account", e => e.Fields["Name"] = new TextFieldData { Value = "結果不明" });
            Assert.That(FindSalesforceException(result.Exception)?.Kind, Is.EqualTo(SalesforceErrorKind.WriteResultUnknown), result.ExceptionMessage);
            Assert.That(_h.WriteRequests, Has.Count.EqualTo(1));
            Assert.That(_h.Rows("Account"), Has.Count.EqualTo(before + 1));
        }

        // ---------------------------------------------------------------- 更新・削除

        [Test]
        public async Task 更新()
        {
            var id = _h.Mock.GetId("o3");
            var result = await UpdateAsync("Opportunity", id, e =>
            {
                e.Fields["Amount"] = new NumberFieldData { Value = 777m };
                //長さ 0 の文字は null で送る
                e.Fields["Name"] = new TextFieldData { Value = "改名" };
                e.Fields["Account"] = new LinkFieldData { Value = null };
            });
            AssertSucceeded(result);
            var patch = _h.WriteRequests.Single();
            Assert.That(patch.Method, Is.EqualTo("PATCH"));
            Assert.That(patch.Path, Does.EndWith("/sobjects/Opportunity/" + id));
            Assert.That(Body(patch)["AccountId"].ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(patch.IfUnmodifiedSince, Is.Null);
            var row = _h.Mock.GetRow("Opportunity", id)!;
            Assert.That(row["Amount"], Is.EqualTo(777m));
            Assert.That(row["Name"], Is.EqualTo("改名"));
            Assert.That(row["AccountId"], Is.Null);
        }

        [Test]
        public async Task 空の文字とチェックボックスの空の更新()
        {
            var id = _h.Mock.GetId("d1");
            var result = await UpdateAsync("Delivery", id, e =>
            {
                e.Fields["Code"] = new TextFieldData { Value = "" };
                e.Fields["IsUrgent"] = new BooleanFieldData { Value = null };
            });
            AssertSucceeded(result);
            var body = Body(_h.WriteRequests.Single());
            Assert.That(body["DeliveryCode__c"].ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(body["IsUrgent__c"].ValueKind, Is.EqualTo(JsonValueKind.False));
            var row = _h.Mock.GetRow("Delivery__c", id)!;
            Assert.That(row["DeliveryCode__c"], Is.Null);
            Assert.That(row["IsUrgent__c"], Is.EqualTo(false));
        }

        [Test]
        public async Task 更新できない列の更新は送らずにエラー()
        {
            var id = _h.Mock.GetId("o3");
            var result = await UpdateAsync("Opportunity", id, e => e.Fields["AmountWithTax"] = new NumberFieldData { Value = 1m });
            var error = FindSalesforceException(result.Exception);
            Assert.That(error?.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest), result.ExceptionMessage);
            Assert.That(error!.Message, Does.Contain("AmountWithTax__c"));
            Assert.That(_h.WriteRequests, Is.Empty);
        }

        //本体は一覧の行の更新にも親への結び付きの値 (主従の親の参照 = 作成でしか書けない) を入れて送る
        [TestCase(false)]
        [TestCase(true)]
        public async Task 作成でしか書けない列は今の値と同じなら送らずに更新できる(bool shortId)
        {
            var o3 = _h.Mock.GetId("o3");
            var line = _h.Mock.GetRows("OpportunityLineItem").Single(e => (string?)e["Name"] == "ハンディ端末");
            var id = (string)line["Id"]!;
            var result = await UpdateAsync("LineItem", id, e =>
            {
                e.Fields["Opportunity"] = new LinkFieldData { Value = shortId ? o3[..15] : o3 };
                e.Fields["Quantity"] = new NumberFieldData { Value = 60m };
            });
            AssertSucceeded(result);
            var body = Body(_h.WriteRequests.Single());
            Assert.That(body.ContainsKey("OpportunityId"), Is.False);
            Assert.That(body["Quantity"].GetDecimal(), Is.EqualTo(60m));
            Assert.That(_h.Mock.GetRow("OpportunityLineItem", id)!["Quantity"], Is.EqualTo(60m));
        }

        [Test]
        public async Task 作成でしか書けない列を違う値に変える更新は送らずにエラー()
        {
            var line = _h.Mock.GetRows("OpportunityLineItem").Single(e => (string?)e["Name"] == "ハンディ端末");
            var id = (string)line["Id"]!;
            var result = await UpdateAsync("LineItem", id, e =>
            {
                e.Fields["Opportunity"] = new LinkFieldData { Value = _h.Mock.GetId("o1") };
                e.Fields["Quantity"] = new NumberFieldData { Value = 60m };
            });
            var error = FindSalesforceException(result.Exception);
            Assert.That(error?.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest), result.ExceptionMessage);
            Assert.That(error!.Message, Does.Contain("OpportunityId"));
            Assert.That(_h.WriteRequests, Is.Empty);
            Assert.That(_h.Mock.GetRow("OpportunityLineItem", id)!["Quantity"], Is.EqualTo(50m));
        }

        [Test]
        public async Task 無い行の更新は失敗()
        {
            var id = _h.Mock.GetId("o3");
            _h.Mock.DeleteRow("Opportunity", id);
            var result = await UpdateAsync("Opportunity", id, e => e.Fields["Amount"] = new NumberFieldData { Value = 1m });
            //Salesforce が 404 を返し、本体が「更新できなかった」にする (Salesforce のエラーとしては出ない)
            Assert.That(result.ExceptionMessage, Is.EqualTo(CoreMessage("UpdateFailed")));
            Assert.That(FindSalesforceException(result.Exception), Is.Null);
            Assert.That(_h.WriteRequests.Single().Method, Is.EqualTo("PATCH"));
        }

        [Test]
        public async Task 更新と削除の_404_以外の_ENTITY_IS_DELETED_は_Salesforce_のエラーで失敗()
        {
            //行が無い (404) のではない ENTITY_IS_DELETED (参照先が削除済みなど) を「行が無い」として握らない
            var id = _h.Mock.GetId("o3");
            _h.Mock.FailNext(400, method: "PATCH", errorCode: "ENTITY_IS_DELETED", message: "the related record is deleted");
            var update = await UpdateAsync("Opportunity", id, e => e.Fields["Amount"] = new NumberFieldData { Value = 1m });
            var error = FindSalesforceException(update.Exception);
            Assert.That(error, Is.Not.Null, update.ExceptionMessage);
            Assert.That(error!.ErrorCode, Is.EqualTo("ENTITY_IS_DELETED"));
            Assert.That(error.Message, Does.Contain("the related record is deleted"));
            Assert.That(_h.Mock.GetRow("Opportunity", id)!["Amount"], Is.EqualTo(5500000.5m));

            var deliveryId = _h.Mock.GetId("d3");
            _h.Mock.FailNext(400, method: "DELETE", errorCode: "ENTITY_IS_DELETED", message: "the related record is deleted");
            var delete = await DeleteAsync("Delivery", deliveryId);
            error = FindSalesforceException(delete.Exception);
            Assert.That(error, Is.Not.Null, delete.ExceptionMessage);
            Assert.That(error!.ErrorCode, Is.EqualTo("ENTITY_IS_DELETED"));
            Assert.That(error.Message, Does.Contain("the related record is deleted"));
            Assert.That(_h.Mock.GetRow("Delivery__c", deliveryId), Is.Not.Null);
        }

        [Test]
        public async Task 削除と無い行の削除()
        {
            var id = _h.Mock.GetId("d3");
            AssertSucceeded(await DeleteAsync("Delivery", id));
            Assert.That(_h.Mock.GetRow("Delivery__c", id), Is.Null);
            Assert.That(_h.WriteRequests.Single().Method, Is.EqualTo("DELETE"));
            //もう無い行の削除は成功扱い
            AssertSucceeded(await DeleteAsync("Delivery", id));
        }

        [Test]
        public async Task 使用中の行の更新は_ServiceUnavailable_で再試行しない()
        {
            var id = _h.Mock.GetId("o3");
            _h.Mock.LockRow("Opportunity", id);
            var result = await UpdateAsync("Opportunity", id, e => e.Fields["Amount"] = new NumberFieldData { Value = 1m });
            Assert.That(FindSalesforceException(result.Exception)?.Kind, Is.EqualTo(SalesforceErrorKind.ServiceUnavailable), result.ExceptionMessage);
            Assert.That(FindSalesforceException(result.Exception)!.ErrorCode, Is.EqualTo("UNABLE_TO_LOCK_ROW"));
            Assert.That(_h.WriteRequests, Has.Count.EqualTo(1));
        }

        // ---------------------------------------------------------------- 楽観ロック

        async Task<OptimisticLockingFieldData> ReadVersionAsync(string module, string id)
            => Field<OptimisticLockingFieldData>((await DetailAsync(module, id))!, SystemFieldNames.OptimisticLocking)!;

        [Test]
        public async Task 版つきの更新は先に照会して_If_Unmodified_Since_を付ける()
        {
            var id = _h.Mock.GetId("o3");
            var version = await ReadVersionAsync("OpportunityLocked", id);
            _h.Mock.ClearRequests();
            var result = await UpdateAsync("OpportunityLocked", id, e =>
            {
                e.Fields["Amount"] = new NumberFieldData { Value = 42m };
                e.Fields[SystemFieldNames.OptimisticLocking] = version;
            });
            AssertSucceeded(result);
            //先に今の版を読む (LastModifiedDate と SystemModstamp の両方)
            Assert.That(_h.Queries.Single(), Does.StartWith("SELECT Id, ").And.Contain("LastModifiedDate").And.Contain("SystemModstamp").And.Contain($"WHERE Id = '{id}'"));
            var patch = _h.WriteRequests.Single();
            Assert.That(patch.IfUnmodifiedSince, Does.EndWith(" GMT"));
            //版の列は送らない
            Assert.That(Body(patch).Keys, Is.EquivalentTo(new[] { "Amount" }));
            Assert.That(_h.Mock.GetRow("Opportunity", id)!["Amount"], Is.EqualTo(42m));
        }

        [Test]
        public async Task 版が違えば書かない()
        {
            var id = _h.Mock.GetId("o3");
            var version = await ReadVersionAsync("OpportunityLocked", id);
            //ほかの人が更新した (版が進む)
            _h.Mock.SetValues("Opportunity", id, new Dictionary<string, object?> { ["LastModifiedDate"] = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc), ["SystemModstamp"] = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc) });
            _h.Mock.ClearRequests();
            var result = await UpdateAsync("OpportunityLocked", id, e =>
            {
                e.Fields["Amount"] = new NumberFieldData { Value = 42m };
                e.Fields[SystemFieldNames.OptimisticLocking] = version;
            });
            //先の照会で版の違いが分かる (楽観ロックの衝突)。書き込みは送らない
            Assert.That(result.ExceptionMessage, Is.EqualTo(CoreMessage("OptimisticLockConflict")));
            Assert.That(_h.WriteRequests, Is.Empty);
            Assert.That(_h.Mock.GetRow("Opportunity", id)!["Amount"], Is.EqualTo(5500000.5m));
        }

        //LastModifiedDate と SystemModstamp が違う行 (システムだけが更新した・値を直接入れた行)。If-Unmodified-Since には遅いほうを入れるので、
        //Salesforce がどちらの列と比べても (モックの切り替え PreconditionUsesSystemModstamp)、読んだ後に更新されていない行は書ける
        [TestCase("OpportunityLocked", 1)]
        [TestCase("OpportunityLocked", -1)]
        [TestCase("OpportunityModstamp", 1)]
        [TestCase("OpportunityModstamp", -1)]
        public async Task If_Unmodified_Since_は最終更新日時とシステムの更新日時の遅いほう(string module, int modstampOffsetHours)
        {
            var id = _h.Mock.GetId("o3");
            var modified = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);
            var modstamp = modified.AddHours(modstampOffsetHours);
            _h.Mock.SetValues("Opportunity", id, new Dictionary<string, object?> { ["LastModifiedDate"] = modified, ["SystemModstamp"] = modstamp });
            var version = await ReadVersionAsync(module, id);
            _h.Mock.ClearRequests();
            var result = await UpdateAsync(module, id, e =>
            {
                e.Fields["Name"] = new TextFieldData { Value = "遅いほうで送る" };
                e.Fields[SystemFieldNames.OptimisticLocking] = version;
            });
            AssertSucceeded(result);
            var later = modstampOffsetHours < 0 ? modified : modstamp;
            Assert.That(_h.WriteRequests.Single().IfUnmodifiedSince, Is.EqualTo(later.ToString("r", System.Globalization.CultureInfo.InvariantCulture)));
            Assert.That(_h.Mock.GetRow("Opportunity", id)!["Name"], Is.EqualTo("遅いほうで送る"));
        }

        //照会 (今の版の確認) の後・書き込みの前にほかの人が更新した行: 書き込みの If-Unmodified-Since をモックが本当に比べて 412 にする (障害の注入ではない)。
        //Salesforce が LastModifiedDate と比べても SystemModstamp と比べても (モックの切り替え) 同じ
        [TestCase("OpportunityLocked")]
        [TestCase("OpportunityModstamp")]
        public async Task 読んだ後にほかの人が更新した行だけ書けない(string module)
        {
            var id = _h.Mock.GetId("o3");
            var untouchedId = _h.Mock.GetId("o6");
            var version = await ReadVersionAsync(module, id);
            var untouchedVersion = await ReadVersionAsync(module, untouchedId);
            var patched = 0;
            _beforeSend = request =>
            {
                if (request.Method != HttpMethod.Patch || !request.RequestUri!.AbsolutePath.EndsWith("/" + id, StringComparison.Ordinal)) return;
                //ほかの人の更新 (両方の日時が進む)
                patched++;
                var now = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
                _h.Mock.SetValues("Opportunity", id, new Dictionary<string, object?> { ["Amount"] = 1m, ["LastModifiedDate"] = now, ["SystemModstamp"] = now });
            };
            _h.Mock.ClearRequests();

            var result = await UpdateAsync(module, id, e =>
            {
                e.Fields["Name"] = new TextFieldData { Value = "競合" };
                e.Fields[SystemFieldNames.OptimisticLocking] = version;
            });
            Assert.That(result.ExceptionMessage, Is.EqualTo(CoreMessage("OptimisticLockConflict")));
            Assert.That(patched, Is.EqualTo(1));
            Assert.That(_h.WriteRequests.Single().IfUnmodifiedSince, Is.Not.Null);
            var row = _h.Mock.GetRow("Opportunity", id)!;
            Assert.That(row["Name"], Is.EqualTo("ロジスティクス 倉庫管理"));
            Assert.That(row["Amount"], Is.EqualTo(1m));

            //更新されていない行は書ける
            var untouched = await UpdateAsync(module, untouchedId, e =>
            {
                e.Fields["Name"] = new TextFieldData { Value = "競合なし" };
                e.Fields[SystemFieldNames.OptimisticLocking] = untouchedVersion;
            });
            AssertSucceeded(untouched);
            Assert.That(_h.Mock.GetRow("Opportunity", untouchedId)!["Name"], Is.EqualTo("競合なし"));
        }

        [Test]
        public async Task 照会と書き込みの間に更新されたら_412_で書かない()
        {
            var id = _h.Mock.GetId("o3");
            var version = await ReadVersionAsync("OpportunityModstamp", id);
            //照会の後・PATCH の前に更新される: PATCH が 412 (モックの前提条件) になる
            _h.Mock.FailNext(412, method: "PATCH", errorCode: "PRECONDITION_FAILED", message: "The requested entity has been modified.");
            var result = await UpdateAsync("OpportunityModstamp", id, e =>
            {
                e.Fields["Name"] = new TextFieldData { Value = "競合" };
                e.Fields[SystemFieldNames.OptimisticLocking] = version;
            });
            Assert.That(result.ExceptionMessage, Is.EqualTo(CoreMessage("OptimisticLockConflict")));
            Assert.That(_h.WriteRequests.Single().IfUnmodifiedSince, Is.Not.Null);
            Assert.That(_h.Mock.GetRow("Opportunity", id)!["Name"], Is.EqualTo("ロジスティクス 倉庫管理"));
        }

        [Test]
        public async Task 版つきの削除()
        {
            var id = _h.Mock.GetId("o6");
            var version = await ReadVersionAsync("OpportunityLocked", id);
            AssertSucceeded(await DeleteAsync("OpportunityLocked", id, version));
            Assert.That(_h.Mock.GetRow("Opportunity", id), Is.Null);
        }

        // ---------------------------------------------------------------- 失敗したときに戻せなかった行

        [Test]
        public async Task 途中で失敗したら書いた行が結果に載る()
        {
            var accounts = _h.Rows("Account").Count;
            var results = await SubmitAsync(
                AddData("Account", e => e.Fields["Name"] = new TextFieldData { Value = "先に作る取引先" }),
                AddData("Opportunity", e =>
                {
                    e.Fields["Name"] = new TextFieldData { Value = "失敗する商談" };
                    e.Fields["StageName"] = new TextFieldData { Value = "NoSuchStage" };
                    e.Fields["CloseDate"] = new DateFieldData { Value = new DateOnly(2026, 12, 31) };
                }));
            //保存全体が失敗 (どの結果にも失敗が載る)
            Assert.That(results, Has.All.Matches<ModuleSubmitResult>(e => !string.IsNullOrEmpty(e.ExceptionMessage)));
            //Salesforce への書き込みはトランザクションに入らない (作った取引先は残る)
            Assert.That(_h.Rows("Account"), Has.Count.EqualTo(accounts + 1));
            var created = _h.Rows("Account").Last()["Id"];
            Assert.That(results.SelectMany(e => e.UnrevertedRecords).Select(e => (e.ModuleName, (object?)e.Id, e.Kind)).Distinct(), Is.EqualTo(new[] { ("Account", created, ChangedRecordKind.Add) }));
        }
    }
}
