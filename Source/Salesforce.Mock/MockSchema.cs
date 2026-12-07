namespace Salesforce.Mock
{
    /// <summary>項目の型 (describe の type)。</summary>
    public enum MockFieldType
    {
        Id, Reference, String, Picklist, MultiPicklist, TextArea, Phone, Url, Email, Combobox, EncryptedString,
        Boolean, Int, Long, Double, Currency, Percent, Date, DateTime, Time,
        /// <summary>複合項目 (住所)。describe には出すが、モックの照会・書き込みには使えない。</summary>
        Address,
    }

    /// <summary>選択リストの値 1 つ。</summary>
    public sealed class MockPicklistValue
    {
        public string Value { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public bool Active { get; set; } = true;
        public bool DefaultValue { get; set; }
    }

    /// <summary>
    /// 数式の項目の代わりの簡単な定義。multiply = 列 × 定数・product = 列 × 列・concat = 文字の列を区切りでつなぐ (null は飛ばす)。
    /// </summary>
    public sealed class MockFormula
    {
        public string Kind { get; set; } = "multiply";
        public List<string> Fields { get; set; } = new();
        public decimal Factor { get; set; } = 1;
        public string Separator { get; set; } = " ";

        /// <summary>describe の calculatedFormula に出す文字。</summary>
        public string ToFormulaText() => Kind switch
        {
            "multiply" => $"{Fields[0]} * {Factor.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            "product" => string.Join(" * ", Fields),
            _ => string.Join($" & \"{Separator}\" & ", Fields),
        };
    }

    /// <summary>項目 1 つの定義 (describe の fields[] の 1 要素)。テストで変えてよい (例: Filterable = false)。</summary>
    public sealed class MockField
    {
        public string Name { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public MockFieldType Type { get; set; }
        public int Length { get; set; }
        public int Precision { get; set; }
        public int Scale { get; set; }
        public int Digits { get; set; }
        public bool Nillable { get; set; } = true;
        public bool Createable { get; set; } = true;
        public bool Updateable { get; set; } = true;
        public bool DefaultedOnCreate { get; set; }
        public bool Filterable { get; set; } = true;
        public bool Sortable { get; set; } = true;
        public bool Groupable { get; set; } = true;
        public bool Aggregatable { get; set; } = true;
        public List<string> ReferenceTo { get; set; } = new();
        public string? RelationshipName { get; set; }
        public List<MockPicklistValue> PicklistValues { get; set; } = new();
        public bool RestrictedPicklist { get; set; }
        public bool NameField { get; set; }
        public bool ExternalId { get; set; }
        public bool Unique { get; set; }
        public bool CaseSensitive { get; set; }
        public string? CompoundFieldName { get; set; }
        public string? ExtraTypeInfo { get; set; }
        public bool HtmlFormatted { get; set; }
        public bool Custom { get; set; }

        /// <summary>boolean の既定値 (describe の defaultValue)。</summary>
        public bool? DefaultBoolean { get; set; }

        /// <summary>数式の代わりの定義 (あれば calculated)。</summary>
        public MockFormula? Formula { get; set; }

        /// <summary>自動採番の書式 (例 "D-{00000}")。あれば autoNumber。</summary>
        public string? AutoNumberFormat { get; set; }

        /// <summary>モックが足したシステム項目 (Id・CreatedDate など)。</summary>
        public bool IsSystem { get; set; }

        public bool Calculated => Formula != null;
        public bool AutoNumber => AutoNumberFormat != null;

        /// <summary>多態の参照 (referenceTo が 2 つ以上)。</summary>
        public bool IsPolymorphic => Type == MockFieldType.Reference && ReferenceTo.Count > 1;

        /// <summary>値を文字で持つ型。</summary>
        public bool IsText => Type is MockFieldType.Id or MockFieldType.Reference or MockFieldType.String or MockFieldType.Picklist or MockFieldType.MultiPicklist
            or MockFieldType.TextArea or MockFieldType.Phone or MockFieldType.Url or MockFieldType.Email or MockFieldType.Combobox or MockFieldType.EncryptedString;

        public bool IsNumeric => Type is MockFieldType.Int or MockFieldType.Long or MockFieldType.Double or MockFieldType.Currency or MockFieldType.Percent;

        public bool IsIdLike => Type is MockFieldType.Id or MockFieldType.Reference;

        /// <summary>LIKE を書ける型 (文字の型のうち Id・参照・選択リストを除く)。</summary>
        public bool IsLikeable => Type is MockFieldType.String or MockFieldType.TextArea or MockFieldType.Phone or MockFieldType.Url or MockFieldType.Email
            or MockFieldType.Combobox or MockFieldType.EncryptedString;

        /// <summary>文字の比較で大文字小文字を区別するか (Id・参照・caseSensitive の列)。</summary>
        public bool CompareOrdinal => IsIdLike || CaseSensitive;

        public string TypeName => Type switch
        {
            MockFieldType.MultiPicklist => "multipicklist",
            MockFieldType.TextArea => "textarea",
            MockFieldType.EncryptedString => "encryptedstring",
            MockFieldType.DateTime => "datetime",
            _ => Type.ToString().ToLowerInvariant(),
        };

        public string SoapType => Type switch
        {
            MockFieldType.Id or MockFieldType.Reference => "tns:ID",
            MockFieldType.Boolean => "xsd:boolean",
            MockFieldType.Int => "xsd:int",
            MockFieldType.Long => "xsd:long",
            MockFieldType.Double or MockFieldType.Currency or MockFieldType.Percent => "xsd:double",
            MockFieldType.Date => "xsd:date",
            MockFieldType.DateTime => "xsd:dateTime",
            MockFieldType.Time => "xsd:time",
            MockFieldType.Address => "urn:address",
            _ => "xsd:string",
        };

        /// <summary>選択リストの値の並び順 (設定の順)。リストに無い値は int.MaxValue。</summary>
        internal int PicklistIndex(string value)
        {
            for (var i = 0; i < PicklistValues.Count; i++)
            {
                if (string.Equals(PicklistValues[i].Value, value, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return int.MaxValue;
        }

        public override string ToString() => $"{Name} ({TypeName})";
    }

    /// <summary>オブジェクト 1 つの定義。</summary>
    public sealed class MockObject
    {
        public string Name { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string LabelPlural { get; set; } = string.Empty;
        public string KeyPrefix { get; set; } = string.Empty;
        public bool Custom { get; set; }
        public bool Createable { get; set; } = true;
        public bool Updateable { get; set; } = true;
        public bool Deletable { get; set; } = true;
        public bool Queryable { get; set; } = true;
        public bool Layoutable { get; set; } = true;
        public bool Searchable { get; set; } = true;
        public bool CustomSetting { get; set; }
        public bool DeprecatedAndHidden { get; set; }
        public string? AssociateEntityType { get; set; }
        public string? AssociateParentEntity { get; set; }
        public List<MockField> Fields { get; } = new();

        /// <summary>composite/batch の describe をこのステータスで失敗させる (null なら成功。テスト用)。</summary>
        public int? DescribeErrorStatus { get; set; }

        /// <summary>名前で項目を探す (大文字・小文字は区別しない)。</summary>
        public MockField? FindField(string name) => Fields.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>関係名で参照の項目を探す (大文字・小文字は区別しない)。</summary>
        public MockField? FindRelationship(string relationshipName)
            => Fields.FirstOrDefault(e => e.Type == MockFieldType.Reference && e.RelationshipName != null && string.Equals(e.RelationshipName, relationshipName, StringComparison.OrdinalIgnoreCase));

        public MockField IdField => Fields.First(e => e.Type == MockFieldType.Id);

        /// <summary>名前の項目 (nameField)。無ければ null。</summary>
        public MockField? NameFieldOrNull => Fields.FirstOrDefault(e => e.NameField);

        public override string ToString() => Name;
    }
}
