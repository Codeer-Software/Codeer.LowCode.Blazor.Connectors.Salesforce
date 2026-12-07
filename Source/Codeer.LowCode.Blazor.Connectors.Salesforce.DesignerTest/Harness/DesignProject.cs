using System.Text.Json;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.DesignerTest.Harness
{
    /// <summary>
    /// テスト 1 つ分の一時フォルダ: Example/Design の写し (Example/Design そのものは変えない) と、その設定ファイル (designer.settings.Development.json)。
    /// 設定ファイルには接続文字列 (実物のときはクライアントの鍵と秘密) が入るので、<see cref="Dispose"/> でフォルダごと消す。
    /// </summary>
    public sealed class DesignProject : IDisposable
    {
        public const string DataSourceName = "Salesforce";

        /// <summary>モックの資格情報 (モックの架空のもの。Docs/Example.md と同じ)。</summary>
        public const string MockClientId = "mock-client-id";
        public const string MockClientSecret = "mock-client-secret";

        public string Root { get; }
        public string Directory { get; }
        public string ProjectFile => Path.Combine(Directory, "app.clprj");
        public string SettingsFile => Path.Combine(Directory, "designer.settings.Development.json");

        /// <summary>Source フォルダ (Source/&lt;テスト&gt;/bin/&lt;構成&gt;/&lt;TFM&gt;/ から 4 つ上)。</summary>
        public static string SourceDirectory => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

        public static string ExampleDesignDirectory => Path.Combine(SourceDirectory, "Example", "Design");

        /// <summary>Example/Design のメタ情報のファイル (モックの定義から作ったもの)。</summary>
        public static string ExampleMetadataFile => Path.Combine(ExampleDesignDirectory, "ServerFiles", $"salesforce.{DataSourceName}.metadata.json");

        //メタ情報のファイルはプロジェクトのサーバー専用ファイル
        public string MetadataFile => Path.Combine(Directory, "ServerFiles", $"salesforce.{DataSourceName}.metadata.json");

        public DesignProject()
        {
            Root = Path.Combine(Path.GetTempPath(), "SalesforceDesignerTest", Guid.NewGuid().ToString("N"));
            Directory = Path.Combine(Root, "Design");
            CopyDirectory(ExampleDesignDirectory, Directory);
        }

        static void CopyDirectory(string source, string destination)
        {
            System.IO.Directory.CreateDirectory(destination);
            foreach (var file in System.IO.Directory.GetFiles(source))
            {
                //手元の設定 (接続文字列) とエディタの状態は写さない
                if (Path.GetFileName(file).Equals("designer.settings.Development.json", StringComparison.OrdinalIgnoreCase)) continue;
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
            }
            foreach (var directory in System.IO.Directory.GetDirectories(source))
            {
                if (Path.GetFileName(directory).Equals(".ide", StringComparison.OrdinalIgnoreCase)) continue;
                CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
            }
        }

        /// <summary>モックへの接続文字列 (Example と同じく Objects は既定では書かない = 省略時の選び方)。</summary>
        public static string MockConnectionString(string url, string? objects = null, string clientSecret = MockClientSecret)
            => $"Provider=Salesforce;Url={url};ClientId={MockClientId};ClientSecret={clientSecret};ApiVersion=68.0" + (objects == null ? string.Empty : $";Objects={objects}");

        /// <summary>
        /// designer.settings.Development.json を書く (Salesforce の接続文字列と、Main = 一時フォルダの SQLite)。デザイナを開く前に呼ぶ
        /// (開いている間に変えたときの再読み込みは確かめない。変えるときはデザイナを閉じてから)。
        /// </summary>
        public void WriteConnectionString(string connectionString)
            => File.WriteAllText(SettingsFile, new JsonObject
            {
                ["ConnectionStrings"] = new JsonObject
                {
                    ["Main"] = $"Data Source={Path.Combine(Root, "main.db").Replace('\\', '/')};",
                    [DataSourceName] = connectionString,
                },
            }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        public void DeleteMetadataFile()
        {
            if (File.Exists(MetadataFile)) File.Delete(MetadataFile);
        }

        /// <summary>前回開いていたタブの復元を止める。</summary>
        public void CleanIdeState()
        {
            var ide = Path.Combine(Directory, ".ide");
            if (System.IO.Directory.Exists(ide)) System.IO.Directory.Delete(ide, true);
        }

        public void Dispose()
        {
            //設定ファイル (鍵と秘密入り) を先に確実に消してから、フォルダごと消す
            for (var i = 0; i < 10; i++)
            {
                try
                {
                    if (File.Exists(SettingsFile)) File.Delete(SettingsFile);
                    if (System.IO.Directory.Exists(Root)) System.IO.Directory.Delete(Root, true);
                    return;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                Thread.Sleep(500);
            }
        }
    }
}
