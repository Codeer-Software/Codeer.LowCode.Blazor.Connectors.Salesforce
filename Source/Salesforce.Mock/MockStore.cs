using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Salesforce.Mock
{
    /// <summary>行 1 つ。Values のキーは項目の API 名 (定義の綴り)。数式の項目は持たない (読むときに計算する)。</summary>
    sealed class MockRow
    {
        public MockRow(MockObject obj, string id, long serial)
        {
            Object = obj;
            Id = id;
            Serial = serial;
            Values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["Id"] = id };
        }

        public MockObject Object { get; }
        public string Id { get; }
        public long Serial { get; }
        public Dictionary<string, object?> Values { get; set; }
    }

    /// <summary>書き込みの経路 (確かめることが違う)。</summary>
    enum MockWriteMode
    {
        /// <summary>API (POST / PATCH)。作成日時などを今の時刻にする。</summary>
        Api,
        /// <summary>初期データ・テストの AddRow。システム項目も書ける (書かなければ自動)。</summary>
        Seed,
        /// <summary>テストの SetValues。型だけ確かめ、時刻を進めない。</summary>
        Direct,
    }

    /// <summary>
    /// オブジェクトの定義と行 (メモリのコレクション)。SOQL の評価は <see cref="Soql.SoqlEngine"/>、HTTP は <see cref="MockSalesforce"/>。
    /// スレッドの排他は呼ぶ側 (MockSalesforce の lock)。
    /// </summary>
    sealed class MockStore
    {
        readonly Dictionary<string, MockObject> _objects = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<MockObject, List<MockRow>> _rows = new();
        readonly Dictionary<string, MockRow> _byId = new(StringComparer.Ordinal);
        readonly HashSet<string> _deleted = new(StringComparer.Ordinal);
        readonly Dictionary<MockObject, long> _serials = new();
        readonly Dictionary<MockField, long> _autoNumbers = new();
        long _rowSerial;

        public List<MockObject> Objects { get; } = new();
        public HashSet<string> LockedIds { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Keys { get; } = new(StringComparer.Ordinal);
        public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;
        public string? RunAsUserId { get; set; }

        public DateTime Now => MockValues.TruncateToSeconds(DateTime.SpecifyKind(Clock(), DateTimeKind.Utc));

        public void AddObject(MockObject obj)
        {
            Objects.Add(obj);
            _objects[obj.Name] = obj;
            _rows[obj] = new List<MockRow>();
        }

        public MockObject? FindObject(string name) => _objects.TryGetValue(name, out var obj) ? obj : null;

        public MockObject GetObject(string name) => FindObject(name) ?? throw new ArgumentException($"The object '{name}' does not exist.", nameof(name));

        public IReadOnlyList<MockRow> Rows(MockObject obj) => _rows[obj];

        public MockRow? FindRow(string id) => _byId.TryGetValue(id, out var row) ? row : null;

        public bool IsDeleted(string id) => _deleted.Contains(id);

        public MockObject? FindObjectByPrefix(string id) => id.Length < 3 ? null : Objects.FirstOrDefault(e => string.Equals(e.KeyPrefix, id[..3], StringComparison.Ordinal));

        public string AllocateId(MockObject obj)
        {
            var next = _serials.GetValueOrDefault(obj) + 1;
            _serials[obj] = next;
            return MockValues.NewId(obj.KeyPrefix, next);
        }

        // ---------------------------------------------------------------- 読む

        /// <summary>列の値 (数式の項目は計算する)。</summary>
        public object? GetValue(MockRow row, MockField field)
        {
            if (field.Formula is { } formula) return Evaluate(row, field, formula);
            return row.Values.TryGetValue(field.Name, out var value) ? value : null;
        }

        object? Evaluate(MockRow row, MockField field, MockFormula formula)
        {
            var sources = formula.Fields.Select(name => row.Object.FindField(name)!).ToList();
            switch (formula.Kind)
            {
                case "multiply":
                {
                    if (GetValue(row, sources[0]) is not decimal d) return null;
                    return Math.Round(d * formula.Factor, Math.Max(0, field.Scale), MidpointRounding.AwayFromZero);
                }
                case "product":
                {
                    var result = 1m;
                    foreach (var source in sources)
                    {
                        if (GetValue(row, source) is not decimal d) return null;
                        result *= d;
                    }
                    return Math.Round(result, Math.Max(0, field.Scale), MidpointRounding.AwayFromZero);
                }
                default:
                {
                    var parts = sources.Select(s => GetValue(row, s)).Where(v => v != null).Select(v => Convert.ToString(v, CultureInfo.InvariantCulture)).ToList();
                    return parts.Count == 0 ? null : string.Join(formula.Separator, parts);
                }
            }
        }

        /// <summary>行の全部の値 (数式の項目を含む・定義の順)。</summary>
        public IReadOnlyDictionary<string, object?> ToDictionary(MockRow row)
        {
            var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in row.Object.Fields)
            {
                if (field.Type == MockFieldType.Address) continue;
                result[field.Name] = GetValue(row, field);
            }
            return result;
        }

        // ---------------------------------------------------------------- 書く

        /// <summary>行を作る。values は型を変換済みの値。id を渡せばその Id で作る (初期データの前もって振った Id)。</summary>
        public MockRow Insert(MockObject obj, IReadOnlyList<(MockField Field, object? Value)> values, MockWriteMode mode, string? id = null, DateTime? seedTime = null, bool checkReferences = true)
        {
            var row = new MockRow(obj, id ?? AllocateId(obj), ++_rowSerial);
            var given = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (field, value) in values)
            {
                row.Values[field.Name] = value;
                given.Add(field.Name);
            }
            var now = mode == MockWriteMode.Api ? Now : seedTime ?? Now;
            foreach (var field in obj.Fields)
            {
                if (given.Contains(field.Name) || field.Calculated || field.Type == MockFieldType.Id || field.Type == MockFieldType.Address) continue;
                row.Values[field.Name] = DefaultValue(field, now);
            }
            CheckRequired(row, obj.Fields.Where(f => f.Type != MockFieldType.Address));
            if (checkReferences) CheckReferences(row, obj.Fields);
            CheckUnique(row, obj.Fields);
            _rows[obj].Add(row);
            _byId[row.Id] = row;
            return row;
        }

        object? DefaultValue(MockField field, DateTime now)
        {
            if (field.IsSystem)
            {
                return field.Name switch
                {
                    "CreatedDate" or "LastModifiedDate" or "SystemModstamp" => now,
                    "CreatedById" or "LastModifiedById" => RunAsUserId,
                    _ => null,
                };
            }
            if (field.Type == MockFieldType.Boolean) return field.DefaultBoolean ?? false;
            if (field.AutoNumberFormat != null)
            {
                var next = _autoNumbers.GetValueOrDefault(field) + 1;
                _autoNumbers[field] = next;
                return FormatAutoNumber(field.AutoNumberFormat, next);
            }
            if (field.Type == MockFieldType.Picklist) return field.PicklistValues.FirstOrDefault(e => e.Active && e.DefaultValue)?.Value;
            if (field.Type == MockFieldType.Reference && field.DefaultedOnCreate && field.ReferenceTo.Contains("User", StringComparer.OrdinalIgnoreCase)) return RunAsUserId;
            return null;
        }

        static readonly Regex AutoNumberPattern = new(@"\{(0+)\}", RegexOptions.CultureInvariant);

        static string FormatAutoNumber(string format, long n)
            => AutoNumberPattern.Replace(format, m => n.ToString(new string('0', m.Groups[1].Length), CultureInfo.InvariantCulture));

        /// <summary>行を更新する (values は型を変換済み)。</summary>
        public void Update(MockRow row, IReadOnlyList<(MockField Field, object? Value)> values, MockWriteMode mode)
        {
            if (mode == MockWriteMode.Api && LockedIds.Contains(row.Id))
                throw new MockApiException(400, "UNABLE_TO_LOCK_ROW", $"unable to obtain exclusive access to this record or 1 records: {row.Id}");
            var original = row.Values;
            var updated = new Dictionary<string, object?>(original, StringComparer.OrdinalIgnoreCase);
            foreach (var (field, value) in values) updated[field.Name] = value;
            if (mode == MockWriteMode.Api)
            {
                var now = Now;
                if (row.Object.FindField("LastModifiedDate") is { IsSystem: true }) updated["LastModifiedDate"] = now;
                if (row.Object.FindField("SystemModstamp") is { IsSystem: true }) updated["SystemModstamp"] = now;
                if (row.Object.FindField("LastModifiedById") is { IsSystem: true }) updated["LastModifiedById"] = RunAsUserId;
            }
            row.Values = updated;
            try
            {
                if (mode != MockWriteMode.Direct)
                {
                    CheckRequired(row, values.Select(e => e.Field));
                    CheckReferences(row, values.Select(e => e.Field));
                    CheckUnique(row, values.Select(e => e.Field));
                }
            }
            catch
            {
                row.Values = original;
                throw;
            }
        }

        /// <summary>行を消す。この行を指す参照は、null を許す参照なら空にし、許さない参照 (主従) なら子の行も消す。</summary>
        public void Delete(MockRow row, bool checkLock)
        {
            if (checkLock && LockedIds.Contains(row.Id))
                throw new MockApiException(400, "UNABLE_TO_LOCK_ROW", $"unable to obtain exclusive access to this record or 1 records: {row.Id}");
            if (!_byId.Remove(row.Id)) return;
            _rows[row.Object].Remove(row);
            _deleted.Add(row.Id);
            foreach (var obj in Objects)
            {
                var references = obj.Fields.Where(f => f.Type == MockFieldType.Reference && !f.IsSystem).ToList();
                if (references.Count == 0) continue;
                foreach (var child in _rows[obj].ToList())
                {
                    foreach (var field in references)
                    {
                        if (!string.Equals(child.Values.GetValueOrDefault(field.Name) as string, row.Id, StringComparison.Ordinal)) continue;
                        if (field.Nillable) child.Values[field.Name] = null;
                        else Delete(child, checkLock: false);
                    }
                }
            }
        }

        public void Clear(MockObject obj)
        {
            foreach (var row in _rows[obj].ToList()) Delete(row, checkLock: false);
        }

        void CheckRequired(MockRow row, IEnumerable<MockField> fields)
        {
            var missing = fields.Where(f => !f.Nillable && !f.IsSystem && !f.Calculated && f.Type != MockFieldType.Boolean && f.Type != MockFieldType.Id && GetValue(row, f) == null)
                .Select(f => f.Name).Distinct().ToArray();
            if (missing.Length > 0) throw new MockApiException(400, "REQUIRED_FIELD_MISSING", $"Required fields are missing: [{string.Join(", ", missing)}]", missing);
        }

        public void CheckReferences(MockRow row, IEnumerable<MockField> fields)
        {
            foreach (var field in fields.Distinct())
            {
                if (field.Type != MockFieldType.Reference || field.Calculated) continue;
                if (row.Values.GetValueOrDefault(field.Name) is not string id) continue;
                CheckReference(field, id);
            }
        }

        void CheckReference(MockField field, string id)
        {
            var target = FindRow(id);
            if (target != null && field.ReferenceTo.Contains(target.Object.Name, StringComparer.OrdinalIgnoreCase)) return;
            var prefixObject = FindObjectByPrefix(id);
            if (target != null || prefixObject == null || !field.ReferenceTo.Contains(prefixObject.Name, StringComparer.OrdinalIgnoreCase))
                throw new MockApiException(400, "FIELD_INTEGRITY_EXCEPTION", $"field integrity exception: unknown (id value of incorrect type): {field.Name}", field.Name);
            throw new MockApiException(400, "INVALID_CROSS_REFERENCE_KEY", $"invalid cross reference id: {field.Name}", field.Name);
        }

        void CheckUnique(MockRow row, IEnumerable<MockField> fields)
        {
            foreach (var field in fields.Distinct())
            {
                if (!field.Unique) continue;
                var value = GetValue(row, field);
                if (value == null) continue;
                var other = _rows[row.Object].FirstOrDefault(r => !ReferenceEquals(r, row) && GetValue(r, field) is { } v && MockValues.AreEqual(field, v, value));
                if (other != null)
                    throw new MockApiException(400, "DUPLICATE_VALUE", $"duplicate value found: {field.Name} duplicates value on record with id: {other.Id}", field.Name);
            }
        }

        // ---------------------------------------------------------------- 定義の読み込み (mock-data.json)

        static readonly HashSet<string> ObjectKeys = new(StringComparer.Ordinal)
        {
            "label", "labelPlural", "keyPrefix", "custom", "createable", "updateable", "deletable", "queryable", "layoutable", "searchable",
            "customSetting", "deprecatedAndHidden", "associateEntityType", "associateParentEntity", "systemFields", "fields",
        };

        static readonly HashSet<string> FieldKeys = new(StringComparer.Ordinal)
        {
            "type", "label", "length", "precision", "scale", "digits", "nillable", "createable", "updateable", "defaultedOnCreate", "filterable", "sortable",
            "groupable", "aggregatable", "referenceTo", "relationshipName", "picklistValues", "restrictedPicklist", "nameField", "externalId", "unique",
            "caseSensitive", "compoundFieldName", "extraTypeInfo", "htmlFormatted", "defaultValue", "formula", "autoNumber",
        };

        static readonly Dictionary<string, MockFieldType> TypeNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = MockFieldType.Id, ["reference"] = MockFieldType.Reference, ["string"] = MockFieldType.String, ["picklist"] = MockFieldType.Picklist,
            ["multipicklist"] = MockFieldType.MultiPicklist, ["textarea"] = MockFieldType.TextArea, ["phone"] = MockFieldType.Phone, ["url"] = MockFieldType.Url,
            ["email"] = MockFieldType.Email, ["combobox"] = MockFieldType.Combobox, ["encryptedstring"] = MockFieldType.EncryptedString,
            ["boolean"] = MockFieldType.Boolean, ["int"] = MockFieldType.Int, ["long"] = MockFieldType.Long, ["double"] = MockFieldType.Double,
            ["currency"] = MockFieldType.Currency, ["percent"] = MockFieldType.Percent, ["date"] = MockFieldType.Date, ["datetime"] = MockFieldType.DateTime,
            ["time"] = MockFieldType.Time, ["address"] = MockFieldType.Address,
        };

        static readonly Regex ApiName = new(@"^[A-Za-z][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);

        /// <summary>mock-data.json の objects と records を読む。誤りは InvalidDataException。</summary>
        public static MockStore Load(JsonElement root, string? runAsUserKey, DateTime baseTime)
        {
            var store = new MockStore();
            if (!root.TryGetProperty("objects", out var objects) || objects.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("mock data: 'objects' (オブジェクトの定義) がありません。");
            var hasUser = objects.EnumerateObject().Any(e => e.Name == "User");
            foreach (var property in objects.EnumerateObject()) store.AddObject(ReadObject(property.Name, property.Value, hasUser));
            Validate(store);
            if (root.TryGetProperty("records", out var records)) store.LoadRecords(records, runAsUserKey, baseTime);
            return store;
        }

        static MockObject ReadObject(string name, JsonElement e, bool hasUser)
        {
            string Where() => $"オブジェクト '{name}'";
            if (!ApiName.IsMatch(name)) throw new InvalidDataException($"mock data: {Where()}: 名前は英数字と _ にしてください。");
            if (e.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"mock data: {Where()} はオブジェクトにしてください。");
            foreach (var p in e.EnumerateObject())
            {
                if (!ObjectKeys.Contains(p.Name)) throw new InvalidDataException($"mock data: {Where()}: 知らないキー '{p.Name}'。");
            }
            var label = GetString(e, "label") ?? name;
            var obj = new MockObject
            {
                Name = name,
                Label = label,
                LabelPlural = GetString(e, "labelPlural") ?? label,
                KeyPrefix = GetString(e, "keyPrefix") ?? throw new InvalidDataException($"mock data: {Where()}: keyPrefix (3 文字) がありません。"),
                Custom = GetBool(e, "custom") ?? name.EndsWith("__c", StringComparison.Ordinal),
                Createable = GetBool(e, "createable") ?? true,
                Updateable = GetBool(e, "updateable") ?? true,
                Deletable = GetBool(e, "deletable") ?? true,
                Queryable = GetBool(e, "queryable") ?? true,
                Layoutable = GetBool(e, "layoutable") ?? true,
                Searchable = GetBool(e, "searchable") ?? true,
                CustomSetting = GetBool(e, "customSetting") ?? false,
                DeprecatedAndHidden = GetBool(e, "deprecatedAndHidden") ?? false,
                AssociateEntityType = GetString(e, "associateEntityType"),
                AssociateParentEntity = GetString(e, "associateParentEntity"),
            };
            if (obj.KeyPrefix.Length != 3 || !obj.KeyPrefix.All(char.IsAsciiLetterOrDigit)) throw new InvalidDataException($"mock data: {Where()}: keyPrefix は英数字 3 文字にしてください。");
            var systemFields = GetBool(e, "systemFields") ?? true;

            obj.Fields.Add(new MockField
            {
                Name = "Id", Label = $"{label} ID", Type = MockFieldType.Id, Length = 18, Nillable = false, Createable = false, Updateable = false,
                DefaultedOnCreate = true, IsSystem = true, Aggregatable = true,
            });
            if (e.TryGetProperty("fields", out var fields))
            {
                if (fields.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"mock data: {Where()}: fields はオブジェクトにしてください。");
                foreach (var p in fields.EnumerateObject()) obj.Fields.Add(ReadField(obj, p.Name, p.Value));
            }
            if (systemFields)
            {
                void AddSystem(MockField field)
                {
                    if (obj.FindField(field.Name) != null) throw new InvalidDataException($"mock data: {Where()}: '{field.Name}' はモックが足すシステム項目です (systemFields: false にすれば自分で書けます)。");
                    field.IsSystem = true;
                    field.Nillable = false;
                    field.Createable = false;
                    field.Updateable = false;
                    field.DefaultedOnCreate = true;
                    obj.Fields.Add(field);
                }
                AddSystem(new MockField { Name = "CreatedDate", Label = "作成日", Type = MockFieldType.DateTime, Groupable = false });
                if (hasUser) AddSystem(new MockField { Name = "CreatedById", Label = "作成者 ID", Type = MockFieldType.Reference, Length = 18, ReferenceTo = { "User" }, RelationshipName = "CreatedBy" });
                AddSystem(new MockField { Name = "LastModifiedDate", Label = "最終更新日", Type = MockFieldType.DateTime, Groupable = false });
                if (hasUser) AddSystem(new MockField { Name = "LastModifiedById", Label = "最終更新者 ID", Type = MockFieldType.Reference, Length = 18, ReferenceTo = { "User" }, RelationshipName = "LastModifiedBy" });
                AddSystem(new MockField { Name = "SystemModstamp", Label = "System Modstamp", Type = MockFieldType.DateTime, Groupable = false });
            }
            return obj;
        }

        static MockField ReadField(MockObject obj, string name, JsonElement e)
        {
            string Where() => $"項目 '{obj.Name}.{name}'";
            if (!ApiName.IsMatch(name)) throw new InvalidDataException($"mock data: {Where()}: 名前は英数字と _ にしてください。");
            if (string.Equals(name, "Id", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"mock data: {Where()}: Id はモックが足します。");
            if (obj.FindField(name) != null) throw new InvalidDataException($"mock data: {Where()} が 2 つあります。");
            if (e.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"mock data: {Where()} はオブジェクトにしてください。");
            foreach (var p in e.EnumerateObject())
            {
                if (!FieldKeys.Contains(p.Name)) throw new InvalidDataException($"mock data: {Where()}: 知らないキー '{p.Name}'。");
            }
            var typeName = GetString(e, "type") ?? throw new InvalidDataException($"mock data: {Where()}: type がありません。");
            if (!TypeNames.TryGetValue(typeName, out var type) || type == MockFieldType.Id) throw new InvalidDataException($"mock data: {Where()}: 知らない type '{typeName}'。");

            var field = new MockField { Name = name, Label = GetString(e, "label") ?? name, Type = type, Custom = name.EndsWith("__c", StringComparison.Ordinal) };
            field.Length = GetInt(e, "length") ?? type switch
            {
                MockFieldType.String or MockFieldType.TextArea or MockFieldType.Picklist or MockFieldType.Url or MockFieldType.Combobox => 255,
                MockFieldType.MultiPicklist => 4099,
                MockFieldType.Phone => 40,
                MockFieldType.Email => 80,
                MockFieldType.EncryptedString => 175,
                MockFieldType.Reference => 18,
                _ => 0,
            };
            if (field.IsNumeric && type is not (MockFieldType.Int or MockFieldType.Long))
            {
                field.Precision = GetInt(e, "precision") ?? 18;
                field.Scale = GetInt(e, "scale") ?? 2;
            }
            field.Digits = GetInt(e, "digits") ?? type switch { MockFieldType.Int => 9, MockFieldType.Long => 18, _ => 0 };

            if (e.TryGetProperty("formula", out var formula))
            {
                field.Formula = new MockFormula
                {
                    Kind = GetString(formula, "kind") ?? "multiply",
                    Fields = formula.TryGetProperty("fields", out var fs) && fs.ValueKind == JsonValueKind.Array ? fs.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList() : new List<string>(),
                    Factor = formula.TryGetProperty("factor", out var factor) && factor.ValueKind == JsonValueKind.Number ? factor.GetDecimal() : 1,
                    Separator = GetString(formula, "separator") ?? " ",
                };
                if (field.Formula.Kind is not ("multiply" or "product" or "concat") || field.Formula.Fields.Count == 0)
                    throw new InvalidDataException($"mock data: {Where()}: formula は {{\"kind\": \"multiply\" | \"product\" | \"concat\", \"fields\": [...]}} にしてください。");
            }
            field.AutoNumberFormat = GetString(e, "autoNumber");
            var readOnly = field.Calculated || field.AutoNumber;

            var longText = type == MockFieldType.TextArea && field.Length > 255;
            field.Nillable = GetBool(e, "nillable") ?? (type != MockFieldType.Boolean && !field.AutoNumber);
            field.Createable = GetBool(e, "createable") ?? !readOnly;
            field.Updateable = GetBool(e, "updateable") ?? !readOnly;
            field.DefaultedOnCreate = GetBool(e, "defaultedOnCreate") ?? (type == MockFieldType.Boolean || field.AutoNumber);
            field.Filterable = GetBool(e, "filterable") ?? !(longText || type == MockFieldType.EncryptedString);
            field.Sortable = GetBool(e, "sortable") ?? (field.Filterable && type is not (MockFieldType.MultiPicklist or MockFieldType.Address));
            field.Groupable = GetBool(e, "groupable") ?? type switch
            {
                MockFieldType.Reference or MockFieldType.String or MockFieldType.Picklist or MockFieldType.Boolean or MockFieldType.Date or MockFieldType.Email
                    or MockFieldType.Phone or MockFieldType.Url or MockFieldType.Int or MockFieldType.Long or MockFieldType.Combobox => true,
                MockFieldType.TextArea => !longText,
                _ => false,
            };
            field.Aggregatable = GetBool(e, "aggregatable") ?? !(longText || type is MockFieldType.Boolean or MockFieldType.MultiPicklist or MockFieldType.Time
                or MockFieldType.Address or MockFieldType.EncryptedString);
            if (e.TryGetProperty("referenceTo", out var referenceTo))
            {
                field.ReferenceTo = referenceTo.ValueKind == JsonValueKind.Array
                    ? referenceTo.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList()
                    : new List<string> { referenceTo.GetString() ?? string.Empty };
            }
            field.RelationshipName = GetString(e, "relationshipName");
            if (e.TryGetProperty("picklistValues", out var picklist))
            {
                foreach (var item in picklist.EnumerateArray())
                {
                    field.PicklistValues.Add(item.ValueKind == JsonValueKind.String
                        ? new MockPicklistValue { Value = item.GetString()!, Label = item.GetString()! }
                        : new MockPicklistValue
                        {
                            Value = GetString(item, "value") ?? throw new InvalidDataException($"mock data: {Where()}: picklistValues の value がありません。"),
                            Label = GetString(item, "label") ?? GetString(item, "value")!,
                            Active = GetBool(item, "active") ?? true,
                            DefaultValue = GetBool(item, "defaultValue") ?? false,
                        });
                }
            }
            field.RestrictedPicklist = GetBool(e, "restrictedPicklist") ?? false;
            field.NameField = GetBool(e, "nameField") ?? false;
            field.ExternalId = GetBool(e, "externalId") ?? false;
            field.Unique = GetBool(e, "unique") ?? false;
            field.CaseSensitive = GetBool(e, "caseSensitive") ?? false;
            field.CompoundFieldName = GetString(e, "compoundFieldName");
            field.ExtraTypeInfo = GetString(e, "extraTypeInfo") ?? (longText ? "plaintextarea" : null);
            field.HtmlFormatted = GetBool(e, "htmlFormatted") ?? false;
            if (type == MockFieldType.Boolean) field.DefaultBoolean = GetBool(e, "defaultValue") ?? false;
            else if (e.TryGetProperty("defaultValue", out _)) throw new InvalidDataException($"mock data: {Where()}: defaultValue は boolean の項目だけに書けます (選択リストは picklistValues の defaultValue)。");
            if (type == MockFieldType.Reference && field.ReferenceTo.Count == 0) throw new InvalidDataException($"mock data: {Where()}: referenceTo がありません。");
            return field;
        }

        static void Validate(MockStore store)
        {
            foreach (var obj in store.Objects)
            {
                if (store.Objects.Count(e => e.KeyPrefix == obj.KeyPrefix) > 1) throw new InvalidDataException($"mock data: keyPrefix '{obj.KeyPrefix}' が重なっています。");
                foreach (var field in obj.Fields)
                {
                    foreach (var target in field.ReferenceTo)
                    {
                        if (store.FindObject(target) == null) throw new InvalidDataException($"mock data: 項目 '{obj.Name}.{field.Name}' の referenceTo '{target}' がありません。");
                    }
                    if (field.RelationshipName != null && obj.Fields.Count(f => string.Equals(f.RelationshipName, field.RelationshipName, StringComparison.OrdinalIgnoreCase)) > 1)
                        throw new InvalidDataException($"mock data: '{obj.Name}' の関係名 '{field.RelationshipName}' が重なっています。");
                    if (field.Formula != null)
                    {
                        foreach (var source in field.Formula.Fields)
                        {
                            var s = obj.FindField(source) ?? throw new InvalidDataException($"mock data: 項目 '{obj.Name}.{field.Name}' の formula の '{source}' がありません。");
                            if (s.Calculated) throw new InvalidDataException($"mock data: 項目 '{obj.Name}.{field.Name}' の formula に数式の項目 '{source}' は使えません。");
                            if (field.Formula.Kind != "concat" && !s.IsNumeric) throw new InvalidDataException($"mock data: 項目 '{obj.Name}.{field.Name}' の formula の '{source}' は数の項目にしてください。");
                        }
                    }
                }
            }
        }

        void LoadRecords(JsonElement records, string? runAsUserKey, DateTime baseTime)
        {
            if (records.ValueKind != JsonValueKind.Object) throw new InvalidDataException("mock data: 'records' はオブジェクトにしてください。");
            // 1 回目: Id を振り、$key を覚える (後ろの行を指す参照のため)
            var pending = new List<(MockObject Object, JsonElement Row, string Id, int Index)>();
            foreach (var property in records.EnumerateObject())
            {
                var obj = FindObject(property.Name) ?? throw new InvalidDataException($"mock data: records の '{property.Name}' はオブジェクトの定義にありません。");
                if (property.Value.ValueKind != JsonValueKind.Array) throw new InvalidDataException($"mock data: records の '{obj.Name}' は配列にしてください。");
                var index = 0;
                foreach (var row in property.Value.EnumerateArray())
                {
                    index++;
                    if (row.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"mock data: '{obj.Name}' の {index} 行目はオブジェクトにしてください。");
                    var id = AllocateId(obj);
                    if (row.TryGetProperty("$key", out var key))
                    {
                        var k = key.GetString() ?? string.Empty;
                        if (!Keys.TryAdd(k, id)) throw new InvalidDataException($"mock data: $key '{k}' が重なっています。");
                    }
                    pending.Add((obj, row, id, index));
                }
            }
            if (runAsUserKey != null)
            {
                RunAsUserId = Keys.TryGetValue(runAsUserKey, out var userId) ? userId : throw new InvalidDataException($"mock data: runAsUser の '{runAsUserKey}' は records の $key にありません。");
            }
            // 2 回目: 値を入れる (参照先の有無は全部入れてから)
            var n = 0;
            var inserted = new List<MockRow>();
            foreach (var (obj, row, id, index) in pending)
            {
                string Where() => $"'{obj.Name}' の {index} 行目";
                var values = new List<(MockField, object?)>();
                foreach (var p in row.EnumerateObject())
                {
                    if (p.Name == "$key") continue;
                    var field = obj.FindField(p.Name);
                    if (field == null || field.Calculated || field.Type is MockFieldType.Id or MockFieldType.Address)
                        throw new InvalidDataException($"mock data: {Where()}: '{p.Name}' は書ける項目ではありません。");
                    try
                    {
                        values.Add((field, ResolveSeedValue(field, p.Value)));
                    }
                    catch (MockApiException e)
                    {
                        throw new InvalidDataException($"mock data: {Where()}: {e.ErrorCode}: {e.Message}");
                    }
                }
                try
                {
                    inserted.Add(Insert(obj, values, MockWriteMode.Seed, id, baseTime.AddMinutes(n++), checkReferences: false));
                }
                catch (MockApiException e)
                {
                    throw new InvalidDataException($"mock data: {Where()} を入れられません: {e.ErrorCode}: {e.Message}");
                }
            }
            foreach (var row in inserted)
            {
                try
                {
                    CheckReferences(row, row.Object.Fields);
                }
                catch (MockApiException e)
                {
                    throw new InvalidDataException($"mock data: '{row.Object.Name}' の行 {row.Id} の参照: {e.ErrorCode}: {e.Message}");
                }
            }
        }

        /// <summary>初期データの値 ("@キー" は $key の行の Id)。</summary>
        public object? ResolveSeedValue(MockField field, JsonElement value)
        {
            if (field.IsIdLike && value.ValueKind == JsonValueKind.String && value.GetString() is { } s && s.StartsWith('@'))
                return Keys.TryGetValue(s[1..], out var id) ? id : throw new MockApiException(400, "INVALID_CROSS_REFERENCE_KEY", $"'{s}' は records の $key にありません。", field.Name);
            return MockValues.FromApiJson(field, value);
        }

        static string? GetString(JsonElement e, string name)
            => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        static bool? GetBool(JsonElement e, string name)
            => e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : null;

        static int? GetInt(JsonElement e, string name)
            => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;
    }
}
