using Codeer.LowCode.Blazor.DataIO.Db.Definition;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Server
{
    /// <summary>列の種類 (describe の type から決める。値の .NET の型・SOQL のリテラル・使える比較がこれで決まる)。</summary>
    enum SalesforceColumnKind
    {
        /// <summary>string / textarea / phone / url / email / combobox / encryptedstring。</summary>
        String,
        /// <summary>レコードの Id (18 桁。大文字小文字を区別する)。</summary>
        Id,
        /// <summary>参照 (ほかのレコードの Id)。</summary>
        Reference,
        /// <summary>選択リスト (値は API 値)。並びと最小・最大は設定の順。</summary>
        Picklist,
        /// <summary>複数選択リスト (値は a;b の文字のまま)。</summary>
        MultiPicklist,
        /// <summary>チェックボックス。空にならない (親の無い行の親の項目だけ空)。</summary>
        Boolean,
        /// <summary>int / long。.NET では long。</summary>
        Integer,
        /// <summary>double / currency / percent。.NET では decimal。</summary>
        Number,
        Date,
        /// <summary>UTC の時点 (秒まで)。</summary>
        DateTime,
        Time,
    }

    /// <summary>選択リストの値 1 つ (describe の picklistValues の要素)。</summary>
    sealed class SalesforcePicklistValue
    {
        /// <summary>API 値。</summary>
        public string Value { get; set; } = string.Empty;
        public string? Label { get; set; }
        public bool Active { get; set; }
        public bool DefaultValue { get; set; }
    }

    /// <summary>項目 1 つの定義 (describe の fields の要素のうち使うもの)。メタ情報のファイルにもこの形のまま書く。</summary>
    sealed class SalesforceColumnDefinition
    {
        /// <summary>項目の API 名 (モジュールの DbColumn)。</summary>
        public string Name { get; set; } = string.Empty;
        public string? Label { get; set; }
        /// <summary>describe の type そのまま。</summary>
        public string Type { get; set; } = string.Empty;
        public int Length { get; set; }
        public int Precision { get; set; }
        public int Scale { get; set; }
        public int Digits { get; set; }
        public bool Nillable { get; set; }
        public bool Createable { get; set; }
        public bool Updateable { get; set; }
        public bool Calculated { get; set; }
        public bool AutoNumber { get; set; }
        public bool DefaultedOnCreate { get; set; }
        public bool Filterable { get; set; }
        public bool Sortable { get; set; }
        public bool Groupable { get; set; }
        public bool Aggregatable { get; set; }
        /// <summary>参照先のオブジェクト。複数なら多態の参照。参照でなければ null。</summary>
        public List<string>? ReferenceTo { get; set; }
        /// <summary>親への関係名 (SOQL のドット記法に書く名前)。</summary>
        public string? RelationshipName { get; set; }
        /// <summary>選択リストの値 (設定の順。有効でないものも持つ)。選択リストでなければ null。</summary>
        public List<SalesforcePicklistValue>? PicklistValues { get; set; }
        public bool RestrictedPicklist { get; set; }
        public bool NameField { get; set; }
        public bool ExternalId { get; set; }
        public bool Unique { get; set; }
        public bool CaseSensitive { get; set; }
        public string? CompoundFieldName { get; set; }
        public string? ExtraTypeInfo { get; set; }
        public bool HtmlFormatted { get; set; }

        SalesforceColumnKind? _kind;

        [JsonIgnore]
        public SalesforceColumnKind Kind => _kind ??= SalesforceTableDefinition.GetKind(Type) ?? SalesforceColumnKind.String;

        /// <summary>値が文字の列か。</summary>
        [JsonIgnore]
        public bool IsText => Kind is SalesforceColumnKind.String or SalesforceColumnKind.Id or SalesforceColumnKind.Reference or SalesforceColumnKind.Picklist or SalesforceColumnKind.MultiPicklist;

        /// <summary>
        /// メモリで値を比べるときに大文字小文字を区別しないか。SOQL の文字の = / LIKE / IN は区別しない (describe の caseSensitive の列と Id・参照は区別する)。
        /// 実行ユーザーのロケールの規則 (全角半角・かななど) までは再現しない。
        /// </summary>
        [JsonIgnore]
        public bool IgnoreCase => Kind is SalesforceColumnKind.String or SalesforceColumnKind.Picklist or SalesforceColumnKind.MultiPicklist && !CaseSensitive;

        /// <summary>メモリで値を比べるときの文字の比べ方。</summary>
        [JsonIgnore]
        public StringComparer TextComparer => IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        /// <summary>参照先がちょうど 1 つならそのオブジェクト。多態の参照・参照でなければ null。</summary>
        [JsonIgnore]
        public string? SingleReferenceTo => Kind == SalesforceColumnKind.Reference && ReferenceTo is { Count: 1 } ? ReferenceTo[0] : null;
    }

    /// <summary>
    /// 表 (Salesforce のオブジェクト) 1 つの定義。describe の応答から作り、メタ情報のファイルにこの形のまま書く。
    /// </summary>
    sealed class SalesforceTableDefinition
    {
        internal const string IdColumn = "Id";

        /// <summary>オブジェクトの API 名 (モジュールの DbTable)。</summary>
        public string Name { get; set; } = string.Empty;
        public string? Label { get; set; }
        public bool Custom { get; set; }
        public bool Createable { get; set; }
        public bool Updateable { get; set; }
        public bool Deletable { get; set; }
        public List<SalesforceColumnDefinition> Fields { get; set; } = new();

        /// <summary>
        /// ファイル (Salesforce Files) を付けられるオブジェクトか (メタ情報の更新のとき、ContentDocumentLink の LinkedEntityId の参照先に入っていた)。
        /// true なら表の定義に疑似の列 Files が足される (<see cref="HasFilesColumn"/>)。
        /// </summary>
        public bool Files { get; set; }

        /// <summary>疑似の列 Files を持つか。同じ名前の実の項目があるオブジェクトには足さない (実の項目が勝つ)。</summary>
        [JsonIgnore]
        public bool HasFilesColumn => Files && !Fields.Any(e => string.Equals(e.Name, SalesforceFiles.ColumnName, StringComparison.OrdinalIgnoreCase));

        Dictionary<string, SalesforceColumnDefinition>? _byName;

        public SalesforceColumnDefinition? FindColumn(string name)
        {
            //定義は作ったあと書き換えない (読む側はロックなしで使う)。同時に作っても同じ内容になる
            var byName = _byName;
            if (byName == null)
            {
                byName = new Dictionary<string, SalesforceColumnDefinition>(StringComparer.Ordinal);
                foreach (var field in Fields) byName.TryAdd(field.Name, field);
                _byName = byName;
            }
            return byName.GetValueOrDefault(name);
        }

        /// <param name="name">本体に返す表の名前 (求められた名前)。</param>
        public DbTableDefinition ToTableDefinition(string? name = null)
        {
            var table = new DbTableDefinition { Name = name ?? Name };
            foreach (var column in Fields)
            {
                var netType = column.Kind switch
                {
                    SalesforceColumnKind.Boolean => typeof(bool),
                    SalesforceColumnKind.Integer => typeof(long),
                    SalesforceColumnKind.Number => typeof(decimal),
                    SalesforceColumnKind.Date => typeof(DateOnly),
                    SalesforceColumnKind.DateTime => typeof(DateTime),
                    SalesforceColumnKind.Time => typeof(TimeOnly),
                    _ => typeof(string),
                };
                table.Columns.Add(new DbColumnDefinition
                {
                    Name = column.Name,
                    NetTypeFullName = netType.FullName!,
                    //describe の type を印にする (デザイナが選択リスト・参照を見分けられる。SQL の DB の型名とは重ならない)
                    RawDbTypeName = RawTypePrefix + column.Type,
                    //必須の項目も null を許す列として見せる (必須は Salesforce が保存のときに確かめる)。チェックボックスだけは空にならない
                    IsNullable = column.Kind != SalesforceColumnKind.Boolean,
                    //Salesforce の日時は UTC の時点
                    IsUtcInstant = column.Kind == SalesforceColumnKind.DateTime,
                });
            }
            //ファイルの疑似の列 (実の項目ではない。値はファイルの一覧の JSON の文字。読む列と書く値にだけ使える)
            if (HasFilesColumn)
            {
                table.Columns.Add(new DbColumnDefinition
                {
                    Name = SalesforceFiles.ColumnName,
                    NetTypeFullName = typeof(string).FullName!,
                    RawDbTypeName = SalesforceFiles.RawTypeName,
                    IsNullable = true,
                });
            }
            return table;
        }

        /// <summary>本体の表の定義 (DbColumnDefinition.RawDbTypeName) での型の名前の頭 (後ろに describe の type が続く)。</summary>
        internal const string RawTypePrefix = "salesforce_";

        static readonly Regex UsableName = new(@"^[A-Za-z][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);

        /// <summary>
        /// SOQL にそのまま書ける名前か (英字で始まる英数字と _ だけ)。SOQL に名前の引用符は無いので、定義に入れるのはこの形の名前だけにする
        /// (SOQL に埋める名前は必ず定義のもの = 注入の防ぎ)。
        /// </summary>
        internal static bool IsUsableName(string? name) => !string.IsNullOrEmpty(name) && name.Length <= 255 && UsableName.IsMatch(name);

        /// <summary>describe の type → 列の種類。列にしない型 (base64・住所・位置情報など・知らない型) は null。</summary>
        internal static SalesforceColumnKind? GetKind(string type) => type switch
        {
            "id" => SalesforceColumnKind.Id,
            "reference" => SalesforceColumnKind.Reference,
            "string" or "textarea" or "phone" or "url" or "email" or "combobox" or "encryptedstring" => SalesforceColumnKind.String,
            "picklist" => SalesforceColumnKind.Picklist,
            "multipicklist" => SalesforceColumnKind.MultiPicklist,
            "boolean" => SalesforceColumnKind.Boolean,
            "int" or "long" => SalesforceColumnKind.Integer,
            "double" or "currency" or "percent" => SalesforceColumnKind.Number,
            "date" => SalesforceColumnKind.Date,
            "datetime" => SalesforceColumnKind.DateTime,
            "time" => SalesforceColumnKind.Time,
            _ => null,
        };

        // ---------------------------------------------------------------- describe

        /// <summary>
        /// describe の応答 1 つを定義にする。応答に無いキーは false / null として読む。
        /// 名前が SOQL に書けない項目・列にしない型の項目・Id の項目が無いオブジェクトは外す (オブジェクトは null)。
        /// </summary>
        internal static SalesforceTableDefinition? ParseDescribe(JsonElement describe)
        {
            if (describe.ValueKind != JsonValueKind.Object) return null;
            var name = GetString(describe, "name");
            if (!IsUsableName(name)) return null;
            var table = new SalesforceTableDefinition
            {
                Name = name!,
                Label = GetString(describe, "label"),
                Custom = GetBool(describe, "custom"),
                Createable = GetBool(describe, "createable"),
                Updateable = GetBool(describe, "updateable"),
                Deletable = GetBool(describe, "deletable"),
            };
            if (describe.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array)
            {
                foreach (var field in fields.EnumerateArray())
                {
                    if (field.ValueKind != JsonValueKind.Object) continue;
                    var fieldName = GetString(field, "name");
                    var type = GetString(field, "type") ?? string.Empty;
                    if (!IsUsableName(fieldName) || GetKind(type) == null || table.FindInFields(fieldName!)) continue;
                    var column = new SalesforceColumnDefinition
                    {
                        Name = fieldName!,
                        Label = GetString(field, "label"),
                        Type = type,
                        Length = GetInt(field, "length"),
                        Precision = GetInt(field, "precision"),
                        Scale = GetInt(field, "scale"),
                        Digits = GetInt(field, "digits"),
                        Nillable = GetBool(field, "nillable"),
                        Createable = GetBool(field, "createable"),
                        Updateable = GetBool(field, "updateable"),
                        Calculated = GetBool(field, "calculated"),
                        AutoNumber = GetBool(field, "autoNumber"),
                        DefaultedOnCreate = GetBool(field, "defaultedOnCreate"),
                        Filterable = GetBool(field, "filterable"),
                        Sortable = GetBool(field, "sortable"),
                        Groupable = GetBool(field, "groupable"),
                        Aggregatable = GetBool(field, "aggregatable"),
                        RelationshipName = GetString(field, "relationshipName"),
                        RestrictedPicklist = GetBool(field, "restrictedPicklist"),
                        NameField = GetBool(field, "nameField"),
                        ExternalId = GetBool(field, "externalId"),
                        Unique = GetBool(field, "unique"),
                        CaseSensitive = GetBool(field, "caseSensitive"),
                        CompoundFieldName = GetString(field, "compoundFieldName"),
                        ExtraTypeInfo = GetString(field, "extraTypeInfo"),
                        HtmlFormatted = GetBool(field, "htmlFormatted"),
                    };
                    if (field.TryGetProperty("referenceTo", out var referenceTo) && referenceTo.ValueKind == JsonValueKind.Array)
                    {
                        var targets = referenceTo.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
                        if (targets.Count != 0) column.ReferenceTo = targets;
                    }
                    if (column.Kind is SalesforceColumnKind.Picklist or SalesforceColumnKind.MultiPicklist &&
                        field.TryGetProperty("picklistValues", out var picklist) && picklist.ValueKind == JsonValueKind.Array)
                    {
                        column.PicklistValues = new();
                        foreach (var item in picklist.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.Object || GetString(item, "value") is not { } value) continue;
                            column.PicklistValues.Add(new SalesforcePicklistValue { Value = value, Label = GetString(item, "label"), Active = GetBool(item, "active"), DefaultValue = GetBool(item, "defaultValue") });
                        }
                    }
                    table.Fields.Add(column);
                }
            }
            return table.IsUsable() ? table : null;
        }

        bool FindInFields(string name) => Fields.Any(e => e.Name == name);

        /// <summary>扱える表か (Id の項目がある)。行は Id で指す。</summary>
        internal bool IsUsable() => Fields.Any(e => e.Name == IdColumn && e.Kind == SalesforceColumnKind.Id);

        internal static string? GetString(JsonElement element, string name)
            => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        internal static bool GetBool(JsonElement element, string name)
            => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

        static int GetInt(JsonElement element, string name)
            => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : 0;
    }
}
