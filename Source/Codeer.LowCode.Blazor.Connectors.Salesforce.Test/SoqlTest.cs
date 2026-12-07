using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness;
using System.Text;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test
{
    /// <summary>SOQL のリテラルとエスケープ・応答の値の読み方・メタ情報のファイル・URL の長さでの分け方。</summary>
    public class SoqlTest
    {
        static SalesforceColumnDefinition Column(string type, bool caseSensitive = false) => new() { Name = "X__c", Type = type, CaseSensitive = caseSensitive };

        // ---------------------------------------------------------------- リテラル

        [TestCase("abc", "'abc'")]
        [TestCase("O'Brien", @"'O\'Brien'")]
        [TestCase(@"a\b", @"'a\\b'")]
        [TestCase("a\nb\rc\td", @"'a\nb\rc\td'")]
        [TestCase("100%_達成", "'100%_達成'")]
        [TestCase("\"引用\"", "'\"引用\"'")]
        public void 文字のリテラル(string text, string literal) => Assert.That(Soql.StringLiteral(text), Is.EqualTo(literal));

        [TestCase("100%_達成", @"'%100\%\_達成%'")]
        [TestCase(@"a\b'c", @"'%a\\b\'c%'")]
        public void 部分一致のリテラル(string text, string literal) => Assert.That(Soql.LikeLiteral(text), Is.EqualTo(literal));

        [Test]
        public void 文字のリテラルは_4000_文字まで()
        {
            Assert.DoesNotThrow(() => Soql.StringLiteral(new string('a', 4000)));
            Assert.That(Assert.Throws<SalesforceException>(() => Soql.StringLiteral(new string('a', 4001)))!.Kind, Is.EqualTo(SalesforceErrorKind.InvalidRequest));
            Assert.Throws<SalesforceException>(() => Soql.LikeLiteral(new string('a', 3999)));
            Assert.That(Soql.LiteralFor(Column("string"), new string('a', 4001)), Is.Null);
        }

        [Test]
        public void 列の種類ごとのリテラル()
        {
            Assert.That(Soql.LiteralFor(Column("double"), 1.50m), Is.EqualTo("1.5"));
            Assert.That(Soql.LiteralFor(Column("currency"), 139000000m), Is.EqualTo("139000000"));
            Assert.That(Soql.LiteralFor(Column("currency"), 0.00000001m), Is.EqualTo("0.00000001"));
            Assert.That(Soql.LiteralFor(Column("int"), 12L), Is.EqualTo("12"));
            Assert.That(Soql.LiteralFor(Column("int"), "abc"), Is.Null);
            //文字の値 (文字にして比べる結合の相手の値) は、数の文字の表現とちょうど同じものだけがその数と等しい ("01"・"1.0"・"1e3" はどの数とも等しくない)
            Assert.That(Soql.LiteralFor(Column("double"), "1000"), Is.EqualTo("1000"));
            Assert.That(Soql.LiteralFor(Column("double"), "1.5"), Is.EqualTo("1.5"));
            Assert.That(Soql.LiteralFor(Column("double"), "1e3"), Is.Null);
            Assert.That(Soql.LiteralFor(Column("int"), "01"), Is.Null);
            Assert.That(Soql.LiteralFor(Column("double"), "1.0"), Is.Null);
            Assert.That(Soql.LiteralFor(Column("int"), " 1"), Is.Null);
            //整数の列には整数の表現だけ (小数のリテラルを整数の項目に書かない)
            Assert.That(Soql.LiteralFor(Column("int"), "12"), Is.EqualTo("12"));
            Assert.That(Soql.LiteralFor(Column("int"), "-3"), Is.EqualTo("-3"));
            Assert.That(Soql.LiteralFor(Column("int"), "1.5"), Is.Null);
            Assert.That(Soql.LiteralFor(Column("long"), "0.5"), Is.Null);
            //数の値 (小数の列の値との突き合わせ) も同じ: 整数の列には整数の値だけ
            Assert.That(Soql.LiteralFor(Column("int"), 1.5m), Is.Null);
            Assert.That(Soql.LiteralFor(Column("long"), 0.5), Is.Null);
            Assert.That(Soql.LiteralFor(Column("int"), 2.0m), Is.EqualTo("2"));
            Assert.That(Soql.LiteralFor(Column("double"), 1.5m), Is.EqualTo("1.5"));
            Assert.That(new ColumnMatch(Column("double"), Column("int")).Literal(Column("int"), 1.5m), Is.Null);
            Assert.That(new ColumnMatch(Column("double"), Column("int")).Literal(Column("int"), 12m), Is.EqualTo(new KeyLiteral("12", "12")));
            Assert.That(Soql.LiteralFor(Column("boolean"), true), Is.EqualTo("true"));
            Assert.That(Soql.LiteralFor(Column("date"), new DateOnly(2026, 1, 2)), Is.EqualTo("2026-01-02"));
            //日付の列に 0:00 の日時は日付・時刻のある日時はどの日付とも等しくない
            Assert.That(Soql.LiteralFor(Column("date"), new DateTime(2026, 1, 2)), Is.EqualTo("2026-01-02"));
            Assert.That(Soql.LiteralFor(Column("date"), new DateTime(2026, 1, 2, 3, 0, 0)), Is.Null);
            //日時の列は UTC・秒まで (引用符なし)。日付は 0:00。秒未満のある値は等しくなる値が無い
            Assert.That(Soql.LiteralFor(Column("datetime"), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)), Is.EqualTo("2026-01-02T03:04:05Z"));
            Assert.That(Soql.LiteralFor(Column("datetime"), new DateTimeOffset(2026, 1, 2, 12, 4, 5, TimeSpan.FromHours(9))), Is.EqualTo("2026-01-02T03:04:05Z"));
            Assert.That(Soql.LiteralFor(Column("datetime"), new DateOnly(2026, 1, 2)), Is.EqualTo("2026-01-02T00:00:00Z"));
            Assert.That(Soql.LiteralFor(Column("datetime"), new DateTime(2026, 1, 2, 3, 4, 5, 500, DateTimeKind.Utc)), Is.Null);
            Assert.That(Soql.LiteralFor(Column("time"), new TimeOnly(3, 4, 5, 6)), Is.EqualTo("03:04:05.006Z"));
            Assert.That(Soql.LiteralFor(Column("time"), new TimeSpan(3, 4, 5)), Is.EqualTo("03:04:05.000Z"));
            //Id・参照は Id の形の文字だけ
            Assert.That(Soql.LiteralFor(Column("id"), "001000000000001AAA"), Is.EqualTo("'001000000000001AAA'"));
            Assert.That(Soql.LiteralFor(Column("reference"), "001000000000001"), Is.EqualTo("'001000000000001'"));
            Assert.That(Soql.LiteralFor(Column("reference"), "x' OR Name != '"), Is.Null);
            Assert.That(Soql.LiteralFor(Column("string"), ""), Is.Null);
            Assert.That(Soql.LiteralFor(Column("picklist"), "A'B"), Is.EqualTo(@"'A\'B'"));
        }

        [Test]
        public void Id_の突き合わせは_15_桁を_18_桁にそろえる()
        {
            //後ろの 3 文字は先頭 15 文字の大文字の位置から決まる (5 文字ずつ。i 文字目が大文字なら 2 の i 乗を足し、A〜Z・0〜5 の 1 文字にする)
            Assert.That(Soql.ToLongId("001000000000001"), Is.EqualTo("001000000000001AAA"));
            Assert.That(Soql.ToLongId("A0000b0000ABCDE"), Is.EqualTo("A0000b0000ABCDEBA5"));
            Assert.That(Soql.ToLongId("001000000000001AAA"), Is.EqualTo("001000000000001AAA"));
            Assert.That(Soql.ToLongId("not an id"), Is.EqualTo("not an id"));

            foreach (var type in new[] { "id", "reference" })
            {
                Assert.That(Soql.Key(Column(type), "A0000b0000ABCDE"), Is.EqualTo(Soql.Key(Column(type), "A0000b0000ABCDEBA5")));
                //大文字小文字の違う Id は別の行
                Assert.That(Soql.Key(Column(type), "a0000b0000ABCDE"), Is.Not.EqualTo(Soql.Key(Column(type), "A0000b0000ABCDE")));
            }
            //Id・参照でない列の値はそのまま
            Assert.That(Soql.Key(Column("string"), "A0000b0000ABCDE"), Is.EqualTo("A0000b0000ABCDE"));

            //値の並びとの一致 (メモリで評価するとき): 15 桁で書いた値が、Salesforce が返す 18 桁の値に合う
            var column = new SoqlColumn(string.Empty, "AccountId", Column("reference"), Array.Empty<SoqlColumn>());
            var values = new List<KeyLiteral> { new(Soql.Key(column.Definition, "A0000b0000ABCDE"), Soql.LiteralFor(column.Definition, "A0000b0000ABCDE")!) };
            Assert.That(new ValuesNode(column, values, ValuesMode.In).IsMatch("A0000b0000ABCDEBA5"), Is.True);
            Assert.That(new ValuesNode(column, values, ValuesMode.In).IsMatch("A0000b0000ABCDFBA5"), Is.False);
            Assert.That(new ValuesNode(column, values, ValuesMode.NotInNotNull).IsMatch("A0000b0000ABCDEBA5"), Is.False);
        }

        [Test]
        public void 二つの列の突き合わせの規則()
        {
            const string shortId = "A0000b0000ABCDE";
            const string longId = "A0000b0000ABCDEBA5";
            var text = Column("string");
            var caseSensitive = Column("string", true);
            var id = Column("id");
            var reference = Column("reference");

            //どちらかが大文字小文字を区別しない文字の列なら区別しない。両方が区別する列のときだけ区別する
            Assert.That(new ColumnMatch(text, id).Comparer, Is.SameAs(StringComparer.OrdinalIgnoreCase));
            Assert.That(new ColumnMatch(reference, text).Comparer, Is.SameAs(StringComparer.OrdinalIgnoreCase));
            Assert.That(new ColumnMatch(text, Column("double")).Comparer, Is.SameAs(StringComparer.OrdinalIgnoreCase));
            Assert.That(new ColumnMatch(id, reference).Comparer, Is.SameAs(StringComparer.Ordinal));
            Assert.That(new ColumnMatch(caseSensitive, id).Comparer, Is.SameAs(StringComparer.Ordinal));

            //15 桁を 18 桁に直すのは両方が Id・参照の列のときだけ
            Assert.That(new ColumnMatch(id, reference).Key(id, shortId), Is.EqualTo(longId));
            Assert.That(new ColumnMatch(text, id).Key(id, shortId), Is.EqualTo(shortId));
            Assert.That(new ColumnMatch(id, reference).Literal(id, shortId), Is.EqualTo(new KeyLiteral(longId, $"'{shortId}'")));

            //文字の列の値を Id の列で探す: 18 桁の正しい Id だけ (大文字小文字は末尾 3 文字から戻す)。15 桁の値・末尾の合わない値はどの行とも等しくない
            var textToId = new ColumnMatch(text, id);
            Assert.That(textToId.Literal(id, longId), Is.EqualTo(new KeyLiteral(longId, $"'{longId}'")));
            Assert.That(textToId.Literal(id, longId.ToLowerInvariant()), Is.EqualTo(new KeyLiteral(longId, $"'{longId}'")));
            Assert.That(textToId.Literal(id, longId.ToUpperInvariant()), Is.EqualTo(new KeyLiteral(longId, $"'{longId}'")));
            Assert.That(textToId.Literal(id, shortId), Is.Null);
            Assert.That(textToId.Literal(id, shortId.ToLowerInvariant()), Is.Null);
            Assert.That(textToId.Literal(id, "A0000b0000ABCDEBA9"), Is.Null);
            //数字の位置が大文字、という末尾はどの Id のものでもない
            Assert.That(textToId.Literal(id, "A0000b0000ABCDEDA5"), Is.Null);
            Assert.That(textToId.Literal(id, "部長"), Is.Null);
            //区別する文字の列の値は、大文字小文字までちょうど同じ 18 桁の Id だけ
            var exact = new ColumnMatch(caseSensitive, id);
            Assert.That(exact.Literal(id, longId), Is.EqualTo(new KeyLiteral(longId, $"'{longId}'")));
            Assert.That(exact.Literal(id, longId.ToLowerInvariant()), Is.Null);
            Assert.That(exact.Literal(id, shortId), Is.Null);

            //Id の列の値を文字の列で探す: 値をそのまま書く (Salesforce は文字の列を区別せずに比べる。突き合わせも区別しない)
            Assert.That(textToId.Literal(text, longId), Is.EqualTo(new KeyLiteral(longId, $"'{longId}'")));
            Assert.That(textToId.Comparer.Equals(textToId.Key(text, longId), textToId.Key(text, longId.ToLowerInvariant())), Is.True);

            //区別しない文字の列と区別する文字の列は突き合わせられない (探す向きで結果が変わる)
            Assert.Throws<SalesforceException>(() => ColumnMatch.Check(Path(text), Path(caseSensitive)));
            Assert.Throws<SalesforceException>(() => ColumnMatch.Check(Path(caseSensitive), Path(Column("picklist"))));
            Assert.DoesNotThrow(() => ColumnMatch.Check(Path(caseSensitive), Path(id)));
            Assert.DoesNotThrow(() => ColumnMatch.Check(Path(caseSensitive), Path(caseSensitive)));
            Assert.DoesNotThrow(() => ColumnMatch.Check(Path(text), Path(id)));
            Assert.DoesNotThrow(() => ColumnMatch.Check(Path(caseSensitive), Path(Column("double"))));
        }

        //Salesforce の集計関数で読む最小・最大。区別しない文字と選択リストは軸の表示名 (isValue = false) のときだけ。複数選択リストはどちらでも書かない
        [TestCase("string", false, true, false)]
        [TestCase("string", false, false, true)]
        [TestCase("string", true, true, true)]
        [TestCase("picklist", false, true, false)]
        [TestCase("picklist", false, false, true)]
        [TestCase("multipicklist", false, true, false)]
        [TestCase("multipicklist", false, false, false)]
        [TestCase("double", false, true, true)]
        [TestCase("date", false, true, true)]
        [TestCase("boolean", false, false, false)]
        public void 最小と最大を_SOQL_に書く列(string type, bool caseSensitive, bool isValue, bool expected)
        {
            var column = Path(new SalesforceColumnDefinition { Name = "X__c", Type = type, CaseSensitive = caseSensitive, Aggregatable = true });
            foreach (var function in new[] { Codeer.LowCode.Blazor.Repository.Match.AggregateFunction.Min, Codeer.LowCode.Blazor.Repository.Match.AggregateFunction.Max })
                Assert.That(SoqlExecutor.CanAggregate(new AggregateValue(function, new AggregateColumn(column)), isValue), Is.EqualTo(expected));
        }

        static SoqlColumn Path(SalesforceColumnDefinition definition) => new(string.Empty, definition.Name, definition, Array.Empty<SoqlColumn>());

        //同じ種類どうし・Id / 参照と文字・数と文字
        [TestCase("string", "string", true)]
        [TestCase("string", "picklist", true)]
        [TestCase("int", "double", true)]
        [TestCase("currency", "percent", true)]
        [TestCase("date", "date", true)]
        [TestCase("datetime", "datetime", true)]
        [TestCase("id", "reference", true)]
        [TestCase("reference", "reference", true)]
        [TestCase("reference", "string", true)]
        [TestCase("string", "id", true)]
        [TestCase("double", "string", true)]
        [TestCase("string", "int", true)]
        //種類の違うものどうし
        [TestCase("date", "string", false)]
        [TestCase("string", "datetime", false)]
        [TestCase("date", "datetime", false)]
        [TestCase("int", "reference", false)]
        [TestCase("double", "date", false)]
        [TestCase("id", "datetime", false)]
        //チェックボックスと時刻は、同じ種類どうしでも突き合わせの列にできない
        [TestCase("boolean", "boolean", false)]
        [TestCase("boolean", "string", false)]
        [TestCase("int", "boolean", false)]
        [TestCase("time", "time", false)]
        [TestCase("time", "string", false)]
        //複数選択リストも突き合わせの列にできない (IN を書けない)
        [TestCase("multipicklist", "multipicklist", false)]
        [TestCase("multipicklist", "string", false)]
        [TestCase("picklist", "multipicklist", false)]
        [TestCase("reference", "multipicklist", false)]
        public void 突き合わせてよい列の組(string a, string b, bool allowed)
        {
            var left = Path(new SalesforceColumnDefinition { Name = "Left__c", Type = a });
            var right = Path(new SalesforceColumnDefinition { Name = "Right__c", Type = b });
            foreach (var (x, y) in new[] { (left, right), (right, left) })
            {
                if (allowed)
                {
                    Assert.DoesNotThrow(() => ColumnMatch.Check(x, y));
                    continue;
                }
                var e = Assert.Throws<SalesforceException>(() => ColumnMatch.Check(x, y));
                Assert.That(e!.Message, Does.Contain("'Left__c'").And.Contain("'Right__c'").And.Contain("not supported"));
            }
        }

        [Test]
        public void 親の項目の並びを分ける条件()
        {
            SalesforceColumnDefinition Definition(string name, string type, bool nillable) => new() { Name = name, Type = type, Nillable = nillable };
            var accountId = new SoqlColumn(string.Empty, "AccountId", Definition("AccountId", "reference", true), Array.Empty<SoqlColumn>());
            var ownerId = new SoqlColumn(string.Empty, "Account.OwnerId", Definition("OwnerId", "reference", false), new[] { accountId });
            var parentId = new SoqlColumn(string.Empty, "Account.ParentId", Definition("ParentId", "reference", true), new[] { accountId });
            var industry = new SoqlColumn(string.Empty, "Account.Industry", Definition("Industry", "picklist", true), new[] { accountId });
            var parentName = new SoqlColumn(string.Empty, "Account.Parent.Name", Definition("Name", "string", false), new[] { accountId, parentId });
            var isActive = new SoqlColumn(string.Empty, "Account.Owner.IsActive", Definition("IsActive", "boolean", false), new[] { accountId, ownerId });

            //空の側は並びの列そのものが空 (親の無い行も合う)。空でない側は、空にできる参照の全部の段と列が空でない (親の無い行での != に頼らない)
            Assert.That(Soql.Render(Soql.Empty(industry, true)), Is.EqualTo("Account.Industry = null"));
            Assert.That(Soql.Render(Soql.Empty(industry, false)), Is.EqualTo("AccountId != null AND Account.Industry != null"));
            Assert.That(Soql.Render(Soql.Empty(parentName, true)), Is.EqualTo("Account.Parent.Name = null"));
            Assert.That(Soql.Render(Soql.Empty(parentName, false)), Is.EqualTo("AccountId != null AND Account.ParentId != null AND Account.Parent.Name != null"));
            //チェックボックスは列に空の判定を書かない (親の有無で分ける)
            Assert.That(Soql.Render(Soql.Empty(isActive, true)), Is.EqualTo("AccountId = null"));
            Assert.That(Soql.Render(Soql.Empty(isActive, false)), Is.EqualTo("AccountId != null"));

            //分けるのは、空の行がありうる親の項目: 参照のどこかの段か、項目そのものが空にできる (参照がどの段も空にできなくても)
            var department = new SoqlColumn(string.Empty, "Owner.Department", Definition("Department", "string", true), new[] { ownerId });
            var ownerName = new SoqlColumn(string.Empty, "Owner.Name", Definition("Name", "string", false), new[] { ownerId });
            var ownerActive = new SoqlColumn(string.Empty, "Owner.IsActive", Definition("IsActive", "boolean", true), new[] { ownerId });
            Assert.That(department.IsParentFieldThatMayBeEmpty, Is.True);
            Assert.That(Soql.Render(Soql.Empty(department, true)), Is.EqualTo("Owner.Department = null"));
            Assert.That(Soql.Render(Soql.Empty(department, false)), Is.EqualTo("Owner.Department != null"));
            Assert.That(industry.IsParentFieldThatMayBeEmpty, Is.True);
            Assert.That(parentName.IsParentFieldThatMayBeEmpty, Is.True);
            Assert.That(isActive.IsParentFieldThatMayBeEmpty, Is.True);
            //参照の全部の段と項目そのものが空にできないときだけ分けない (チェックボックスは項目そのものは空にならない)。自分の表の項目も分けない
            Assert.That(ownerName.IsParentFieldThatMayBeEmpty, Is.False);
            Assert.That(ownerActive.IsParentFieldThatMayBeEmpty, Is.False);
            Assert.That(accountId.IsParentFieldThatMayBeEmpty, Is.False);
            Assert.That(Soql.Empty(ownerActive, true), Is.EqualTo(new ConstNode(false)));
            Assert.That(Soql.Empty(ownerActive, false), Is.EqualTo(new ConstNode(true)));

            //値の並びとのどれにも一致しない (空の行は合わない) も、同じ「空でない」を一緒に書く
            var values = new List<KeyLiteral> { new("a", "'a'") };
            Assert.That(Soql.Render(new ValuesNode(industry, values, ValuesMode.NotInNotNull)), Is.EqualTo("(AccountId != null AND Account.Industry != null AND Account.Industry NOT IN ('a'))"));
            Assert.That(Soql.Render(new ValuesNode(accountId, values, ValuesMode.NotInNotNull)), Is.EqualTo("(AccountId != null AND AccountId NOT IN ('a'))"));
        }

        [Test]
        public void 数の書式は指数表記にしない()
        {
            Assert.That(Soql.FormatNumber(1.39e8m), Is.EqualTo("139000000"));
            Assert.That(Soql.FormatNumber(-0.5m), Is.EqualTo("-0.5"));
            Assert.Throws<SalesforceException>(() => Soql.ToDecimal(double.NaN));
            Assert.Throws<SalesforceException>(() => Soql.ToDecimal(1e300));
        }

        // ---------------------------------------------------------------- 応答の値

        static object? Read(string type, string json) => Soql.ConvertResult(Column(type), JsonDocument.Parse(json).RootElement);

        [Test]
        public void 応答の値の読み方()
        {
            var utc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            Assert.That(Read("datetime", "\"2026-01-02T03:04:05.000+0000\""), Is.EqualTo(utc));
            Assert.That(Read("datetime", "\"2026-01-02T03:04:05.000Z\""), Is.EqualTo(utc));
            Assert.That(Read("datetime", "\"2026-01-02T12:04:05.000+09:00\""), Is.EqualTo(utc));
            Assert.That(Read("datetime", "\"2026-01-01T22:04:05-0500\""), Is.EqualTo(utc));
            Assert.That(((DateTime)Read("datetime", "\"2026-01-02T03:04:05Z\"")!).Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(Read("date", "\"2026-01-02\""), Is.EqualTo(new DateOnly(2026, 1, 2)));
            Assert.That(Read("time", "\"10:30:00.500Z\""), Is.EqualTo(new TimeOnly(10, 30, 0, 500)));
            Assert.That(Read("time", "\"10:30:00\""), Is.EqualTo(new TimeOnly(10, 30, 0)));
            //数は JSON の字句から decimal (指数表記も・double を経由しない)
            Assert.That(Read("currency", "1.39E+8"), Is.EqualTo(139000000m));
            Assert.That(Read("currency", "5500000.5"), Is.EqualTo(5500000.5m));
            Assert.That(Read("double", "0.1"), Is.EqualTo(0.1m));
            Assert.That(Read("currency", "12345678901234567.89"), Is.EqualTo(12345678901234567.89m));
            Assert.That(Read("int", "1200"), Is.EqualTo(1200L));
            Assert.That(Read("int", "1.2E3"), Is.EqualTo(1200L));
            Assert.That(Read("boolean", "true"), Is.EqualTo(true));
            Assert.That(Read("multipicklist", "\"A;B\""), Is.EqualTo("A;B"));
            //空の文字は null
            Assert.That(Read("string", "\"\""), Is.Null);
            Assert.That(Read("string", "null"), Is.Null);
            //読めない値は別の値にしない
            Assert.Throws<SalesforceException>(() => Read("datetime", "\"2026/01/02\""));
            Assert.Throws<SalesforceException>(() => Read("date", "\"2026-01-02T00:00:00Z\""));
            Assert.Throws<SalesforceException>(() => Read("int", "1.5"));
            Assert.Throws<SalesforceException>(() => Read("boolean", "\"yes\""));
            Assert.Throws<SalesforceException>(() => Read("currency", "\"abc\""));
        }

        // ---------------------------------------------------------------- URL の長さで分ける

        [Test]
        public void 値を量の合計で組に分ける()
        {
            var batches = Soql.Batches(new[] { 3, 3, 3, 9, 1, 12, 2 }, e => e, 9);
            Assert.That(batches.Select(e => e.ToArray()), Is.EqualTo(new[] { new[] { 3, 3, 3 }, new[] { 9 }, new[] { 1 }, new[] { 12 }, new[] { 2 } }));
            Assert.That(Soql.Batches(Array.Empty<int>(), e => e, 9), Is.Empty);
        }

        [Test]
        public void 条件に使える量は_URL_の上限から残りを引いたもの()
        {
            var connection = TestConnections.Create(new FakeSalesforce());
            var room = Soql.FilterRoom(connection, "SELECT Id FROM Account");
            Assert.That(room, Is.LessThan(Soql.MaxUrlBytes - connection.QueryPathPrefix.Length - Soql.Encoded("SELECT Id FROM Account")));
            Assert.That(room, Is.GreaterThan(9000));
            //列の多い照会でも最低限は残す
            Assert.That(Soql.FilterRoom(connection, "SELECT " + string.Join(", ", Enumerable.Range(0, 2000).Select(i => "F" + i)) + " FROM Account"), Is.EqualTo(Soql.MinFilterRoom));
            Assert.That(Soql.Encoded("a b'あ"), Is.EqualTo(Uri.EscapeDataString("a b'あ").Length));
        }

        // ---------------------------------------------------------------- メタ情報のファイル

        [Test]
        public void メタ情報のファイルの往復()
        {
            var original = SalesforceMetadataFile.FromContent(TestMetadata.Json).Load("SF");
            var bytes = SalesforceMetadataFile.Serialize("68.0", original);
            var text = Encoding.UTF8.GetString(bytes);
            //false / 0 / null は書かない・日本語はそのまま
            Assert.That(text, Does.Not.Contain("false").And.Not.Contain(": null").And.Contain("取引先"));
            var again = SalesforceMetadataFile.FromContent(text).Load("SF");
            Assert.That(again.Select(e => e.Name), Is.EqualTo(original.Select(e => e.Name).OrderBy(e => e, StringComparer.Ordinal)));
            var account = again.Single(e => e.Name == "Account");
            var type = account.FindColumn("Type")!;
            Assert.That(type.PicklistValues!.Select(e => e.Value), Is.EqualTo(new[] { "Prospect", "Customer", "Other" }));
            Assert.That(account.FindColumn("Code__c")!.CaseSensitive, Is.True);
            Assert.That(account.FindColumn("OwnerId")!.ReferenceTo, Is.EqualTo(new[] { "User" }));
            Assert.That(account.FindColumn("OwnerId")!.Nillable, Is.False);
            Assert.That(account.FindColumn("ParentId")!.RelationshipName, Is.EqualTo("Parent"));
            Assert.That(again.Single(e => e.Name == "Task").FindColumn("WhatId")!.ReferenceTo, Is.EqualTo(new[] { "Account", "Contact" }));
            Assert.That(Encoding.UTF8.GetString(SalesforceMetadataFile.Serialize("68.0", again)), Is.EqualTo(text));
        }

        [Test]
        public void メタ情報の_SOQL_に書けない名前は無いものとして読む()
        {
            const string json = """
                {"ApiVersion":"68.0","Objects":[
                  null,
                  {"Name":"Bad Name","Fields":[{"Name":"Id","Type":"id"}]},
                  {"Name":"Good__c","Fields":[
                    {"Name":"Id","Type":"id"},
                    {"Name":"Name; DELETE","Type":"string"},
                    {"Name":"Loc__c","Type":"location"},
                    {"Name":"Ref__c","Type":"reference","ReferenceTo":["Account","x y"],"RelationshipName":"Ref__r) OR"},
                    {"Name":"Ref__c","Type":"string"},
                    null
                  ]},
                  {"Name":"NoId__c","Fields":[{"Name":"Name","Type":"string"}]}
                ]}
                """;
            var tables = SalesforceMetadataFile.FromContent(json).Load("SF");
            Assert.That(tables.Select(e => e.Name), Is.EqualTo(new[] { "Good__c" }));
            var good = tables[0];
            Assert.That(good.Fields.Select(e => e.Name), Is.EqualTo(new[] { "Id", "Ref__c" }));
            Assert.That(good.FindColumn("Ref__c")!.ReferenceTo, Is.EqualTo(new[] { "Account" }));
            Assert.That(good.FindColumn("Ref__c")!.RelationshipName, Is.Null);
        }

        [Test]
        public void 壊れたメタ情報のファイルはエラー()
            => Assert.Throws<SalesforceException>(() => SalesforceMetadataFile.FromContent("{ not json").Load("SF"));

        [TestCase("SF", "salesforce.SF.metadata.json")]
        [TestCase("営業 データ/1", "salesforce.営業_データ_1.metadata.json")]
        [TestCase("a.b-c_d", "salesforce.a.b-c_d.metadata.json")]
        [TestCase("..\\x", "salesforce..._x.metadata.json")]
        public void メタ情報のファイルの名前(string dataSource, string fileName) => Assert.That(SalesforceMetadataFile.GetFileName(dataSource), Is.EqualTo(fileName));

        [Test]
        public void 表の定義()
        {
            var account = SalesforceMetadataFile.FromContent(TestMetadata.Json).Load("SF").Single(e => e.Name == "Account").ToTableDefinition();
            string TypeOf(string name) => account.Columns.Single(e => e.Name == name).NetTypeFullName;
            Assert.That(TypeOf("Id"), Is.EqualTo(typeof(string).FullName));
            Assert.That(TypeOf("NumberOfEmployees"), Is.EqualTo(typeof(long).FullName));
            Assert.That(TypeOf("AnnualRevenue"), Is.EqualTo(typeof(decimal).FullName));
            Assert.That(TypeOf("Founded__c"), Is.EqualTo(typeof(DateOnly).FullName));
            Assert.That(TypeOf("LastSeen__c"), Is.EqualTo(typeof(DateTime).FullName));
            Assert.That(TypeOf("OpenTime__c"), Is.EqualTo(typeof(TimeOnly).FullName));
            Assert.That(TypeOf("IsActive__c"), Is.EqualTo(typeof(bool).FullName));
            Assert.That(account.Columns.Single(e => e.Name == "IsActive__c").IsNullable, Is.False);
            Assert.That(account.Columns.Single(e => e.Name == "OwnerId").IsNullable, Is.True);
            Assert.That(account.Columns.Single(e => e.Name == "LastSeen__c").IsUtcInstant, Is.True);
            Assert.That(account.Columns.Single(e => e.Name == "Type").RawDbTypeName, Is.EqualTo("salesforce_picklist"));
        }
    }
}
