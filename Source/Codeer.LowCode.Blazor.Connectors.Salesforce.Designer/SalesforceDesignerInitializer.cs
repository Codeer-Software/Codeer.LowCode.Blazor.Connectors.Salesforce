using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.DesignLogic.Check;
using Codeer.LowCode.Blazor.Designer.Extensibility;
using Codeer.LowCode.Blazor.Designer.Views.Windows;
using Codeer.LowCode.Blazor.SystemSettings;
using System.Globalization;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Designer
{
    public static class SalesforceDesignerInitializer
    {
        const string Prefix = "Codeer.LowCode.Blazor.Connectors.Salesforce.Designer.SpecDocs.";

        //ファイルの疑似の列の型の名前 (.Server の SalesforceFiles.RawTypeName と同じ値。.Server は internal を製品のアセンブリに見せない)
        const string FilesRawTypeName = "salesforce_files";

        static DesignerEnvironment? _environment;

        static bool IsJapanese => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";

        /// <summary>
        /// Salesforce のモジュールを設計するための AI 用の仕様ドキュメントを登録する (ai-refresh が _specs/Salesforce.md に書き出す)。
        /// デザイナのアプリの OnStartup で、base.OnStartup(e) より前に呼ぶ。
        /// クライアント用パッケージのフィールド (Salesforce のファイル) もここで使えるようにする。
        /// これを呼ぶと、<see cref="CreateConnectors"/> のコネクターは Salesforce のオブジェクトと項目の定義を、プロジェクトのサーバー専用ファイルに保存したメタ情報から読む
        /// (Salesforce に取りに行くのは Tools のメニューで更新したときだけ。headless の CLI でも同じ)。
        /// </summary>
        public static void Initialize(DesignerEnvironment designerEnvironment)
        {
            _environment = designerEnvironment;
            SalesforceFieldsInitializer.Initialize();
            var assembly = typeof(SalesforceDesignerInitializer).Assembly;
            foreach (var name in assembly.GetManifestResourceNames()
                         .Where(e => e.StartsWith(Prefix, StringComparison.Ordinal) && e.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(e => e, StringComparer.Ordinal))
            {
                SpecDocCatalog.RegisterEmbedded(assembly, name);
            }
        }

        /// <summary>
        /// メニュー Tools &gt; Salesforce のメタ情報を更新 を足し、ファイルの列 (Files) をファイルのフィールドに対応させる。デザイナのアプリの OnStartup で、base.OnStartup(e) の後に呼ぶ。
        /// </summary>
        public static void Setup(DesignerEnvironment designerEnvironment)
        {
            _environment = designerEnvironment;
            designerEnvironment.AddMainMenu(() => UpdateMetadata(designerEnvironment), "Tools",
                IsJapanese ? "Salesforce のメタ情報を更新" : "Update Salesforce Metadata");
            designerEnvironment.AddCustomDesignCheckHandler(() => CheckMetadata(designerEnvironment));
            //ファイルの疑似の列 (型の名前が salesforce_files) から作るフィールドは Salesforce のファイルのフィールド (既定は文字の列なので TextField になる)
            designerEnvironment.AddDbColumnTransformHandler((_, table, columnName)
                => table.Columns.FirstOrDefault(e => e.Name == columnName)?.RawDbTypeName == FilesRawTypeName ? new SalesforceFilesFieldDesign() : null);
        }

        //メタ情報が無い (表が 1 つも読めない) Salesforce のデータソースを使うモジュールがあれば、直し方を伝える
        //(本体のチェックは「テーブルが存在しません」とだけ言うので、何をすればよいかが分からない)
        static List<DesignCheckInfo> CheckMetadata(DesignerEnvironment environment)
        {
            var result = new List<DesignCheckInfo>();
            if (string.IsNullOrEmpty(GetProjectDirectory())) return result;
            var used = environment.GetDesignData().Modules.ToList().Select(e => e.DataSourceName).ToHashSet();
            foreach (var dataSource in environment.GetDesignerSettings().DataSources)
            {
                var settings = ReadSettings(dataSource, out var error);
                if (!used.Contains(dataSource.Name)) continue;
                if (error != null) { result.Add(CreateSettingsError(dataSource.Name, error)); continue; }
                if (settings == null) continue;
                if (0 < environment.GetDbInfo(dataSource.Name).Count) continue;
                result.Add(new AppSettingsDesignCheckInfo
                {
                    Message = IsJapanese
                        ? $"Salesforce のデータソース '{dataSource.Name}' のメタ情報がありません。メニューの Tools > Salesforce のメタ情報を更新 を実行してください。"
                        : $"There is no Salesforce metadata for the data source '{dataSource.Name}'. Run Tools > Update Salesforce Metadata.",
                });
            }
            return result;
        }

        //データソースの設定を読む。Salesforce のデータソースでなければ null。接続文字列が誤っていれば null を返し、error に理由 (検証の文言。秘密は入らない)
        static SalesforceConnectionSettings? ReadSettings(DataSource dataSource, out string? error)
        {
            error = null;
            try
            {
                var settings = SalesforceConnectionSettings.FromDataSource(dataSource);
                //必須の項目・URL などの検証も通す (接続を作ると検証される)
                if (settings != null) SalesforceConnection.FromDataSources([dataSource]);
                return settings;
            }
            catch (SalesforceException e)
            {
                error = e.Message;
                return null;
            }
        }

        static DesignCheckInfo CreateSettingsError(string dataSourceName, string error)
            => new AppSettingsDesignCheckInfo
            {
                Message = IsJapanese
                    ? $"Salesforce のデータソース '{dataSourceName}' の接続文字列に誤りがあります: {error}"
                    : $"The connection string of the Salesforce data source '{dataSourceName}' is invalid: {error}",
            };

        //接続文字列が誤っているデータソースは飛ばす (例外にするとプロジェクトを開いた時点でデザイナが止まる。誤りはデザインチェックとメタ情報の更新で伝える)
        static List<SalesforceConnection> GetValidConnections(IEnumerable<DataSource> dataSources)
        {
            var list = new List<SalesforceConnection>();
            foreach (var dataSource in dataSources)
            {
                if (ReadSettings(dataSource, out _) != null) list.AddRange(SalesforceConnection.FromDataSources([dataSource]));
            }
            return list;
        }

        /// <summary>
        /// デザイナ用の Salesforce のコネクター (IDbAccessorFactory の実装で、DbAccessor の Connectors に渡す)。dataSources のうち Salesforce のデータソースごとに 1 つ。
        /// オブジェクトと項目の定義はプロジェクトのメタ情報のファイル (サーバー専用ファイル) から読む。プロジェクトを開いていなければ作らない (定義の出所が無い)。
        /// </summary>
        public static IDataSourceConnector[] CreateConnectors(IEnumerable<DataSource> dataSources)
        {
            var directory = GetProjectDirectory();
            if (string.IsNullOrEmpty(directory)) return [];
            var metadataFile = SalesforceMetadataFile.FromProject(directory);
            return GetValidConnections(dataSources).Select(e => (IDataSourceConnector)new SalesforceConnector(e, metadataFile)).ToArray();
        }

        static string? GetProjectDirectory()
        {
            if (_environment == null) return null;
            try
            {
                return _environment.CurrentFileDirectory;
            }
            catch (NullReferenceException)
            {
                //プロジェクトを開いていない
                return null;
            }
        }

        static async void UpdateMetadata(DesignerEnvironment environment)
        {
            try
            {
                var directory = GetProjectDirectory();
                if (string.IsNullOrEmpty(directory)) return;

                var connections = SalesforceConnection.FromDataSources(environment.GetDesignerSettings().DataSources);
                if (connections.Count == 0)
                {
                    environment.ShowToast(IsJapanese ? "Salesforce のデータソースがありません。" : "There is no Salesforce data source.", false);
                    return;
                }
                foreach (var connection in connections) await SalesforceMetadataFile.UpdateAsync(connection, directory);

                environment.RefreshDatabase();
                environment.ShowToast(IsJapanese ? "Salesforce のメタ情報を更新しました。" : "Salesforce metadata has been updated.", true);
            }
            catch (Exception e)
            {
                MessageWindow.Show(e.Message, "Error");
            }
        }
    }
}
