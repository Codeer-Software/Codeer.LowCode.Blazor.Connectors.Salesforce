using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Salesforce.Mock
{
    /// <summary>
    /// 値の変換と比較。モックの中の値は string (空でない) / bool / decimal / DateOnly / DateTime (UTC・秒まで) / TimeOnly (ミリ秒まで) / null。
    /// </summary>
    static class MockValues
    {
        public static readonly JsonDocumentOptions JsonOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

        // ---------------------------------------------------------------- Id

        const string ChecksumChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ012345";

        /// <summary>15 桁の Id の後ろに付ける 3 文字 (先頭 15 文字の大文字の位置を符号にしたもの。実物と同じ規則)。</summary>
        public static string Checksum(string id15)
        {
            var sb = new StringBuilder(3);
            for (var chunk = 0; chunk < 3; chunk++)
            {
                var flags = 0;
                for (var i = 0; i < 5; i++)
                {
                    var c = id15[chunk * 5 + i];
                    if (c >= 'A' && c <= 'Z') flags |= 1 << i;
                }
                sb.Append(ChecksumChars[flags]);
            }
            return sb.ToString();
        }

        /// <summary>15 桁なら 18 桁にし、18 桁はそのまま返す。Id の形でなければ null。大文字・小文字は変えない。</summary>
        public static string? NormalizeId(string? text)
        {
            if (text == null || (text.Length != 15 && text.Length != 18)) return null;
            foreach (var c in text)
            {
                if (!char.IsAsciiLetterOrDigit(c)) return null;
            }
            return text.Length == 15 ? text + Checksum(text) : text;
        }

        public static string NewId(string keyPrefix, long serial)
        {
            var id15 = keyPrefix + serial.ToString("D12", CultureInfo.InvariantCulture);
            return id15 + Checksum(id15);
        }

        // ---------------------------------------------------------------- 日時の文字

        static readonly Regex DateTimePattern = new(@"^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(\.\d{1,9})?(Z|[+-]\d{2}:?\d{2})$", RegexOptions.CultureInvariant);
        static readonly Regex TimePattern = new(@"^(\d{2}):(\d{2}):(\d{2})(\.\d{1,3})?Z?$", RegexOptions.CultureInvariant);

        /// <summary>ISO 8601 の日時 (Z・+09:00・+0900 の時差つき) を UTC の秒までにする。読めなければ null。</summary>
        public static DateTime? ParseDateTime(string text)
        {
            var m = DateTimePattern.Match(text);
            if (!m.Success) return null;
            var zone = m.Groups[8].Value;
            var normalized = $"{m.Groups[1].Value}-{m.Groups[2].Value}-{m.Groups[3].Value}T{m.Groups[4].Value}:{m.Groups[5].Value}:{m.Groups[6].Value}" +
                (zone == "Z" ? "+00:00" : zone.Length == 5 ? zone[..3] + ":" + zone[3..] : zone);
            if (!DateTimeOffset.TryParseExact(normalized, "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto)) return null;
            return TruncateToSeconds(dto.UtcDateTime);
        }

        public static TimeOnly? ParseTime(string text)
        {
            var m = TimePattern.Match(text);
            if (!m.Success) return null;
            var h = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var mi = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var s = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            if (h > 23 || mi > 59 || s > 59) return null;
            var ms = 0;
            if (m.Groups[4].Success) ms = int.Parse(m.Groups[4].Value[1..].PadRight(3, '0'), CultureInfo.InvariantCulture);
            return new TimeOnly(h, mi, s, ms);
        }

        public static DateOnly? ParseDate(string text)
            => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

        public static DateTime TruncateToSeconds(DateTime value)
            => new(value.Ticks - value.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);

        public static string FormatDateTime(DateTime value, bool suffixZ)
            => value.ToString("yyyy-MM-dd'T'HH:mm:ss.fff", CultureInfo.InvariantCulture) + (suffixZ ? "Z" : "+0000");

        public static string FormatTime(TimeOnly value) => value.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "Z";

        public static string FormatDate(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        /// <summary>小数の末尾の 0 を落とした文字 (指数表記にしない)。</summary>
        public static string FormatDecimal(decimal value) => value.ToString("0.############################", CultureInfo.InvariantCulture);

        /// <summary>指数表記 (例 1.39E8)。</summary>
        public static string FormatExponent(decimal value)
        {
            var abs = Math.Abs(value);
            var exponent = 0;
            while (abs >= 10) { abs /= 10; exponent++; }
            var mantissa = value < 0 ? -abs : abs;
            return FormatDecimal(mantissa) + "E" + exponent.ToString(CultureInfo.InvariantCulture);
        }

        // ---------------------------------------------------------------- JSON に書く

        public static void WriteJson(Utf8JsonWriter w, MockField field, object? value, SalesforceMockOptions options)
        {
            switch (value)
            {
                case null: w.WriteNullValue(); break;
                case string s: w.WriteStringValue(s); break;
                case bool b: w.WriteBooleanValue(b); break;
                case decimal d:
                    if (options.ExponentNumbers && field.Type is MockFieldType.Double or MockFieldType.Currency or MockFieldType.Percent && Math.Abs(d) >= 10_000_000m)
                        w.WriteRawValue(FormatExponent(d), skipInputValidation: true);
                    else
                        w.WriteRawValue(FormatDecimal(d), skipInputValidation: true);
                    break;
                case int i: w.WriteNumberValue(i); break;
                case DateOnly date: w.WriteStringValue(FormatDate(date)); break;
                case DateTime dt: w.WriteStringValue(FormatDateTime(dt, options.DateTimeSuffixZ)); break;
                case TimeOnly t: w.WriteStringValue(FormatTime(t)); break;
                default: w.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture)); break;
            }
        }

        // ---------------------------------------------------------------- 書き込みの値 (API の JSON)

        static MockApiException ParserError(MockField field, string kind, string valueText)
            => new(400, "JSON_PARSER_ERROR", $"Cannot deserialize instance of {field.TypeName} from {kind} value {valueText} or request may be missing a required field", field.Name);

        /// <summary>API の本文の JSON の値を、列の型の値にする (長さ・範囲・選択リストの確かめもする。参照先の有無は呼ぶ側)。</summary>
        public static object? FromApiJson(MockField field, JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Null)
            {
                if (field.Type == MockFieldType.Boolean)
                    throw new MockApiException(400, "INVALID_TYPE_ON_FIELD_IN_RECORD", $"{field.Label}: value not of required type: null", field.Name);
                return null;
            }
            switch (field.Type)
            {
                case MockFieldType.Boolean:
                    if (e.ValueKind == JsonValueKind.True) return true;
                    if (e.ValueKind == JsonValueKind.False) return false;
                    throw ParserError(field, KindName(e), e.GetRawText());
                case MockFieldType.Int:
                case MockFieldType.Long:
                case MockFieldType.Double:
                case MockFieldType.Currency:
                case MockFieldType.Percent:
                    if (e.ValueKind != JsonValueKind.Number) throw ParserError(field, KindName(e), e.GetRawText());
                    if (!e.TryGetDecimal(out var d)) throw OutOfRange(field, e.GetRawText());
                    return NormalizeNumber(field, d, e.GetRawText());
                default:
                    if (e.ValueKind != JsonValueKind.String) throw ParserError(field, KindName(e), e.GetRawText());
                    return FromText(field, e.GetString()!, e.GetRawText());
            }
        }

        static string KindName(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.String => "VALUE_STRING",
            JsonValueKind.Number => "VALUE_NUMBER",
            JsonValueKind.True => "VALUE_TRUE",
            JsonValueKind.False => "VALUE_FALSE",
            JsonValueKind.Array => "START_ARRAY",
            JsonValueKind.Object => "START_OBJECT",
            _ => "VALUE",
        };

        static MockApiException OutOfRange(MockField field, string text)
            => new(400, "NUMBER_OUTSIDE_VALID_RANGE", $"{field.Label}: value outside of valid range on numeric field: {text}", field.Name);

        /// <summary>数を列の桁に合わせる (整数の型は小数を断る・小数は scale で丸める・整数部の桁を超えたら NUMBER_OUTSIDE_VALID_RANGE)。</summary>
        public static decimal NormalizeNumber(MockField field, decimal d, string text)
        {
            int integerDigits;
            if (field.Type is MockFieldType.Int or MockFieldType.Long)
            {
                if (d != decimal.Truncate(d)) throw new MockApiException(400, "JSON_PARSER_ERROR", $"Cannot deserialize instance of {field.TypeName} from VALUE_NUMBER_FLOAT value {text} or request may be missing a required field", field.Name);
                integerDigits = field.Digits > 0 ? field.Digits : field.Type == MockFieldType.Int ? 9 : 18;
            }
            else
            {
                d = Math.Round(d, Math.Max(0, field.Scale), MidpointRounding.AwayFromZero);
                integerDigits = (field.Precision > 0 ? field.Precision : 18) - Math.Max(0, field.Scale);
            }
            var limit = 1m;
            for (var i = 0; i < integerDigits && limit < 1e27m; i++) limit *= 10;
            if (Math.Abs(d) >= limit) throw OutOfRange(field, text);
            return d;
        }

        static readonly Regex EmailPattern = new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.CultureInvariant);

        /// <summary>文字で書いた値を列の型の値にする (長さ 0 の文字は null)。</summary>
        public static object? FromText(MockField field, string text, string? raw = null)
        {
            raw ??= "\"" + text + "\"";
            if (text.Length == 0) return null;
            switch (field.Type)
            {
                case MockFieldType.Boolean:
                    if (string.Equals(text, "true", StringComparison.OrdinalIgnoreCase)) return true;
                    if (string.Equals(text, "false", StringComparison.OrdinalIgnoreCase)) return false;
                    throw ParserError(field, "VALUE_STRING", raw);
                case MockFieldType.Int:
                case MockFieldType.Long:
                case MockFieldType.Double:
                case MockFieldType.Currency:
                case MockFieldType.Percent:
                    if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) throw ParserError(field, "VALUE_STRING", raw);
                    return NormalizeNumber(field, d, text);
                case MockFieldType.Date:
                    return ParseDate(text) ?? throw ParserError(field, "VALUE_STRING", raw);
                case MockFieldType.DateTime:
                    return ParseDateTime(text) ?? throw ParserError(field, "VALUE_STRING", raw);
                case MockFieldType.Time:
                    return ParseTime(text) ?? throw ParserError(field, "VALUE_STRING", raw);
                case MockFieldType.Id:
                case MockFieldType.Reference:
                    return NormalizeId(text) ?? throw new MockApiException(400, "MALFORMED_ID", $"{field.Label}: id value of incorrect type: {text}", field.Name);
                case MockFieldType.Address:
                    throw new MockApiException(400, "INVALID_FIELD_FOR_INSERT_UPDATE", $"Unable to create/update fields: {field.Name}. Please check the security settings of this field and verify that it is read/write for your profile or permission set.", field.Name);
                case MockFieldType.Picklist:
                    if (field.RestrictedPicklist && !field.PicklistValues.Any(e => e.Active && e.Value == text)) throw BadPicklist(field, text);
                    break;
                case MockFieldType.MultiPicklist:
                    text = NormalizeMultiPicklist(field, text, check: true);
                    if (text.Length == 0) return null;
                    break;
                case MockFieldType.Email:
                    if (!EmailPattern.IsMatch(text)) throw new MockApiException(400, "INVALID_EMAIL_ADDRESS", $"{field.Label}: invalid email address: {text}", field.Name);
                    break;
            }
            if (field.Length > 0 && text.Length > field.Length)
                throw new MockApiException(400, "STRING_TOO_LONG", $"{field.Label}: data value too large: {Shorten(text)} (max length={field.Length.ToString(CultureInfo.InvariantCulture)})", field.Name);
            return text;
        }

        static string Shorten(string text) => text.Length <= 40 ? text : text[..40] + "...";

        static MockApiException BadPicklist(MockField field, string value)
            => new(400, "INVALID_OR_NULL_FOR_RESTRICTED_PICKLIST", $"{field.Label}: bad value for restricted picklist field: {value}", field.Name);

        /// <summary>
        /// 複数選択リストの値を設定の順にそろえる (値の前後の空白は除く)。check (保存) なら制限つきのリストの外の値を断り、重なりは残す (実物は "a;a" をそのまま保存した)。
        /// 比べるとき (check でない) は重なりを除く (実物で "a;a" と "a" が等しいかは確かめていない)。
        /// </summary>
        public static string NormalizeMultiPicklist(MockField field, string text, bool check)
        {
            var parts = text.Split(';').Select(e => e.Trim()).Where(e => e.Length > 0).ToList();
            if (check && field.RestrictedPicklist)
            {
                foreach (var p in parts)
                {
                    if (!field.PicklistValues.Any(e => e.Active && e.Value == p)) throw BadPicklist(field, p);
                }
            }
            var values = new List<string>();
            foreach (var p in parts)
            {
                if (check || !values.Any(e => string.Equals(e, p, StringComparison.OrdinalIgnoreCase))) values.Add(p);
            }
            return string.Join(";", values.Select((v, i) => (v, i)).OrderBy(e => field.PicklistIndex(e.v)).ThenBy(e => e.i).Select(e => e.v));
        }

        // ---------------------------------------------------------------- 書き込みの値 (テストの .NET の値)

        /// <summary>テストから渡した .NET の値を列の型の値にする。</summary>
        public static object? FromClr(MockField field, object? value)
        {
            switch (value)
            {
                case null: return field.Type == MockFieldType.Boolean ? false : null;
                case string s: return FromText(field, s);
                case JsonElement e: return FromApiJson(field, e);
            }
            if (field.Type == MockFieldType.Boolean)
            {
                if (value is bool b) return b;
                throw new MockApiException(400, "JSON_PARSER_ERROR", $"'{field.Name}' needs a bool.", field.Name);
            }
            if (field.IsNumeric)
            {
                try
                {
                    var d = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                    return NormalizeNumber(field, d, Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
                }
                catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
                {
                    throw new MockApiException(400, "JSON_PARSER_ERROR", $"'{field.Name}' needs a number.", field.Name);
                }
            }
            switch (field.Type)
            {
                case MockFieldType.Date:
                    return value switch
                    {
                        DateOnly d => d,
                        DateTime dt => DateOnly.FromDateTime(dt),
                        _ => throw new MockApiException(400, "JSON_PARSER_ERROR", $"'{field.Name}' needs a DateOnly.", field.Name),
                    };
                case MockFieldType.DateTime:
                    return value switch
                    {
                        DateTime dt => TruncateToSeconds(dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : DateTime.SpecifyKind(dt, DateTimeKind.Utc)),
                        DateTimeOffset dto => TruncateToSeconds(dto.UtcDateTime),
                        _ => throw new MockApiException(400, "JSON_PARSER_ERROR", $"'{field.Name}' needs a DateTime.", field.Name),
                    };
                case MockFieldType.Time:
                    return value switch
                    {
                        TimeOnly t => new TimeOnly(t.Hour, t.Minute, t.Second, t.Millisecond),
                        TimeSpan ts => new TimeOnly(ts.Hours, ts.Minutes, ts.Seconds, ts.Milliseconds),
                        _ => throw new MockApiException(400, "JSON_PARSER_ERROR", $"'{field.Name}' needs a TimeOnly.", field.Name),
                    };
            }
            return FromText(field, Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
        }

        // ---------------------------------------------------------------- 比較

        /// <summary>
        /// 値どうしの順 (どちらも null でない)。文字は大文字小文字を区別しない (Id・参照・caseSensitive の列は区別する)・選択リストは設定の順・
        /// 真偽は false が先。
        /// </summary>
        public static int Compare(MockField field, object a, object b)
        {
            if (a is string sa && b is string sb)
            {
                if (field.Type == MockFieldType.Picklist)
                {
                    var c = field.PicklistIndex(sa).CompareTo(field.PicklistIndex(sb));
                    if (c != 0) return c;
                }
                if (field.CompareOrdinal) return string.CompareOrdinal(sa, sb);
                var ci = StringComparer.OrdinalIgnoreCase.Compare(sa, sb);
                return ci;
            }
            if (a is int ia && b is int ib) return ia.CompareTo(ib);
            if (a is IComparable ca && a.GetType() == b.GetType()) return ca.CompareTo(b);
            return string.CompareOrdinal(Convert.ToString(a, CultureInfo.InvariantCulture), Convert.ToString(b, CultureInfo.InvariantCulture));
        }

        /// <summary>等しいか (どちらも null でない)。</summary>
        public static bool AreEqual(MockField field, object a, object b)
        {
            if (a is string sa && b is string sb)
            {
                if (field.Type == MockFieldType.MultiPicklist)
                {
                    sa = NormalizeMultiPicklist(field, sa, check: false);
                    sb = NormalizeMultiPicklist(field, sb, check: false);
                }
                return field.CompareOrdinal ? string.Equals(sa, sb, StringComparison.Ordinal) : string.Equals(sa, sb, StringComparison.OrdinalIgnoreCase);
            }
            return Compare(field, a, b) == 0;
        }

        /// <summary>グループ・重なりなしの件数のキー (AreEqual で等しい値が同じキーになる)。</summary>
        public static object KeyOf(MockField field, object? value)
        {
            if (value == null) return NullKey.Instance;
            if (value is string s)
            {
                if (field.Type == MockFieldType.MultiPicklist) s = NormalizeMultiPicklist(field, s, check: false);
                return field.CompareOrdinal ? s : s.ToUpperInvariant();
            }
            return value;
        }

        sealed class NullKey
        {
            public static readonly NullKey Instance = new();
        }
    }
}
