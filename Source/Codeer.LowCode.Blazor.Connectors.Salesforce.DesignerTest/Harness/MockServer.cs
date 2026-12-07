using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Salesforce.Mock;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.DesignerTest.Harness
{
    /// <summary>
    /// Salesforce (REST API) のモックを Kestrel で 127.0.0.1 (http) に立てる。デザイナは別プロセスなので実ポートで待ち受ける。
    /// 受けた HTTP 要求を数える。同じポートで止めて立て直せる (設定の Url を変えずに済む)。
    /// </summary>
    public sealed class MockServer : IAsyncDisposable
    {
        WebApplication? _app;
        int _requestCount;

        public int Port { get; }
        /// <summary>コネクターの Url (組織の URL にあたるもの)。</summary>
        public string Url => $"http://127.0.0.1:{Port}";
        public int RequestCount => Volatile.Read(ref _requestCount);
        public MockSalesforce Mock { get; private set; } = null!;

        MockServer(int port) => Port = port;

        /// <summary>付いている mock-data.json。</summary>
        public static string DefaultDataPath => Path.Combine(AppContext.BaseDirectory, "mock-data.json");

        public static async Task<MockServer> StartAsync(string? dataJson = null)
        {
            var server = new MockServer(GetFreePort());
            await server.RestartAsync(dataJson);
            return server;
        }

        /// <summary>止めてから、同じポートで (データを差し替えて) 立て直す。要求の数は 0 に戻す。</summary>
        public async Task RestartAsync(string? dataJson = null)
        {
            await StopAsync();
            Mock = MockSalesforce.FromJson(dataJson ?? File.ReadAllText(DefaultDataPath));
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseUrls(Url);
            builder.Logging.ClearProviders();
            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                Interlocked.Increment(ref _requestCount);
                await next();
            });
            app.MapMockSalesforce(Mock);
            Interlocked.Exchange(ref _requestCount, 0);
            await app.StartAsync();
            _app = app;
        }

        public async Task StopAsync()
        {
            if (_app != null)
            {
                await _app.StopAsync();
                await _app.DisposeAsync();
                _app = null;
            }
        }

        public async ValueTask DisposeAsync() => await StopAsync();

        /// <summary>mock-data.json (コメントつき) を JSON の木で。</summary>
        public static JsonNode LoadDefaultData()
            => JsonNode.Parse(File.ReadAllText(DefaultDataPath), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;

        /// <summary>mock-data.json のオブジェクトに項目を足した JSON (オブジェクトの API 名・項目の API 名と、mock-data.json の fields の 1 つと同じ形の JSON)。</summary>
        public static string DataWithFields(params (string ObjectName, string FieldName, string FieldJson)[] fields)
        {
            var root = LoadDefaultData();
            foreach (var (objectName, fieldName, fieldJson) in fields)
            {
                root["objects"]![objectName]!["fields"]!.AsObject().Add(fieldName, JsonNode.Parse(fieldJson));
            }
            return root.ToJsonString();
        }

        /// <summary>mock-data.json から、オブジェクトの項目を消した JSON。その項目の値もレコードから消す。</summary>
        public static string DataWithoutField(string objectName, string fieldName)
        {
            var root = LoadDefaultData();
            if (!root["objects"]![objectName]!["fields"]!.AsObject().Remove(fieldName)) throw new ArgumentException($"No field '{objectName}.{fieldName}' in mock-data.json.");
            foreach (var record in root["records"]?[objectName]?.AsArray() ?? new JsonArray())
            {
                record!.AsObject().Remove(fieldName);
            }
            return root.ToJsonString();
        }

        static int GetFreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
