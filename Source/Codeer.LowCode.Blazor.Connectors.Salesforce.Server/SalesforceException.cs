using System.Net;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Server
{
    /// <summary>Salesforce との連携の失敗の種類。</summary>
    public enum SalesforceErrorKind
    {
        /// <summary>設定の誤り・このコネクターが扱えない操作。</summary>
        NotSupported,
        /// <summary>認証に失敗した・アクセス権が無い (トークンの取得の失敗・401・403)。</summary>
        Authentication,
        /// <summary>対象が無い (404・NOT_FOUND・ENTITY_IS_DELETED・メタ情報に無い表)。</summary>
        NotFound,
        /// <summary>入力・Salesforce の検証のエラー (400 など)。</summary>
        InvalidRequest,
        /// <summary>Salesforce 側・通信の障害 (429・5xx・つながらない・行のロックを取れない)。</summary>
        ServiceUnavailable,
        /// <summary>書き込みを送ったあと結果を受け取れなかった。Salesforce 側で処理されたかどうかは分からない。</summary>
        WriteResultUnknown,
        /// <summary>API の要求数の上限を超えた (403 REQUEST_LIMIT_EXCEEDED)。</summary>
        LimitExceeded,
        /// <summary>上のどれにも当たらない応答。</summary>
        Unknown,
    }

    /// <summary>Salesforce との連携の失敗。</summary>
    public class SalesforceException : Exception
    {
        public SalesforceErrorKind Kind { get; }

        /// <summary>HTTP ステータス (応答を受け取っていれば)。</summary>
        public HttpStatusCode? StatusCode { get; }

        /// <summary>Salesforce のエラーコード (応答の最初の要素の errorCode)。</summary>
        public string ErrorCode { get; } = string.Empty;

        public SalesforceException(string message, SalesforceErrorKind kind = SalesforceErrorKind.NotSupported, Exception? innerException = null)
            : base(message, innerException)
        {
            Kind = kind;
        }

        public SalesforceException(string message, SalesforceErrorKind kind, HttpStatusCode? statusCode, string errorCode, Exception? innerException = null)
            : base(message, innerException)
        {
            Kind = kind;
            StatusCode = statusCode;
            ErrorCode = errorCode;
        }
    }
}
