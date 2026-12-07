using Salesforce.Mock;
using System.Text.Encodings.Web;
using System.Text.Json;

//Salesforce の REST API のモック。
//  dotnet run --project Source/Salesforce.Mock [-- --urls http://localhost:5083] [--data <mock-data.json>] [--client-id ...] [--client-secret ...] [--batch-size 2000] [--reversed]
var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
if (string.IsNullOrEmpty(builder.Configuration["urls"])) builder.WebHost.UseUrls("http://localhost:5083");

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
    Console.WriteLine("データはこのプロセスの中だけにあります。止めると初期データに戻ります。終了は Ctrl+C。");
    Console.WriteLine();
});

app.Run();
return 0;

/// <summary>テストから WebApplicationFactory などで立てるための宣言。</summary>
public partial class Program { }
