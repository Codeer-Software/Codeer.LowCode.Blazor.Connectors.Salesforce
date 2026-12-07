using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Salesforce.Mock;
using System.Globalization;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest.Harness
{
    /// <summary>
    /// Salesforce (REST API) のモックを Kestrel で 127.0.0.1 の空きポートに立てる (Web アプリは別プロセスなので実ポートで待ち受ける)。
    /// データはテストのプロセスの中 (Mock) にあり、テストは画面の操作の結果をここで確かめる。
    /// Salesforce のアカウントでのログイン (OpenID Connect) を試すときは https でも待ち受ける (ASP.NET Core の OpenID Connect はメタデータを https でしか読まない)。
    /// https は ASP.NET Core の開発用証明書 (dotnet dev-certs https --trust) を使う。
    /// </summary>
    public sealed class MockServer : IAsyncDisposable
    {
        readonly WebApplication _app;

        public MockSalesforce Mock { get; }
        public string ServiceUrl { get; }
        /// <summary>ログイン (OpenID Connect) の Url (https で立てたときだけ。それ以外は空)。</summary>
        public string OidcUrl { get; }

        MockServer(WebApplication app, MockSalesforce mock, string serviceUrl, string oidcUrl)
        {
            _app = app;
            Mock = mock;
            ServiceUrl = serviceUrl;
            OidcUrl = oidcUrl;
        }

        /// <summary>付いている mock-data.json の初期データで起動する。https = ログイン (OpenID Connect) 用に https://localhost でも待ち受ける。</summary>
        public static async Task<MockServer> StartAsync(bool https = false)
        {
            var mock = MockSalesforce.FromFile(Path.Combine(AppContext.BaseDirectory, "mock-data.json"));
            var serviceUrl = $"http://127.0.0.1:{FreePort.Get()}";
            var oidcUrl = https ? $"https://localhost:{FreePort.Get()}" : string.Empty;
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseUrls(https ? new[] { serviceUrl, oidcUrl } : new[] { serviceUrl });
            builder.Logging.ClearProviders();
            var app = builder.Build();
            app.MapMockSalesforce(mock);
            await app.StartAsync();
            return new MockServer(app, mock, serviceUrl, oidcUrl);
        }

        /// <summary>
        /// Web アプリの Salesforce のデータソースの接続文字列 (資格情報はモックの架空のもの)。
        /// オブジェクトと項目の定義は Example/Design のメタ情報のファイル (モックの定義から作ったもの) から読むので、Objects は書かない。
        /// </summary>
        public string ConnectionString
            => $"Provider=Salesforce;Url={ServiceUrl};ClientId={Mock.ClientId};ClientSecret={Mock.ClientSecret};ApiVersion={Mock.ApiVersion}";

        /// <summary>オブジェクトの行のうち、項目 field の値が value の最初のもの (無ければ null)。</summary>
        public IReadOnlyDictionary<string, object?>? FindRow(string objectName, string field, string value)
            => Mock.GetRows(objectName).FirstOrDefault(e => Text(e, field) == value);

        /// <summary>オブジェクトの行のうち、項目 field の値が value のもの。</summary>
        public List<IReadOnlyDictionary<string, object?>> FindRows(string objectName, string field, string value)
            => Mock.GetRows(objectName).Where(e => Text(e, field) == value).ToList();

        /// <summary>行の項目の値を文字で。空は null。数はカルチャに依らない形 (末尾の 0 は落とす)。</summary>
        public static string? Text(IReadOnlyDictionary<string, object?> row, string field)
        {
            if (!row.TryGetValue(field, out var value) || value == null) return null;
            var text = value switch
            {
                decimal d => d.ToString("0.############################", CultureInfo.InvariantCulture),
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString(),
            };
            return string.IsNullOrEmpty(text) ? null : text;
        }

        /// <summary>レコードの Id。</summary>
        public static string Id(IReadOnlyDictionary<string, object?> row) => Text(row, "Id")!;

        /// <summary>そのレコードに付いているファイル (関連付けの Id・版の Id・表示名 = Title + 拡張子)。</summary>
        public List<(string LinkId, string VersionId, string Name)> Files(string recordId)
            => Mock.GetRows("ContentDocumentLink").Where(e => Text(e, "LinkedEntityId") == recordId).Select(link =>
            {
                var document = Mock.GetRow("ContentDocument", Text(link, "ContentDocumentId")!)!;
                var title = Text(document, "Title") ?? string.Empty;
                var extension = Text(document, "FileExtension");
                var name = extension == null || title.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase) ? title : title + "." + extension;
                return (Id(link), Text(document, "LatestPublishedVersionId")!, name);
            }).ToList();

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
