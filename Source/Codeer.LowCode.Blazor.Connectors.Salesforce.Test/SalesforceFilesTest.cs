using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Net;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>
    /// ファイル (Salesforce Files) の疑似の列 Files: 値の読み解きと断り・表の定義・コネクターが送る要求の形と順。
    /// 偽の HTTP 相手に SalesforceConnector を直接呼ぶ。本体の ModuleDataIO とモックを通す経路は MockFilesTest。
    /// </summary>
    public class SalesforceFilesTest
    {
        const string RecordId = "001000000000001AAA";
        const string Link1 = "06A000000000001EAA";
        const string Link2 = "06A000000000002EAA";
        const string Hello = "aGVsbG8=";

        //Account だけファイルを付けられるメタ情報
        static readonly string Metadata = WithFiles(TestMetadata.Json, "Account");

        static string WithFiles(string json, string table)
        {
            var marker = $"\"Name\": \"{table}\", ";
            Assert.That(json, Does.Contain(marker));
            return json.Replace(marker, marker + "\"Files\": true, ");
        }

        FakeSalesforce _fake = null!;
        SalesforceConnector _connector = null!;

        [SetUp]
        public void SetUp()
        {
            _fake = new FakeSalesforce();
            _connector = new SalesforceConnector(TestConnections.Create(_fake), SalesforceMetadataFile.FromContent(Metadata));
        }

        [TearDown]
        public void TearDown() => _fake.Dispose();

        static bool IsLinkQuery(RecordedRequest e) => e.IsQuery && e.Soql!.Contains("FROM ContentDocumentLink", StringComparison.Ordinal);

        static ConnectorColumnRef Col(string name, int? joinId = null) => new() { Name = name, JoinId = joinId };

        static ConnectorColumnValue Value(string name, object? value) => new() { ColumnName = name, Value = value };

        static ConnectorInsertCommand Insert(params ConnectorColumnValue[] values)
            => new() { TableName = "Account", KeyColumnNames = { "Id" }, Values = values.ToList() };

        static ConnectorUpdateCommand Update(params ConnectorColumnValue[] values)
            => new() { TableName = "Account", Key = { Value("Id", RecordId) }, Values = values.ToList() };

        static JsonObject LinkRecord(string linkId, string owner, string? title, string? extension, long? size, string? versionId)
            => new()
            {
                ["Id"] = linkId,
                ["LinkedEntityId"] = owner,
                ["ContentDocument"] = new JsonObject { ["Title"] = title, ["FileExtension"] = extension, ["ContentSize"] = size, ["LatestPublishedVersionId"] = versionId },
            };

        void LinksAre(params string[] linkIds)
            => _fake.Override(IsLinkQuery, _ => FakeSalesforce.QueryResult(linkIds.Select(e => new JsonObject { ["Id"] = e })), times: 100);

        static SalesforceException AssertInvalid(AsyncTestDelegate action)
        {
            var e = Assert.ThrowsAsync<SalesforceException>(action)!;
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest), e.Message);
            return e;
        }

        // ---------------------------------------------------------------- 値の読み解き

        [TestCase(null)]
        [TestCase("")]
        [TestCase("  ")]
        [TestCase("[]")]
        [TestCase("""[{"LinkId":"06A000000000001EAA","VersionId":"068000000000001AAA","Name":"a.txt","Size":1}]""")]
        [TestCase("null")]
        [TestCase("123")]
        [TestCase("\"text\"")]
        [TestCase("{}")]
        [TestCase("""{"Add":[],"Remove":[]}""")]
        [TestCase("""{"Other":1}""")]
        public void 送らない値(string? value)
            => Assert.That(SalesforceFiles.ParseChanges("Account", value), Is.Null);

        [Test]
        public void DBNull_は送らない値()
            => Assert.That(SalesforceFiles.ParseChanges("Account", DBNull.Value), Is.Null);

        [TestCase("abc")]
        [TestCase("{")]
        [TestCase("""{"Add":{}}""")]
        [TestCase("""{"Add":"x"}""")]
        [TestCase("""{"Add":["x"]}""")]
        [TestCase("""{"Add":[null]}""")]
        [TestCase("""{"Add":[{"Base64":"aGVsbG8="}]}""")]
        [TestCase("""{"Add":[{"Name":"","Base64":"aGVsbG8="}]}""")]
        [TestCase("""{"Add":[{"Name":"  ","Base64":"aGVsbG8="}]}""")]
        [TestCase("""{"Add":[{"Name":1,"Base64":"aGVsbG8="}]}""")]
        [TestCase("""{"Add":[{"Name":"a.txt"}]}""")]
        [TestCase("""{"Add":[{"Name":"a.txt","Base64":""}]}""")]
        [TestCase("""{"Add":[{"Name":"a.txt","Base64":null}]}""")]
        [TestCase("""{"Add":[{"Name":"a.txt","Base64":"@@@@"}]}""")]
        [TestCase("""{"Add":[{"Name":"a.txt","Base64":"aGVsbG8"}]}""")]
        [TestCase("""{"Add":[{"Name":"a.txt","Base64":"aGVsbG8="},{"Name":"b.txt","Base64":"!"}]}""")]
        [TestCase("""{"Remove":"06A000000000001EAA"}""")]
        [TestCase("""{"Remove":["abc"]}""")]
        [TestCase("""{"Remove":[""]}""")]
        [TestCase("""{"Remove":[1]}""")]
        [TestCase("""{"Remove":[null]}""")]
        [TestCase("""{"Remove":["06A000000000001EAA' OR Id != '"]}""")]
        public void 形が不正な値は_InvalidRequest(string value)
        {
            var e = Assert.Throws<SalesforceException>(() => SalesforceFiles.ParseChanges("Account", value))!;
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
            Assert.That(e.Message, Does.Contain("'Files'").And.Contain("'Account'"));
        }

        [Test]
        public void 文字でない値は_InvalidRequest()
        {
            var e = Assert.Throws<SalesforceException>(() => SalesforceFiles.ParseChanges("Account", 123))!;
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
        }

        [Test]
        public void 足すファイルと外す関連付けを読む()
        {
            var changes = SalesforceFiles.ParseChanges("Account",
                $$"""{"Add":[{"Name":"メモ.txt","Base64":"{{Hello}}"},{"Name":"b","Base64":"AA=="}],"Remove":["{{Link1}}","06A000000000001","{{Link2}}"]}""")!;
            Assert.That(changes.Add, Is.EqualTo(new[] { new SalesforceFiles.NewFile("メモ.txt", Hello), new SalesforceFiles.NewFile("b", "AA==") }));
            //15 桁と 18 桁の同じ Id は 1 つ
            Assert.That(changes.Remove, Is.EqualTo(new[] { Link1, Link2 }));

            Assert.That(SalesforceFiles.ParseChanges("Account", $$"""{"Remove":["{{Link1}}"]}""")!.Add, Is.Empty);
            Assert.That(SalesforceFiles.ParseChanges("Account", $$"""{"Add":[{"Name":"a","Base64":"{{Hello}}"}]}""")!.Remove, Is.Empty);
        }

        [TestCase("note", "txt", "note.txt")]
        [TestCase("note.txt", "txt", "note.txt")]
        [TestCase("note.TXT", "txt", "note.TXT")]
        [TestCase("note.txt", "pdf", "note.txt.pdf")]
        [TestCase("note", null, "note")]
        [TestCase("note", "", "note")]
        [TestCase(null, "txt", ".txt")]
        [TestCase(null, null, "")]
        public void 名前は_Title_に拡張子が無ければ足す(string? title, string? extension, string expected)
            => Assert.That(SalesforceFiles.DisplayName(title, extension), Is.EqualTo(expected));

        [Test]
        public void 一覧は_Name_と_LinkId_の順の_JSON()
        {
            var text = SalesforceFiles.Format(new[]
            {
                new SalesforceFiles.Entry("06A000000000003EAA", "068000000000003AAA", "b.txt", 3),
                new SalesforceFiles.Entry("06A000000000002EAA", "068000000000002AAA", "a.txt", 2),
                new SalesforceFiles.Entry("06A000000000001EAA", "068000000000001AAA", "a.txt", 1),
                new SalesforceFiles.Entry("06A000000000004AAA", "068000000000004AAA", "日本語 \"x\".txt", 4),
            });
            Assert.That(text, Is.EqualTo(
                """[{"LinkId":"06A000000000001EAA","VersionId":"068000000000001AAA","Name":"a.txt","Size":1},""" +
                """{"LinkId":"06A000000000002EAA","VersionId":"068000000000002AAA","Name":"a.txt","Size":2},""" +
                """{"LinkId":"06A000000000003EAA","VersionId":"068000000000003AAA","Name":"b.txt","Size":3},""" +
                """{"LinkId":"06A000000000004AAA","VersionId":"068000000000004AAA","Name":"日本語 \"x\".txt","Size":4}]"""));
            Assert.That(SalesforceFiles.Format(Array.Empty<SalesforceFiles.Entry>()), Is.EqualTo("[]"));
            //読み戻せる
            Assert.That(SalesforceFiles.ParseEntries(text).Select(e => e.Name), Is.EqualTo(new[] { "a.txt", "a.txt", "b.txt", "日本語 \"x\".txt" }));
            Assert.That(SalesforceFiles.ParseEntries("""{"Add":[]}"""), Is.Empty);
            Assert.That(SalesforceFiles.ParseEntries("x"), Is.Empty);
            Assert.That(SalesforceFiles.ParseEntries(null), Is.Empty);
        }

        // ---------------------------------------------------------------- 表の定義

        [Test]
        public async Task ファイルを付けられる表にだけ文字の列_Files_がある()
        {
            var account = (await _connector.GetTableDefinitionAsync("Account"))!;
            var files = account.Columns.Single(e => e.Name == "Files");
            Assert.That(files.RawDbTypeName, Is.EqualTo("salesforce_files"));
            Assert.That(files.NetTypeFullName, Is.EqualTo(typeof(string).FullName));
            Assert.That(files.IsNullable, Is.True);
            //実の項目の後ろ
            Assert.That(account.Columns[^1], Is.SameAs(files));

            Assert.That((await _connector.GetTableDefinitionAsync("Contact"))!.Columns.Select(e => e.Name), Has.None.EqualTo("Files"));
            var all = await _connector.GetTableDefinitionsAsync();
            Assert.That(all.Where(t => t.Columns.Any(c => c.Name == "Files")).Select(t => t.Name), Is.EqualTo(new[] { "Account" }));
        }

        [Test]
        public async Task 同じ名前の実の項目がある表には足さない()
        {
            //Contact に実の項目 Files (大文字小文字だけ違う名前も)
            foreach (var name in new[] { "Files", "files" })
            {
                var json = WithFiles(TestMetadata.Json, "Contact").Replace(
                    """{"Name": "LastName", "Type": "string",""",
                    $$"""{"Name": "{{name}}", "Type": "string", "Nillable": true, "Createable": true, "Updateable": true, "Filterable": true}, {"Name": "LastName", "Type": "string",""");
                using var fake = new FakeSalesforce();
                var connector = new SalesforceConnector(TestConnections.Create(fake), SalesforceMetadataFile.FromContent(json));
                var contact = (await connector.GetTableDefinitionAsync("Contact"))!;
                var column = contact.Columns.Single(e => string.Equals(e.Name, "Files", StringComparison.OrdinalIgnoreCase));
                Assert.That(column.RawDbTypeName, Is.EqualTo("salesforce_string"));

                //実の項目として読む・条件にも使える (ファイルの照会はしない)
                fake.Rows.Add(new JsonObject { ["Id"] = "003000000000001AAA", [name] = "x" });
                var result = await connector.SelectAsync(new ConnectorSelectQuery
                {
                    Source = new() { TableName = "Contact", Where = new ConnectorCompareCondition { Column = Col(name), Comparison = ConnectorComparison.Equal, Value = "x" } },
                    Columns = { Col("Id"), Col(name) },
                });
                Assert.That(result.Rows.Single(), Is.EqualTo(new object?[] { "003000000000001AAA", "x" }));
                Assert.That(fake.Queries.Select(e => e.Soql), Is.EqualTo(new[] { $"SELECT Id, {name} FROM Contact WHERE {name} = 'x'" }));
            }
        }

        // ---------------------------------------------------------------- 読む

        [Test]
        public async Task Files_を読む列に入れると行の_Id_でまとめて_1_回照会する()
        {
            const string other = "001000000000002AAA";
            const string none = "001000000000003AAA";
            _fake.Rows.Add(new JsonObject { ["Id"] = RecordId, ["Name"] = "A" });
            _fake.Rows.Add(new JsonObject { ["Id"] = other, ["Name"] = "B" });
            _fake.Rows.Add(new JsonObject { ["Id"] = none, ["Name"] = "C" });
            _fake.Override(IsLinkQuery, _ => FakeSalesforce.QueryResult(new[]
            {
                LinkRecord(Link2, RecordId, "b", "txt", 20, "068000000000002AAA"),
                //15 桁の Id で返っても同じ行
                LinkRecord(Link1, RecordId[..15], "a.pdf", "pdf", 10, "068000000000001AAA"),
                LinkRecord("06A000000000003EAA", other, "c", null, 30, "068000000000003AAA"),
            }));

            var result = await _connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new() { TableName = "Account" },
                Columns = { Col("Name"), Col("Files"), Col("Id"), Col("Files") },
                OrderBy = { new ConnectorColumnOrder { Column = Col("Name") } },
                Limit = 10,
                IncludeTotalCount = true,
            });

            var queries = _fake.Queries.Select(e => e.Soql!).ToList();
            //主表の照会に Files は入らない
            Assert.That(queries.Where(e => !e.Contains("ContentDocumentLink")), Has.All.Not.Contain("Files"));
            Assert.That(queries.Where(e => e.Contains("ContentDocumentLink")), Is.EqualTo(new[]
            {
                "SELECT Id, LinkedEntityId, ContentDocument.Title, ContentDocument.FileExtension, ContentDocument.ContentSize, ContentDocument.LatestPublishedVersionId " +
                $"FROM ContentDocumentLink WHERE LinkedEntityId IN ('{RecordId}', '{other}', '{none}')",
            }));

            var a = """[{"LinkId":"06A000000000001EAA","VersionId":"068000000000001AAA","Name":"a.pdf","Size":10},{"LinkId":"06A000000000002EAA","VersionId":"068000000000002AAA","Name":"b.txt","Size":20}]""";
            var b = """[{"LinkId":"06A000000000003EAA","VersionId":"068000000000003AAA","Name":"c","Size":30}]""";
            Assert.That(result.Rows, Has.Count.EqualTo(3));
            Assert.That(result.Rows[0], Is.EqualTo(new object?[] { "A", a, RecordId, a }));
            Assert.That(result.Rows[1], Is.EqualTo(new object?[] { "B", b, other, b }));
            Assert.That(result.Rows[2], Is.EqualTo(new object?[] { "C", "[]", none, "[]" }));
            Assert.That(result.TotalCount, Is.EqualTo(3));
        }

        [Test]
        public async Task Files_だけを読んでも行ごとの一覧になる()
        {
            _fake.Rows.Add(new JsonObject { ["Id"] = RecordId });
            _fake.Override(IsLinkQuery, _ => FakeSalesforce.QueryResult(new[] { LinkRecord(Link1, RecordId, "a", "txt", 1, "068000000000001AAA") }));
            var result = await _connector.SelectAsync(new ConnectorSelectQuery { Source = new() { TableName = "Account" }, Columns = { Col("Files") } });
            Assert.That(result.Rows.Single(), Is.EqualTo(new object?[] { """[{"LinkId":"06A000000000001EAA","VersionId":"068000000000001AAA","Name":"a.txt","Size":1}]""" }));
        }

        [Test]
        public async Task 親の文書を読めない関連付けは名前なしで出す()
        {
            _fake.Rows.Add(new JsonObject { ["Id"] = RecordId });
            _fake.Override(IsLinkQuery, _ => FakeSalesforce.QueryResult(new[]
            {
                new JsonObject { ["Id"] = Link1, ["LinkedEntityId"] = RecordId, ["ContentDocument"] = null },
                new JsonObject { ["Id"] = Link2, ["LinkedEntityId"] = RecordId },
            }));
            var result = await _connector.SelectAsync(new ConnectorSelectQuery { Source = new() { TableName = "Account" }, Columns = { Col("Files") } });
            Assert.That(result.Rows.Single()[0], Is.EqualTo(
                """[{"LinkId":"06A000000000001EAA","VersionId":"","Name":"","Size":0},{"LinkId":"06A000000000002EAA","VersionId":"","Name":"","Size":0}]"""));
        }

        [Test]
        public async Task 行が無い_Files_を読まないときはファイルを照会しない()
        {
            var empty = await _connector.SelectAsync(new ConnectorSelectQuery { Source = new() { TableName = "Account" }, Columns = { Col("Id"), Col("Files") } });
            Assert.That(empty.Rows, Is.Empty);

            _fake.Rows.Add(new JsonObject { ["Id"] = RecordId, ["Name"] = "A" });
            await _connector.SelectAsync(new ConnectorSelectQuery { Source = new() { TableName = "Account" }, Columns = { Col("Id"), Col("Name") } });
            Assert.That(_fake.Queries.Where(IsLinkQuery), Is.Empty);
        }

        [Test]
        public void Files_を条件_並び_集計_結合に使うと断る()
        {
            var number = 0;
            void AssertNotSupported(AsyncTestDelegate action)
            {
                number++;
                SalesforceException? e = null;
                Assert.That(async () => { try { await action(); } catch (SalesforceException x) { e = x; } }, Throws.Nothing);
                Assert.That(e, Is.Not.Null, $"case {number}");
                Assert.That(e!.Kind, Is.EqualTo(SalesforceErrorKind.NotSupported), $"case {number}");
                Assert.That(e.Message, Does.Contain("'Files'").And.Contain("'Account'"), $"case {number}");
            }
            ConnectorSelectQuery Select(Action<ConnectorSelectQuery> edit)
            {
                var query = new ConnectorSelectQuery { Source = new() { TableName = "Account" }, Columns = { Col("Id") } };
                edit(query);
                return query;
            }

            AssertNotSupported(() => _connector.SelectAsync(Select(q => q.Source.Where = new ConnectorCompareCondition { Column = Col("Files"), Comparison = ConnectorComparison.Equal, Value = "[]" })));
            AssertNotSupported(() => _connector.SelectAsync(Select(q => q.Source.Where = new ConnectorIsNullCondition { Column = Col("Files") })));
            AssertNotSupported(() => _connector.SelectAsync(Select(q => q.Source.Where = new ConnectorContainsCondition { Column = Col("Files"), Text = "a" })));
            AssertNotSupported(() => _connector.SelectAsync(Select(q => q.OrderBy.Add(new ConnectorColumnOrder { Column = Col("Files") }))));
            //読む列に入れても、並び・条件に使えば断る
            AssertNotSupported(() => _connector.SelectAsync(Select(q =>
            {
                q.Columns.Add(Col("Files"));
                q.OrderBy.Add(new ConnectorColumnOrder { Column = Col("Files") });
            })));
            AssertNotSupported(() => _connector.AggregateAsync(new ConnectorAggregateQuery { Source = new() { TableName = "Account" }, Groups = { new ConnectorAggregateGroup { Column = Col("Files") } } }));
            AssertNotSupported(() => _connector.AggregateAsync(new ConnectorAggregateQuery
            {
                Source = new() { TableName = "Account" },
                Measures = { new ConnectorAggregateMeasure { Function = AggregateFunction.Max, Column = Col("Files") } },
            }));
            //結合の先の列・結合の元の列・結合先の表の読む列
            AssertNotSupported(() => _connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new() { TableName = "Contact", Joins = { new ConnectorJoin { JoinId = 1, TableName = "Account", FromColumn = Col("LastName"), ToColumnName = "Files" } } },
                Columns = { Col("Id") },
            }));
            AssertNotSupported(() => _connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new() { TableName = "Account", Joins = { new ConnectorJoin { JoinId = 1, TableName = "Contact", FromColumn = Col("Files"), ToColumnName = "LastName" } } },
                Columns = { Col("Id") },
            }));
            AssertNotSupported(() => _connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new() { TableName = "Contact", Joins = { new ConnectorJoin { JoinId = 1, TableName = "Account", FromColumn = Col("AccountId"), ToColumnName = "Id" } } },
                Columns = { Col("Id"), Col("Files", 1) },
            }));
            //更新の条件・版
            AssertNotSupported(async () =>
            {
                var command = Update(Value("Name", "x"));
                command.Where = new ConnectorIsNullCondition { Column = Col("Files") };
                await _connector.UpdateAsync(command);
            });
            Assert.That(_fake.DataRequests, Is.Empty);
        }

        // ---------------------------------------------------------------- 作成

        [Test]
        public async Task 作成は行を作った後にファイルを足す()
        {
            var result = await _connector.InsertAsync(Insert(
                Value("Files", $$"""{"Add":[{"Name":"note.txt","Base64":"{{Hello}}"},{"Name":"README","Base64":"AA=="},{"Name":".env","Base64":"AA=="},{"Name":"a.b.TXT","Base64":"AA=="}]}"""),
                Value("Name", "New")));

            Assert.That(result.KeyValues, Is.EqualTo(new object[] { RecordId }));
            var writes = _fake.WriteRequests;
            Assert.That(writes.Select(e => $"{e.Method} {e.Path}"), Is.EqualTo(new[]
            {
                "POST " + FakeSalesforce.DataPath + "/sobjects/Account",
                "POST " + FakeSalesforce.DataPath + "/sobjects/ContentVersion",
                "POST " + FakeSalesforce.DataPath + "/sobjects/ContentVersion",
                "POST " + FakeSalesforce.DataPath + "/sobjects/ContentVersion",
                "POST " + FakeSalesforce.DataPath + "/sobjects/ContentVersion",
            }));
            //行の本文に Files は入らない
            Assert.That(writes[0].Body, Is.EqualTo("""{"Name":"New"}"""));
            Assert.That(writes[1].Header("Content-Type"), Does.StartWith("application/json"));
            //Title は名前から拡張子を除いたもの・PathOnClient は名前のまま・付ける先は作った行
            Assert.That(writes[1].Body, Is.EqualTo($$"""{"Title":"note","PathOnClient":"note.txt","VersionData":"{{Hello}}","FirstPublishLocationId":"{{RecordId}}"}"""));
            Assert.That(writes[2].Json!["Title"]!.GetValue<string>(), Is.EqualTo("README"));
            Assert.That(writes[3].Json!["Title"]!.GetValue<string>(), Is.EqualTo(".env"));
            Assert.That(writes[4].Json!["Title"]!.GetValue<string>(), Is.EqualTo("a.b"));
            Assert.That(writes[4].Json!["PathOnClient"]!.GetValue<string>(), Is.EqualTo("a.b.TXT"));
            //作成では照会しない
            Assert.That(_fake.Queries, Is.Empty);
        }

        [TestCase("[]")]
        [TestCase(null)]
        [TestCase("")]
        [TestCase("""[{"LinkId":"06A000000000001EAA","VersionId":"068000000000001AAA","Name":"a.txt","Size":1}]""")]
        [TestCase("""{"Add":[],"Remove":[]}""")]
        public async Task 送らない値の作成と更新は行だけを書く(string? value)
        {
            await _connector.InsertAsync(Insert(Value("Name", "New"), Value("Files", value)));
            Assert.That(_fake.WriteRequests.Select(e => e.Body), Is.EqualTo(new[] { """{"Name":"New"}""" }));

            var updated = await _connector.UpdateAsync(Update(Value("Name", "Changed"), Value("Files", value)));
            Assert.That(updated.IsUpdated, Is.True);
            Assert.That(_fake.WriteRequests.Skip(1).Select(e => $"{e.Method} {e.Body}"), Is.EqualTo(new[] { """PATCH {"Name":"Changed"}""" }));
            Assert.That(_fake.Queries, Is.Empty);
        }

        [Test]
        public void 作成で外す関連付けを送ると何も送らずに断る()
        {
            var e = AssertInvalid(() => _connector.InsertAsync(Insert(Value("Name", "New"), Value("Files", $$"""{"Add":[{"Name":"a.txt","Base64":"{{Hello}}"}],"Remove":["{{Link1}}"]}"""))));
            Assert.That(e.Message, Does.Contain("Remove"));
            Assert.That(_fake.DataRequests, Is.Empty);
        }

        [Test]
        public void 形が不正な値は作成も更新も何も送らずに断る()
        {
            const string bad = """{"Add":[{"Name":"a.txt","Base64":"@@@@"}]}""";
            AssertInvalid(() => _connector.InsertAsync(Insert(Value("Name", "New"), Value("Files", bad))));
            AssertInvalid(() => _connector.UpdateAsync(Update(Value("Name", "Changed"), Value("Files", bad))));
            AssertInvalid(() => _connector.UpdateAsync(Update(Value("Files", bad), Value("Name", "Changed"))));
            Assert.That(_fake.DataRequests, Is.Empty);
        }

        [Test]
        public void 作成の後のファイルの失敗は例外で行は作られている()
        {
            _fake.Override(e => e.Path.EndsWith("/sobjects/ContentVersion"), _ => FakeSalesforce.Error(HttpStatusCode.BadRequest, "STORAGE_LIMIT_EXCEEDED", "storage limit exceeded"));
            var e = Assert.ThrowsAsync<SalesforceException>(() => _connector.InsertAsync(Insert(Value("Name", "New"), Value("Files", $$"""{"Add":[{"Name":"a.txt","Base64":"{{Hello}}"}]}"""))))!;
            Assert.That(e.Message, Does.Contain(RecordId).And.Contain("was saved").And.Contain("storage limit exceeded").And.Contain("InvalidRequest"));
            //行は作られているので「やり直す」種類にしない (元の種類は文言と InnerException)
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.WriteResultUnknown));
            Assert.That((e.InnerException as SalesforceException)?.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
            Assert.That(e.ErrorCode, Is.EqualTo("STORAGE_LIMIT_EXCEEDED"));
            Assert.That(e.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(_fake.WriteRequests.Select(e => e.Path), Is.EqualTo(new[] { FakeSalesforce.DataPath + "/sobjects/Account", FakeSalesforce.DataPath + "/sobjects/ContentVersion" }));
        }

        // ---------------------------------------------------------------- 更新

        [Test]
        public async Task 更新は行を書いた後に外してから足す()
        {
            LinksAre(Link1, Link2, "06A000000000009EAA");
            var result = await _connector.UpdateAsync(Update(
                Value("Files", $$"""{"Add":[{"Name":"new.txt","Base64":"{{Hello}}"}],"Remove":["{{Link2}}","{{Link1[..15]}}"]}"""),
                Value("Name", "Changed")));

            Assert.That(result.IsUpdated, Is.True);
            var requests = _fake.DataRequests;
            Assert.That(requests.Select(e => e.IsQuery ? "QUERY " + e.Soql : $"{e.Method} {e.Path}"), Is.EqualTo(new[]
            {
                "PATCH " + FakeSalesforce.DataPath + "/sobjects/Account/" + RecordId,
                //外す関連付けがこの行のものかを確かめる
                $"QUERY SELECT Id FROM ContentDocumentLink WHERE LinkedEntityId = '{RecordId}'",
                "DELETE " + FakeSalesforce.DataPath + "/sobjects/ContentDocumentLink/" + Link2,
                "DELETE " + FakeSalesforce.DataPath + "/sobjects/ContentDocumentLink/" + Link1[..15],
                "POST " + FakeSalesforce.DataPath + "/sobjects/ContentVersion",
            }));
            Assert.That(requests[0].Body, Is.EqualTo("""{"Name":"Changed"}"""));
            Assert.That(requests[4].Body, Is.EqualTo($$"""{"Title":"new","PathOnClient":"new.txt","VersionData":"{{Hello}}","FirstPublishLocationId":"{{RecordId}}"}"""));
        }

        [Test]
        public async Task 足すだけの更新は関連付けを照会しない()
        {
            var result = await _connector.UpdateAsync(Update(Value("Name", "Changed"), Value("Files", $$"""{"Add":[{"Name":"new.txt","Base64":"{{Hello}}"}]}""")));
            Assert.That(result.IsUpdated, Is.True);
            Assert.That(_fake.Queries, Is.Empty);
            Assert.That(_fake.WriteRequests.Select(e => e.Method.Method), Is.EqualTo(new[] { "PATCH", "POST" }));
        }

        [Test]
        public async Task ほかの列が無い更新は_PATCH_を送らず行があるかを確かめてから()
        {
            _fake.Rows.Add(new JsonObject { ["Id"] = RecordId });
            var result = await _connector.UpdateAsync(Update(Value("Files", $$"""{"Add":[{"Name":"new.txt","Base64":"{{Hello}}"}]}""")));

            Assert.That(result.IsUpdated, Is.True);
            Assert.That(_fake.DataRequests.Select(e => e.IsQuery ? "QUERY " + e.Soql : $"{e.Method} {e.Path}"), Is.EqualTo(new[]
            {
                $"QUERY SELECT Id FROM Account WHERE Id = '{RecordId}'",
                "POST " + FakeSalesforce.DataPath + "/sobjects/ContentVersion",
            }));
        }

        [Test]
        public async Task 行が無ければファイルに何もしない()
        {
            const string files = $$"""{"Add":[{"Name":"new.txt","Base64":"{{Hello}}"}],"Remove":["{{Link1}}"]}""";
            //ほかの列が無い更新: 先の照会に行が無い
            var result = await _connector.UpdateAsync(Update(Value("Files", files)));
            Assert.That(result.IsUpdated, Is.False);
            Assert.That(_fake.WriteRequests, Is.Empty);
            Assert.That(_fake.Queries.Where(IsLinkQuery), Is.Empty);

            //ほかの列がある更新: PATCH が 404
            _fake.Override(e => e.Method == HttpMethod.Patch, _ => FakeSalesforce.Error(HttpStatusCode.NotFound, "NOT_FOUND", "not found"));
            result = await _connector.UpdateAsync(Update(Value("Name", "Changed"), Value("Files", files)));
            Assert.That(result.IsUpdated, Is.False);
            Assert.That(_fake.WriteRequests.Select(e => e.Method.Method), Is.EqualTo(new[] { "PATCH" }));
            Assert.That(_fake.Queries.Where(IsLinkQuery), Is.Empty);

            //Id の形でないキー
            var command = Update(Value("Files", files));
            command.Key[0].Value = "not-an-id";
            Assert.That((await _connector.UpdateAsync(command)).IsUpdated, Is.False);
            Assert.That(_fake.WriteRequests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 楽観ロックで書けなければファイルに何もしない()
        {
            //版が合わない (先の照会の行の最終更新日時が違う)
            _fake.Rows.Add(new JsonObject { ["Id"] = RecordId, ["LastModifiedDate"] = "2026-01-02T00:00:00.000+0000", ["SystemModstamp"] = "2026-01-02T00:00:00.000+0000" });
            var command = Update(Value("Name", "Changed"), Value("Files", $$"""{"Add":[{"Name":"new.txt","Base64":"{{Hello}}"}],"Remove":["{{Link1}}"]}"""));
            command.ExpectedVersion = Value("LastModifiedDate", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            Assert.That((await _connector.UpdateAsync(command)).IsUpdated, Is.False);
            Assert.That(_fake.WriteRequests, Is.Empty);

            //版は合うが、書く直前に更新されていた (412)
            command.ExpectedVersion = Value("LastModifiedDate", new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
            _fake.Override(e => e.Method == HttpMethod.Patch, _ => FakeSalesforce.Error(HttpStatusCode.PreconditionFailed, "PRECONDITION_FAILED", "modified"));
            Assert.That((await _connector.UpdateAsync(command)).IsUpdated, Is.False);
            Assert.That(_fake.WriteRequests.Select(e => e.Method.Method), Is.EqualTo(new[] { "PATCH" }));
            Assert.That(_fake.Queries.Where(IsLinkQuery), Is.Empty);
        }

        [Test]
        public async Task この行の関連付けに無いものは飛ばして続ける()
        {
            //Link2 はこの行の関連付けに無い (もう外れている・ほかの行のもの): 消しに行かず、残りを外してファイルを足す
            LinksAre(Link1);
            var result = await _connector.UpdateAsync(Update(Value("Name", "Changed"),
                Value("Files", $$"""{"Add":[{"Name":"new.txt","Base64":"{{Hello}}"}],"Remove":["{{Link2}}","{{Link1}}"]}""")));
            Assert.That(result.IsUpdated, Is.True);
            Assert.That(_fake.WriteRequests.Skip(1).Select(e => $"{e.Method} {e.Path}"), Is.EqualTo(new[]
            {
                "DELETE " + FakeSalesforce.DataPath + "/sobjects/ContentDocumentLink/" + Link1,
                "POST " + FakeSalesforce.DataPath + "/sobjects/ContentVersion",
            }));
        }

        [Test]
        public async Task 外した後に追加で失敗しても同じ値の再保存が通る()
        {
            //偽物は関連付けの削除を照会に反映する
            var links = new List<string> { Link1, Link2 };
            _fake.Override(IsLinkQuery, _ => FakeSalesforce.QueryResult(links.Select(e => new JsonObject { ["Id"] = e })), times: 100);
            _fake.Override(e => e.Method == HttpMethod.Delete && e.Path.EndsWith(Link1), _ =>
            {
                links.Remove(Link1);
                return FakeSalesforce.Status(HttpStatusCode.NoContent);
            });
            _fake.Override(e => e.Path.EndsWith("/sobjects/ContentVersion"), _ => FakeSalesforce.Error(HttpStatusCode.BadRequest, "UNABLE_TO_LOCK_ROW", "unable to obtain exclusive access"));
            var files = $$"""{"Add":[{"Name":"new.txt","Base64":"{{Hello}}"}],"Remove":["{{Link1}}"]}""";

            //1 回目: 外すのは済み、足すのは失敗。行は書けているので種類は WriteResultUnknown (元は ServiceUnavailable)
            var e = Assert.ThrowsAsync<SalesforceException>(() => _connector.UpdateAsync(Update(Value("Name", "Changed"), Value("Files", files))))!;
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.WriteResultUnknown));
            Assert.That((e.InnerException as SalesforceException)?.Kind, Is.EqualTo(SalesforceErrorKind.ServiceUnavailable));
            Assert.That(e.Message, Does.Contain("was saved").And.Contain("ServiceUnavailable"));
            Assert.That(_fake.WriteRequests.Select(e => e.Method.Method), Is.EqualTo(new[] { "PATCH", "DELETE", "POST" }));

            //2 回目 (同じ値): もう無い関連付けは飛ばし、ファイルを足す
            _fake.Requests.Clear();
            var result = await _connector.UpdateAsync(Update(Value("Name", "Changed"), Value("Files", files)));
            Assert.That(result.IsUpdated, Is.True);
            Assert.That(_fake.WriteRequests.Select(e => e.Method.Method), Is.EqualTo(new[] { "PATCH", "POST" }));
        }

        [Test]
        public async Task もう無い関連付けの削除は成功にして続ける()
        {
            LinksAre(Link1, Link2);
            _fake.Override(e => e.Method == HttpMethod.Delete && e.Path.EndsWith(Link1), _ => FakeSalesforce.Error(HttpStatusCode.NotFound, "ENTITY_IS_DELETED", "entity is deleted"));
            var result = await _connector.UpdateAsync(Update(Value("Name", "Changed"), Value("Files", $$"""{"Add":[{"Name":"new.txt","Base64":"{{Hello}}"}],"Remove":["{{Link1}}","{{Link2}}"]}""")));
            Assert.That(result.IsUpdated, Is.True);
            Assert.That(_fake.WriteRequests.Select(e => e.Method.Method), Is.EqualTo(new[] { "PATCH", "DELETE", "DELETE", "POST" }));
        }

        [Test]
        public void 途中で失敗したら例外で送り直さない()
        {
            //2 つ目の関連付けの削除で失敗: 1 つ目は消えたまま・ファイルは足さない
            LinksAre(Link1, Link2);
            _fake.Override(e => e.Method == HttpMethod.Delete && e.Path.EndsWith(Link2), _ => FakeSalesforce.Error(HttpStatusCode.BadRequest, "INSUFFICIENT_ACCESS_OR_READONLY", "insufficient access"));
            var files = $$"""{"Add":[{"Name":"a.txt","Base64":"{{Hello}}"},{"Name":"b.txt","Base64":"{{Hello}}"}],"Remove":["{{Link1}}","{{Link2}}"]}""";
            var e = Assert.ThrowsAsync<SalesforceException>(() => _connector.UpdateAsync(Update(Value("Name", "Changed"), Value("Files", files))))!;
            Assert.That(e.ErrorCode, Is.EqualTo("INSUFFICIENT_ACCESS_OR_READONLY"));
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.WriteResultUnknown));
            Assert.That(e.Message, Does.Contain(RecordId).And.Contain("was saved").And.Contain("insufficient access"));
            Assert.That(_fake.WriteRequests.Select(e => e.Method.Method), Is.EqualTo(new[] { "PATCH", "DELETE", "DELETE" }));

            //2 つ目のファイルの追加で失敗: 1 つ目は足されたまま
            _fake.Requests.Clear();
            var posts = 0;
            _fake.Override(e => e.Path.EndsWith("/sobjects/ContentVersion") && ++posts == 2, _ => FakeSalesforce.Error(HttpStatusCode.BadRequest, "FILE_SIZE_LIMIT_EXCEEDED", "too large"));
            e = Assert.ThrowsAsync<SalesforceException>(() => _connector.UpdateAsync(Update(Value("Name", "Changed"), Value("Files", files))))!;
            Assert.That(e.ErrorCode, Is.EqualTo("FILE_SIZE_LIMIT_EXCEEDED"));
            Assert.That(e.Kind, Is.EqualTo(SalesforceErrorKind.WriteResultUnknown));
            Assert.That((e.InnerException as SalesforceException)?.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
            Assert.That(_fake.WriteRequests.Select(e => e.Method.Method), Is.EqualTo(new[] { "PATCH", "DELETE", "DELETE", "POST", "POST" }));
        }

        [Test]
        public async Task 行の削除はファイルに何もしない()
        {
            await _connector.DeleteAsync(new ConnectorDeleteCommand { TableName = "Account", Key = { Value("Id", RecordId) } });
            Assert.That(_fake.DataRequests.Select(e => $"{e.Method} {e.Path}"), Is.EqualTo(new[] { "DELETE " + FakeSalesforce.DataPath + "/sobjects/Account/" + RecordId }));
        }

        [Test]
        public async Task ファイルを付けられない表の_Files_は無い列()
        {
            //Contact にはファイルの列が無い (メタ情報で付けられると分かった表だけ)
            var e = Assert.ThrowsAsync<SalesforceException>(() => _connector.SelectAsync(new ConnectorSelectQuery { Source = new() { TableName = "Contact" }, Columns = { Col("Id"), Col("Files") } }))!;
            Assert.That(e.Message, Does.Contain("no field 'Files'"));
            Assert.ThrowsAsync<SalesforceException>(() => _connector.InsertAsync(new ConnectorInsertCommand
            {
                TableName = "Contact", KeyColumnNames = { "Id" }, Values = { Value("LastName", "x"), Value("Files", $$"""{"Add":[{"Name":"a.txt","Base64":"{{Hello}}"}]}""") },
            }));
            Assert.That(_fake.DataRequests, Is.Empty);
            await Task.CompletedTask;
        }
    }
}
