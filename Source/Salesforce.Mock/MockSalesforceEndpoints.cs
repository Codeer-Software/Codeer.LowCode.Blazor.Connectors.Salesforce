using Microsoft.AspNetCore.Http.Features;
using System.Text;

namespace Salesforce.Mock
{
    /// <summary>モックの入口 (/services/...) を結び付ける。</summary>
    public static class MockSalesforceEndpoints
    {
        public static IEndpointRouteBuilder MapMockSalesforce(this IEndpointRouteBuilder app, MockSalesforce mock)
        {
            async Task Handle(HttpContext context)
            {
                var request = await ToMockRequestAsync(context);
                MockResponse response;
                try
                {
                    response = await mock.HandleAsync(request, context.RequestAborted);
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    return;
                }
                if (response.Abort)
                {
                    context.Abort();
                    return;
                }
                context.Response.StatusCode = response.Status;
                foreach (var header in response.Headers) context.Response.Headers[header.Key] = header.Value;
                if (response.BodyBytes != null)
                {
                    context.Response.ContentType = response.ContentType;
                    await context.Response.Body.WriteAsync(response.BodyBytes);
                }
                else if (response.Body != null && response.Status != 204)
                {
                    context.Response.ContentType = response.ContentType + "; charset=UTF-8";
                    await context.Response.WriteAsync(response.Body, Encoding.UTF8);
                }
            }

            app.Map("/services", Handle);
            app.Map("/services/{**path}", Handle);
            //OpenID Connect (アプリのログイン) の discovery と署名の鍵
            app.Map("/.well-known/openid-configuration", Handle);
            app.Map("/id/keys", Handle);
            return app;
        }

        static async Task<MockRequest> ToMockRequestAsync(HttpContext context)
        {
            var http = context.Request;
            string body;
            using (var reader = new StreamReader(http.Body, Encoding.UTF8))
            {
                body = await reader.ReadToEndAsync();
            }
            var rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
            if (string.IsNullOrEmpty(rawTarget) || !rawTarget.StartsWith('/')) rawTarget = http.PathBase + http.Path.ToUriComponent() + http.QueryString;
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in http.Headers) headers[header.Key] = header.Value.ToString();
            return new MockRequest
            {
                Method = http.Method,
                Path = http.Path.Value ?? "/",
                Query = http.Query.SelectMany(e => e.Value.Select(v => new KeyValuePair<string, string>(e.Key, v ?? string.Empty))).ToList(),
                PathAndQuery = rawTarget,
                Headers = headers,
                Body = body.Length == 0 ? null : body,
                BaseUrl = $"{http.Scheme}://{http.Host}",
            };
        }
    }
}
