using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.SystemSettings;
using Microsoft.Data.Sqlite;
using Salesforce.Mock;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness
{
    /// <summary>
    /// モックと同じデータを入れた SQLite (本体の SQL の経路)。同じ設計の ModuleDataIO で読み、コネクターの結果と突き合わせる。
    /// 文字の列は Salesforce と同じく大文字小文字を区別しない比較 (COLLATE NOCASE)。Id・参照・caseSensitive の列は区別する (既定の BINARY)。
    /// チェックボックスは空にならない (Salesforce と同じ) ので null は false で入れる。ファイルは一時フォルダ (リポの外) に作って消す。
    /// </summary>
    public sealed class SqliteMirror : IDisposable
    {
        static int _tenantNumber;

        public static readonly string[] MirroredObjects = { "User", "Account", "Contact", "Opportunity", "OpportunityLineItem", "Delivery__c", "Task" };

        readonly string _path;
        readonly string _tenant;
        public DbAccessor Accessor { get; }
        public ModuleDataIO IO { get; private set; }

        public SqliteMirror(MockSalesforce mock, Action<DesignData>? editDesign = null)
        {
            _path = Path.Combine(Path.GetTempPath(), "clb-sf-test-" + Guid.NewGuid().ToString("N") + ".db");
            _tenant = "sf-sqlite-" + Interlocked.Increment(ref _tenantNumber);
            using (var connection = new SqliteConnection($"Data Source={_path}"))
            {
                connection.Open();
                foreach (var name in MirroredObjects) Load(connection, mock.GetObject(name), mock.GetRows(name));
            }
            Accessor = new DbAccessor(new[] { new DataSource { Name = TestConnections.DataSourceName, DataSourceType = DataSourceType.SQLite, ConnectionString = $"Data Source={_path}" } }, _tenant);
            var design = MockHarness.CreateDesign();
            editDesign?.Invoke(design);
            MockHarness.AdjustDesign(design);
            IO = new ModuleDataIO(design, new MockHarness.Auth(), Accessor, null!);
        }

        public void Dispose()
        {
            DbAccessor.ClearTableDefinitionCache(_tenant);
            SqliteConnection.ClearAllPools();
            try { File.Delete(_path); } catch (IOException) { }
        }

        static IEnumerable<MockField> Columns(MockObject obj) => obj.Fields.Where(e => e.Type != MockFieldType.Address);

        static string SqlType(MockField field) => field.Type switch
        {
            //NOT NULL にすると本体の SQL の経路が空の比較を既定値 (false) の比較に置き換える (コネクターの経路は置き換えない)。値は null を入れない
            MockFieldType.Boolean => "BOOLEAN",
            MockFieldType.Int or MockFieldType.Long => "INTEGER",
            MockFieldType.Double or MockFieldType.Currency or MockFieldType.Percent => "NUMERIC",
            MockFieldType.Date => "DATE",
            MockFieldType.DateTime => "DATETIME",
            MockFieldType.Time => "TIME",
            _ => field.IsIdLike || field.CaseSensitive ? "TEXT" : "TEXT COLLATE NOCASE",
        };

        static void Load(SqliteConnection connection, MockObject obj, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
        {
            var columns = Columns(obj).ToList();
            using (var create = connection.CreateCommand())
            {
                create.CommandText = $"CREATE TABLE \"{obj.Name}\" (" + string.Join(", ", columns.Select(e => $"\"{e.Name}\" {SqlType(e)}" + (e.Type == MockFieldType.Id ? " PRIMARY KEY" : ""))) + ")";
                create.ExecuteNonQuery();
            }
            using var transaction = connection.BeginTransaction();
            foreach (var row in rows)
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = $"INSERT INTO \"{obj.Name}\" (" + string.Join(", ", columns.Select(e => $"\"{e.Name}\"")) + ") VALUES (" + string.Join(", ", columns.Select((_, i) => "@p" + i)) + ")";
                for (var i = 0; i < columns.Count; i++)
                {
                    row.TryGetValue(columns[i].Name, out var value);
                    insert.Parameters.AddWithValue("@p" + i, ToDb(columns[i], value) ?? DBNull.Value);
                }
                insert.ExecuteNonQuery();
            }
            transaction.Commit();
        }

        static object? ToDb(MockField field, object? value) => value switch
        {
            null => field.Type == MockFieldType.Boolean ? false : null,
            DateOnly date => date.ToDateTime(TimeOnly.MinValue),
            DateTime dateTime => DateTime.SpecifyKind(dateTime, DateTimeKind.Unspecified),
            TimeOnly time => time.ToTimeSpan(),
            _ => value,
        };

        // ---------------------------------------------------------------- 突き合わせ

        /// <summary>
        /// 1 行を比べられる文字にする (値のあるフィールドだけ。一覧のフィールドは外す)。数は末尾の 0 を落とし、日時は Kind を見ない (どちらも UTC の時刻)。
        /// </summary>
        public static string Normalize(ModuleData data, IEnumerable<string>? fields = null)
        {
            var names = (fields ?? data.Fields.Keys).OrderBy(e => e, StringComparer.Ordinal);
            var builder = new StringBuilder();
            foreach (var name in names)
            {
                if (!data.Fields.TryGetValue(name, out var field) || field == null) continue;
                if (field is ListFieldData) continue;
                foreach (var property in field.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (property.Name is not ("Value" or "DisplayText")) continue;
                    if (property.GetIndexParameters().Length != 0) continue;
                    builder.Append(name).Append('.').Append(property.Name).Append('=').Append(Format(property.GetValue(field))).Append("; ");
                }
            }
            return builder.ToString();
        }

        public static string Format(object? value) => value switch
        {
            null => "null",
            string s => s.Length == 0 ? "null" : "\"" + s + "\"",
            decimal d => (d / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture),
            long or int or double => Format(Convert.ToDecimal(value, CultureInfo.InvariantCulture)),
            DateTime dt => dt.ToString("yyyy-MM-dd'T'HH:mm:ss.fff", CultureInfo.InvariantCulture),
            DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeOnly time => time.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
            bool b => b ? "true" : "false",
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null",
        };
    }
}
