namespace Salesforce.Mock
{
    /// <summary>モックが受ける要求 1 つ (HTTP から切り離した形)。</summary>
    public sealed class MockRequest
    {
        public string Method { get; init; } = "GET";

        /// <summary>デコードしたパス (クエリを含まない。例: /services/data/v68.0/sobjects/Account)。</summary>
        public string Path { get; init; } = "/";

        /// <summary>デコードしたクエリ (同じ名前が複数あれば全部)。</summary>
        public IReadOnlyList<KeyValuePair<string, string>> Query { get; init; } = Array.Empty<KeyValuePair<string, string>>();

        /// <summary>受けたままのパスとクエリ (URL エンコードされたまま。長さの判定と記録に使う)。</summary>
        public string PathAndQuery { get; init; } = "/";

        /// <summary>要求のヘッダー (名前の大文字・小文字は区別しない)。</summary>
        public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string? Body { get; init; }

        /// <summary>scheme://host[:port]。トークンの応答の instance_url に使う。</summary>
        public string BaseUrl { get; init; } = "http://localhost";

        internal string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
    }

    /// <summary>応答 1 つ。Abort なら本文を返さずに接続を切る。</summary>
    public sealed class MockResponse
    {
        public int Status { get; init; }
        public string? Body { get; init; }
        /// <summary>文字でない本文 (ファイルの中身)。あれば Body の代わりにそのまま返す。</summary>
        public byte[]? BodyBytes { get; init; }
        public string ContentType { get; init; } = "application/json";
        public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Abort { get; init; }
    }

    /// <summary>受けた要求の記録。</summary>
    public sealed class MockRecordedRequest
    {
        public string Method { get; init; } = string.Empty;

        /// <summary>受けたままのパスとクエリ (URL エンコードされたまま)。</summary>
        public string PathAndQuery { get; init; } = string.Empty;

        /// <summary>デコードしたパス (クエリを含まない)。</summary>
        public string Path { get; init; } = string.Empty;

        /// <summary>照会 (GET .../query?q=) ならデコードした SOQL。ほかは null。</summary>
        public string? Soql { get; init; }

        /// <summary>本文 (無ければ null)。</summary>
        public string? Body { get; init; }

        /// <summary>要求のヘッダー (名前の大文字・小文字は区別しない)。</summary>
        public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Authorization ヘッダー (無ければ null)。</summary>
        public string? Authorization => Headers.TryGetValue("Authorization", out var v) ? v : null;

        /// <summary>If-Unmodified-Since ヘッダー (無ければ null)。</summary>
        public string? IfUnmodifiedSince => Headers.TryGetValue("If-Unmodified-Since", out var v) ? v : null;

        public override string ToString() => Soql == null ? $"{Method} {Path}" : $"{Method} {Path} {Soql}";
    }

    /// <summary>
    /// API のエラー。Salesforce の形 [{"message","errorCode","fields"}] で返す。
    /// </summary>
    public sealed class MockApiException : Exception
    {
        public MockApiException(int status, string errorCode, string message, params string[] fields) : base(message)
        {
            Status = status;
            ErrorCode = errorCode;
            Fields = fields;
        }

        public int Status { get; }
        public string ErrorCode { get; }
        public IReadOnlyList<string> Fields { get; }

        internal static MockApiException Malformed(string message) => new(400, "MALFORMED_QUERY", message);

        /// <summary>実物は受け付けるかもしれないが、コネクターが送らない形 (送ったらコネクターの誤り)。</summary>
        internal static MockApiException NotSent(string what) => new(400, "MALFORMED_QUERY", "Salesforce.Mock does not accept this form (the connector must not send it): " + what);

        internal static MockApiException NotFound() => new(404, "NOT_FOUND", "The requested resource does not exist");
    }
}
