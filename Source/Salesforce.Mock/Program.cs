using Salesforce.Mock;
using System.Security.Cryptography.X509Certificates;
using System.Text.Encodings.Web;
using System.Text.Json;

//Salesforce の REST API のモック。
//  dotnet run --project Source/Salesforce.Mock [-- --urls http://localhost:5083] [--data <mock-data.json>] [--client-id ...] [--client-secret ...] [--batch-size 2000] [--reversed]
//OpenID Connect (アプリのログイン) は https が要る (ASP.NET Core の OpenID Connect はメタデータを https でしか読まない)。
//--urls を書かなければ、ASP.NET Core の開発用証明書 (dotnet dev-certs https) があるときだけ https://localhost:5084 でも待ち受ける
var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
if (string.IsNullOrEmpty(builder.Configuration["urls"]))
    builder.WebHost.UseUrls(HasDevelopmentCertificate() ? new[] { "http://localhost:5083", "https://localhost:5084" } : new[] { "http://localhost:5083" });

var config = builder.Configuration;
var dataPath = config["data"];
dataPath = string.IsNullOrEmpty(dataPath) ? Path.Combine(AppContext.BaseDirectory, "mock-data.json") : Path.GetFullPath(dataPath);
MockSalesforce mock;
try
{
    mock = MockSalesforce.FromFile(dataPath);
}
catch (Exception e) when (e is InvalidDataException || e is JsonException || e is IOException)
{
    Console.Error.WriteLine($"データのファイルを読めません ({dataPath}): {e.Message}");
    return 1;
}
if (!string.IsNullOrEmpty(config["client-id"])) mock.ClientId = config["client-id"]!;
if (!string.IsNullOrEmpty(config["client-secret"])) mock.ClientSecret = config["client-secret"]!;
if (string.Equals(config["reversed"], "true", StringComparison.OrdinalIgnoreCase)) mock.Options = SalesforceMockOptions.Reversed();
if (!string.IsNullOrEmpty(config["batch-size"]))
{
    if (!int.TryParse(config["batch-size"], out var size) || size < 1)
    {
        Console.Error.WriteLine("--batch-size は 1 以上の整数にしてください。");
        return 1;
    }
    mock.Options.SmallBatch = size;
}

var app = builder.Build();
app.MapMockSalesforce(mock);

app.Lifetime.ApplicationStarted.Register(() =>
{
    var url = app.Urls.FirstOrDefault(e => e.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) ?? app.Urls.FirstOrDefault() ?? "http://localhost:5083";
    var uri = new UriBuilder(url);
    if (uri.Host is "0.0.0.0" or "[::]" or "::" or "+" or "*") uri.Host = "localhost";
    var host = uri.Uri.GetLeftPart(UriPartial.Authority);

    var dataSource = new Dictionary<string, string>
    {
        ["Name"] = "Salesforce",
        ["DataSourceType"] = "Connector",
        ["ConnectionString"] = $"Provider=Salesforce;Url={host};ClientId={mock.ClientId};ClientSecret={mock.ClientSecret};ApiVersion={mock.ApiVersion}",
    };
    var json = JsonSerializer.Serialize(dataSource, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    Console.WriteLine();
    Console.WriteLine($"Salesforce (REST API) のモックを起動しました: {host}/services/data/v{mock.ApiVersion}");
    Console.WriteLine("データ: " + dataPath);
    Console.WriteLine("オブジェクト: " + string.Join(", ", mock.Objects.Select(e => e.Name)));
    Console.WriteLine("アプリ (appsettings.json) とデザイナの DataSources に、次のデータソースを足してください:");
    Console.WriteLine();
    Console.WriteLine(json);
    Console.WriteLine();
    var https = app.Urls.FirstOrDefault(e => e.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
    if (https != null)
    {
        var authority = new UriBuilder(https);
        if (authority.Host is "0.0.0.0" or "[::]" or "::" or "+" or "*") authority.Host = "localhost";
        Console.WriteLine("Salesforce のアカウントでのログイン (OpenID Connect) の Url: " + authority.Uri.GetLeftPart(UriPartial.Authority));
        Console.WriteLine("ログインできるユーザー: " + string.Join(", ", mock.GetLoginUsers().Select(e => e.Email)));
    }
    else
    {
        Console.WriteLine("Salesforce のアカウントでのログイン (OpenID Connect) を試すには https で待ち受けます (dotnet dev-certs https --trust の後に起動し直すか、--urls に https の URL を足す)。");
    }
    Console.WriteLine();
    Console.WriteLine("データはこのプロセスの中だけにあります。止めると初期データに戻ります。終了は Ctrl+C。");
    Console.WriteLine();
});

app.Run();
return 0;

//ASP.NET Core の開発用証明書 (Kestrel が https に既定で使う) があるか
static bool HasDevelopmentCertificate()
{
    using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
    store.Open(OpenFlags.ReadOnly);
    var now = DateTime.Now;
    return store.Certificates.Any(c => c.HasPrivateKey && c.NotBefore <= now && now <= c.NotAfter &&
        c.Extensions.Any(e => e.Oid?.Value == "1.3.6.1.4.1.311.84.1.1"));
}

/// <summary>テストから WebApplicationFactory などで立てるための宣言。</summary>
public partial class Program { }
