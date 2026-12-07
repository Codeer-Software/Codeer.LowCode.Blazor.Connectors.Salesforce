using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Json;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>ファイルのフィールド (クライアント用パッケージ)。後半は本物の Module に載せて読み直さない保存の後の状態を確かめる。</summary>
    public class FilesFieldTest
    {
        const string RecordId = "001000000000001AAA";
        const string LinkA = "06A000000000001EAA";
        const string VersionA = "068000000000001AAA";
        const string LinkB = "06A000000000002EAA";
        const string VersionB = "068000000000002AAA";

        static string Saved(params (string LinkId, string VersionId, string Name, long Size)[] files)
            => "[" + string.Join(",", files.Select(e => $"{{\"LinkId\":\"{e.LinkId}\",\"VersionId\":\"{e.VersionId}\",\"Name\":\"{e.Name}\",\"Size\":{e.Size}}}")) + "]";

        static readonly string TwoFiles = Saved((LinkA, VersionA, "a.txt", 3), (LinkB, VersionB, "b.txt", 4));

        static byte[] Bytes(string text) => System.Text.Encoding.UTF8.GetBytes(text);

        static string B64(string text) => Convert.ToBase64String(Bytes(text));

        static string? SubmitValue(SalesforceFilesField field)
            => (field.GetSubmitData().FieldData as SalesforceFilesFieldData)?.Value;

        //本物の Module に載せたフィールド (読んだ値は value。既定は a.txt・b.txt)
        static async Task<SalesforceFilesField> CreateFieldAsync(string? value = null, int maxFileSizeMB = 10)
            => (await CreateAsync(value, maxFileSizeMB)).Field;

        [Test]
        public void サーバーが名前で見る型の名前と一致する()
            => Assert.That(typeof(SalesforceFilesFieldDesign).FullName, Is.EqualTo(SalesforceFiles.FilesFieldDesignTypeFullName));

        [Test]
        public void サーバーが見る列の名前を返す()
            => Assert.That(new SalesforceFilesFieldDesign { DbColumn = "Files" }.GetDbColumn("Value"), Is.EqualTo(SalesforceFiles.ColumnName));

        [Test]
        public void デザインとデータはJSONで型ごと往復する()
        {
            SalesforceFieldsInitializer.Initialize();
            var design = new SalesforceFilesFieldDesign { Name = "Files", DbColumn = "Files", MaxFileSizeMB = 3 };
            var restored = (SalesforceFilesFieldDesign)JsonConverterEx.DeserializeObject<FieldDesignBase>(JsonConverterEx.SerializeObject(design, typeof(FieldDesignBase)))!;
            Assert.That((restored.DbColumn, restored.MaxFileSizeMB), Is.EqualTo(("Files", 3)));

            var data = new SalesforceFilesFieldData { Value = "[]" };
            var restoredData = (SalesforceFilesFieldData)JsonConverterEx.DeserializeObject<FieldDataBase>(JsonConverterEx.SerializeObject(data, typeof(FieldDataBase)))!;
            Assert.That(restoredData.Value, Is.EqualTo("[]"));
        }

        [Test]
        public void 既定の上限は10MBで検索の部品を持たない()
        {
            var design = new SalesforceFilesFieldDesign();
            Assert.That(design.MaxFileSizeMB, Is.EqualTo(10));
            Assert.That(design.GetSearchWebComponentTypeFullName(), Is.Empty);
            Assert.That(design.GetSearchControlTypeFullName(), Is.Empty);
            Assert.That(SalesforceFilesFieldDesign.DownloadUrl, Is.EqualTo("api/salesforce/files/download"));
        }

        [Test]
        public void レコードのコピーでは写さない()
            => Assert.That(((IConfirmCopyFieldDesign)new SalesforceFilesFieldDesign()).NeedCopy, Is.False);

        [Test]
        public async Task 読んだ値は変更なしでファイルの並びになる()
        {
            var field = await CreateFieldAsync();
            Assert.That(field.IsModified, Is.False);
            Assert.That(field.GetSubmitData().FieldData, Is.Null);
            Assert.That(field.Entries.Select(e => (e.LinkId, e.VersionId, e.Name, e.Size, e.IsAdded, e.Removed)), Is.EqualTo(new[]
            {
                ((string?)LinkA, (string?)VersionA, "a.txt", (long?)3, false, false),
                (LinkB, VersionB, "b.txt", 4, false, false),
            }));
        }

        [Test]
        public async Task 足すファイルと外す印は_Add_と_Remove_のオブジェクトで送る()
        {
            var field = await CreateFieldAsync();
            Assert.That(await field.AddFileAsync("x.txt", Bytes("xx")), Is.True);
            await field.SetRemovedAsync(field.Entries[1], true);
            Assert.That(field.IsModified, Is.True);
            Assert.That(SubmitValue(field), Is.EqualTo($$"""{"Add":[{"Name":"x.txt","Base64":"{{B64("xx")}}"}],"Remove":["{{LinkB}}"]}"""));
            //サーバーが読み解ける形
            var changes = SalesforceFiles.ParseChanges("Account", SubmitValue(field))!;
            Assert.That(changes.Add.Single(), Is.EqualTo(new SalesforceFiles.NewFile("x.txt", B64("xx"))));
            Assert.That(changes.Remove, Is.EqualTo(new[] { LinkB }));

            //Base64 の + と / は \uXXXX にしない (値が膨らまない)
            Assert.That(await field.AddFileAsync("p.bin", new byte[] { 0xFB, 0xEF, 0xFF }), Is.True);
            Assert.That(SubmitValue(field), Does.Contain("\"Base64\":\"++//\""));
            await field.RemoveAddedAsync(field.Entries.Single(e => e.Name == "p.bin"));

            //足すだけ・外すだけのときはそのキーだけ
            await field.SetRemovedAsync(field.Entries[1], false);
            Assert.That(SubmitValue(field), Is.EqualTo($$"""{"Add":[{"Name":"x.txt","Base64":"{{B64("xx")}}"}]}"""));
            await field.RemoveAddedAsync(field.Entries.Single(e => e.IsAdded));
            await field.SetRemovedAsync(field.Entries[0], true);
            Assert.That(SubmitValue(field), Is.EqualTo($$"""{"Remove":["{{LinkA}}"]}"""));

            //全部戻せば変更なし (読んだ値のまま = 送らない)
            await field.SetRemovedAsync(field.Entries[0], false);
            Assert.That(field.IsModified, Is.False);
            Assert.That(field.GetSubmitData().FieldData, Is.Null);
            Assert.That(((SalesforceFilesFieldData)field.GetData()!).Value, Is.EqualTo(TwoFiles));
        }

        [Test]
        public async Task 空のファイルと上限を超えるファイルは入れない()
        {
            var field = await CreateFieldAsync(maxFileSizeMB: 1);
            Assert.That(await field.AddFileAsync("empty.txt", Array.Empty<byte>()), Is.False);
            Assert.That(field.ErrorText, Does.Contain("empty.txt"));
            Assert.That(await field.AddFileAsync("big.bin", new byte[1024 * 1024 + 1]), Is.False);
            Assert.That(field.ErrorText, Does.Contain("big.bin"));
            Assert.That(field.Entries, Has.Count.EqualTo(2));
            Assert.That(field.IsModified, Is.False);

            //ちょうど上限は入る・入れば入力エラーは消える
            Assert.That(await field.AddFileAsync("ok.bin", new byte[1024 * 1024]), Is.True);
            Assert.That(field.IsValid, Is.True);
        }

        [Test]
        public async Task 外す印を付けられるのは関連付けの_Id_が分かる保存済みのファイルだけ()
        {
            //読んだファイル・読み直さない保存の後の足したファイル (名前と大きさだけ)
            var field = await CreateFieldAsync("""[{"LinkId":"06A000000000001EAA","VersionId":"068000000000001AAA","Name":"a.txt","Size":3},{"Name":"b.txt","Size":4}]""");
            await field.AddFileAsync("c.txt", Bytes("c"));
            Assert.That(field.Entries.Select(SalesforceFilesField.CanRemove), Is.EqualTo(new[] { true, false, false }));

            await field.SetRemovedAsync(field.Entries[1], true);
            await field.SetRemovedAsync(field.Entries[2], true);
            Assert.That(field.Entries.Select(e => e.Removed), Has.All.False);
        }

        [Test]
        public async Task 変更の値を入れると保存済みの一覧に重ねる()
        {
            var field = await CreateFieldAsync();
            await field.SetDataWithoutInteractionAsync(new SalesforceFilesFieldData { Value = $$"""{"Add":[{"Name":"x.txt","Base64":"{{B64("xx")}}"}],"Remove":["{{LinkA}}"]}""" });
            Assert.That(field.Entries.Select(e => (e.Name, e.IsAdded, e.Removed, e.Size)), Is.EqualTo(new[]
            {
                ("a.txt", false, true, (long?)3), ("b.txt", false, false, 4), ("x.txt", true, false, 2),
            }));
            Assert.That(field.IsModified, Is.True);
        }

        //---- ダウンロードの URL と、読み直さない保存 (自動保存) の後の状態 ----

        static DesignData CreateDesign(int maxFileSizeMB)
        {
            var design = new DesignData();
            var module = new ModuleDesign { Name = "Account", DataSourceName = "Salesforce", DbTable = "Account" };
            module.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id" });
            module.Fields.Add(new SalesforceFilesFieldDesign { Name = "Files", DbColumn = "Files", MaxFileSizeMB = maxFileSizeMB });
            module.Fields.Add(new AutoSubmitFieldDesign { Name = "Auto", DelayMilliseconds = 0 });
            ((IEditableModuleDesign)design.Modules).Add(module);
            return design;
        }

        //読んだファイル (既定は a.txt・b.txt) があるレコード
        static async Task<(FieldHarness Harness, SalesforceFilesField Field, AutoSubmitField Auto)> CreateAsync(string? value = null, int maxFileSizeMB = 10)
        {
            var harness = new FieldHarness(CreateDesign(maxFileSizeMB));
            var data = new ModuleData { Name = "Account" };
            data.Fields["Id"] = new IdFieldData { Value = RecordId };
            data.Fields["Files"] = new SalesforceFilesFieldData { Value = value ?? TwoFiles };
            var module = await harness.CreateModuleAsync(data);
            return (harness, module.GetField<SalesforceFilesField>("Files")!, module.GetField<AutoSubmitField>("Auto")!);
        }

        static string SentValue(FieldHarness harness, int index)
            => ((SalesforceFilesFieldData)harness.Submitted[index].Single().Update.Single().Fields["Files"]).Value!;

        [Test]
        public async Task ダウンロードの_URL_は保存済みのファイルだけ()
        {
            var (_, field, _) = await CreateAsync();
            Assert.That(field.GetDownloadUrl(field.Entries[0]),
                Is.EqualTo($"api/salesforce/files/download?module=Account&id={RecordId}&field=Files&versionId={VersionA}"));
            await field.AddFileAsync("x.txt", Bytes("xx"));
            Assert.That(field.GetDownloadUrl(field.Entries[2]), Is.Null);
        }

        [Test]
        public async Task 送った値と今の値が同じなら送った追加と外した分が保存済みになる()
        {
            var (harness, field, auto) = await CreateAsync();
            await field.AddFileAsync("x.txt", Bytes("xx"));
            await field.SetRemovedAsync(field.Entries[0], true);

            await FieldHarness.AutoSubmitAsync(auto);

            Assert.That(harness.Submitted, Has.Count.EqualTo(1));
            Assert.That(SentValue(harness, 0), Is.EqualTo($$"""{"Add":[{"Name":"x.txt","Base64":"{{B64("xx")}}"}],"Remove":["{{LinkA}}"]}"""));
            //外したファイルは消え、足したファイルは名前と大きさだけ (Id なし = 読み直すまで外せない・リンクなし)
            Assert.That(field.Entries.Select(e => (e.Name, e.Size, e.IsAdded, e.Removed, e.LinkId)), Is.EqualTo(new[]
            {
                ("b.txt", (long?)4, false, false, (string?)LinkB), ("x.txt", 2, false, false, null),
            }));
            Assert.That(field.GetDownloadUrl(field.Entries[0]), Is.Not.Null);
            Assert.That(field.GetDownloadUrl(field.Entries[1]), Is.Null);
            Assert.That(SalesforceFilesField.CanRemove(field.Entries[1]), Is.False);
            Assert.That(field.IsModified, Is.False);
            Assert.That(field.GetSubmitData().FieldData, Is.Null);
        }

        [Test]
        public async Task 送信の間に足したファイルだけが変更として残り先のファイルは二度送らない()
        {
            var (harness, field, auto) = await CreateAsync();
            await field.AddFileAsync("x.txt", Bytes("xx"));
            harness.DuringSubmit = async () =>
            {
                harness.DuringSubmit = null;
                await field.AddFileAsync("y.txt", Bytes("yyy"));
            };

            await FieldHarness.AutoSubmitAsync(auto);

            Assert.That(SentValue(harness, 0), Does.Contain(B64("xx")).And.Not.Contain(B64("yyy")));
            Assert.That(field.Entries.Select(e => (e.Name, e.IsAdded)), Is.EqualTo(new[] { ("a.txt", false), ("b.txt", false), ("x.txt", false), ("y.txt", true) }));
            Assert.That(field.IsModified, Is.True);
            Assert.That(SubmitValue(field), Is.EqualTo($$"""{"Add":[{"Name":"y.txt","Base64":"{{B64("yyy")}}"}]}"""));

            //次の保存で送るのは後のファイルだけ
            await FieldHarness.AutoSubmitAsync(auto);
            Assert.That(harness.Submitted, Has.Count.EqualTo(2));
            Assert.That(SentValue(harness, 1), Does.Contain(B64("yyy")).And.Not.Contain(B64("xx")));
            Assert.That(field.Entries.Select(e => e.IsAdded), Has.All.False);
            Assert.That(field.IsModified, Is.False);
        }

        [Test]
        public async Task 送信の間に付けた外す印は変更として残る()
        {
            var (harness, field, auto) = await CreateAsync();
            await field.AddFileAsync("x.txt", Bytes("xx"));
            harness.DuringSubmit = async () =>
            {
                harness.DuringSubmit = null;
                await field.SetRemovedAsync(field.Entries[0], true);
            };

            await FieldHarness.AutoSubmitAsync(auto);

            Assert.That(SentValue(harness, 0), Does.Not.Contain("Remove"));
            Assert.That(field.Entries.Select(e => (e.Name, e.IsAdded, e.Removed)), Is.EqualTo(new[] { ("a.txt", false, true), ("b.txt", false, false), ("x.txt", false, false) }));
            Assert.That(field.IsModified, Is.True);
            Assert.That(SubmitValue(field), Is.EqualTo($$"""{"Remove":["{{LinkA}}"]}"""));

            //印を外せば変更なし
            await field.SetRemovedAsync(field.Entries[0], false);
            Assert.That(field.IsModified, Is.False);
        }

        [Test]
        public async Task 送信の間に取り消した足すファイルは名前だけの保存済みの行になる()
        {
            var (harness, field, auto) = await CreateAsync();
            await field.AddFileAsync("x.txt", Bytes("xx"));
            harness.DuringSubmit = async () =>
            {
                harness.DuringSubmit = null;
                await field.RemoveAddedAsync(field.Entries.Single(e => e.IsAdded));
            };

            await FieldHarness.AutoSubmitAsync(auto);

            //Salesforce には付いたので、画面にも名前だけの行 (中身なし・Id なし) として出す
            Assert.That(SentValue(harness, 0), Does.Contain(B64("xx")));
            Assert.That(field.Entries.Select(e => (e.Name, e.IsAdded, e.LinkId)), Is.EqualTo(new[] { ("a.txt", false, (string?)LinkA), ("b.txt", false, LinkB), ("x.txt", false, null) }));
            Assert.That(field.IsModified, Is.False);
            Assert.That(field.GetSubmitData().FieldData, Is.Null);
        }

        [Test]
        public async Task 送った変更の値で初期化すると足したファイルが名前と大きさだけの保存済みの行になる()
        {
            //利用者がモジュールを読めない設定の保存の後: 本体は読み直さず、送ったデータのまま初期化する
            var field = await CreateFieldAsync();
            await field.AddFileAsync("x.txt", Bytes("xx"));
            await field.SetRemovedAsync(field.Entries[1], true);
            var sent = (SalesforceFilesFieldData)field.GetData()!;
            Assert.That(sent.Value, Does.StartWith("{\"Add\""));

            //外した b.txt は消え、外していない a.txt は残り、足した x.txt は名前と大きさだけの保存済みの行
            await field.InitializeDataAsync(sent);
            Assert.That(field.Entries.Select(e => (e.Name, e.Size, e.IsAdded, e.Removed, e.LinkId, e.VersionId)), Is.EqualTo(new[]
            {
                ("a.txt", (long?)3, false, false, (string?)LinkA, (string?)VersionA),
                ("x.txt", (long?)2, false, false, null, null),
            }));
            Assert.That(field.IsModified, Is.False);
            //もう一度保存しても送らない (同じファイルを二度足さない)
            Assert.That(field.GetSubmitData().FieldData, Is.Null);
            Assert.That(field.GetDownloadUrl(field.Entries[0]), Is.Not.Null);
            Assert.That(field.GetDownloadUrl(field.Entries[1]), Is.Null);
            Assert.That(SalesforceFilesField.CanRemove(field.Entries[1]), Is.False);

            //同じインスタンスでもう 1 つ足して初期化: 前に足した行も残る
            await field.AddFileAsync("y.txt", Bytes("yyy"));
            await field.InitializeDataAsync(field.GetData());
            Assert.That(field.Entries.Select(e => (e.Name, e.Size, e.IsAdded)), Is.EqualTo(new[] { ("a.txt", (long?)3, false), ("x.txt", (long?)2, false), ("y.txt", (long?)3, false) }));
            Assert.That(field.IsModified, Is.False);
            Assert.That(field.GetSubmitData().FieldData, Is.Null);

            //外すだけの変更: 外したものだけ消える
            await field.SetRemovedAsync(field.Entries[0], true);
            await field.InitializeDataAsync(field.GetData());
            Assert.That(field.Entries.Select(e => e.Name), Is.EqualTo(new[] { "x.txt", "y.txt" }));
            Assert.That(field.IsModified, Is.False);
        }

        [Test]
        public async Task 新しいインスタンスを送った変更の値で初期化すると足した分だけになる()
        {
            //今の行が無いので、付いたままの行は復元できない
            var value = $$"""{"Add":[{"Name":"x.txt","Base64":"{{B64("xx")}}"}],"Remove":["{{LinkB}}"]}""";
            var field = await CreateFieldAsync(value);
            Assert.That(field.Entries.Select(e => (e.Name, e.Size, e.IsAdded, e.LinkId)), Is.EqualTo(new[] { ("x.txt", (long?)2, false, (string?)null) }));
            Assert.That(field.IsModified, Is.False);
            Assert.That(field.GetSubmitData().FieldData, Is.Null);
        }

        [Test]
        public async Task 新しいレコードに読んだ一覧の値を入れても空のまま()
        {
            //スクリプトの InsertRows / AddRow で既存の行のデータを写したとき: 付いていないファイルを保存済みとして出さない
            var harness = new FieldHarness(CreateDesign(10));
            var module = await harness.CreateModuleAsync(new ModuleData { Name = "Account" });
            Assert.That(module.IsNewData, Is.True);
            var field = module.GetField<SalesforceFilesField>("Files")!;

            await field.SetDataWithoutInteractionAsync(new SalesforceFilesFieldData { Value = TwoFiles });
            Assert.That(field.Entries, Is.Empty);
            Assert.That(field.IsModified, Is.False);
            Assert.That(field.GetSubmitData().FieldData, Is.Null);
            await field.SetDataAsync(new SalesforceFilesFieldData { Value = TwoFiles });
            Assert.That(field.Entries, Is.Empty);
            Assert.That(field.IsModified, Is.False);

            //足すファイルの値はそのまま入る
            await field.SetDataWithoutInteractionAsync(new SalesforceFilesFieldData { Value = $$"""{"Add":[{"Name":"x.txt","Base64":"{{B64("xx")}}"}]}""" });
            Assert.That(field.Entries.Select(e => (e.Name, e.IsAdded)), Is.EqualTo(new[] { ("x.txt", true) }));
            Assert.That(field.IsModified, Is.True);

            //保存済みのレコードでは今までどおり一覧になる
            var saved = await CreateFieldAsync("[]");
            await saved.SetDataWithoutInteractionAsync(new SalesforceFilesFieldData { Value = TwoFiles });
            Assert.That(saved.Entries.Select(e => e.Name), Is.EqualTo(new[] { "a.txt", "b.txt" }));
        }

        [Test]
        public async Task データありで初期化した後にデータなしで読み直すと空になり変更なし()
        {
            var (_, field, _) = await CreateAsync();
            await field.SetRemovedAsync(field.Entries[0], true);
            Assert.That(field.IsModified, Is.True);

            //読み直したレコードに列のキーが無いと、本体は InitializeDataAsync(null) を呼ぶ
            await field.InitializeDataAsync(null);

            Assert.That(field.Entries, Is.Empty);
            Assert.That(field.IsModified, Is.False);
            Assert.That(field.GetSubmitData().FieldData, Is.Null);
        }
    }
}
