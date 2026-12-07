using System.Globalization;

namespace Salesforce.Mock
{
    public sealed partial class MockSalesforce
    {
        enum FaultTiming { Delay, Before, AfterWrite }

        sealed class Fault
        {
            public FaultTiming Timing { get; init; }
            public string? Method { get; init; }
            public string? PathContains { get; init; }
            public int Remaining { get; set; }
            public int Status { get; init; }
            public bool Disconnect { get; init; }
            public TimeSpan Delay { get; init; }
            public string? ErrorCode { get; init; }
            public string? Message { get; init; }
            public int? RetryAfterSeconds { get; init; }
            public string? RawBody { get; init; }
            public string? RawContentType { get; init; }
            public string? Location { get; init; }
        }

        readonly List<Fault> _faults = new();

        void AddFault(Fault fault)
        {
            if (fault.Remaining < 1) throw new ArgumentOutOfRangeException("count", "count must be 1 or more.");
            lock (_lock) _faults.Add(fault);
        }

        Fault? TakeFault(FaultTiming timing, MockRequest request)
        {
            lock (_lock)
            {
                var fault = _faults.FirstOrDefault(e => e.Timing == timing && e.Remaining > 0 &&
                    (e.Method == null || string.Equals(e.Method, request.Method, StringComparison.OrdinalIgnoreCase)) &&
                    (e.PathContains == null || request.Path.Contains(e.PathContains, StringComparison.OrdinalIgnoreCase)));
                if (fault == null) return null;
                if (--fault.Remaining == 0) _faults.Remove(fault);
                return fault;
            }
        }

        /// <summary>
        /// 次の count 回の要求 (method・パスに含む文字 pathContains で絞れる) に、何も実行せずに status のエラー (Salesforce の形の配列) を返す。
        /// errorCode の既定は 401 = INVALID_SESSION_ID・404 = NOT_FOUND・503 = SERVER_UNAVAILABLE・ほか UNKNOWN_EXCEPTION。retryAfterSeconds で Retry-After を付ける。
        /// </summary>
        public void FailNext(int status, int count = 1, string? method = null, string? errorCode = null, string? message = null, int? retryAfterSeconds = null, string? pathContains = null)
            => AddFault(new Fault
            {
                Timing = FaultTiming.Before, Status = status, Remaining = count, Method = method, PathContains = pathContains,
                ErrorCode = errorCode, Message = message, RetryAfterSeconds = retryAfterSeconds,
            });

        /// <summary>次の count 回の要求に、何も実行せずに 403 REQUEST_LIMIT_EXCEEDED (API の上限超過) を返す。</summary>
        public void ExceedRequestLimitNext(int count = 1, string? method = null, string? pathContains = null)
            => FailNext(403, count, method, "REQUEST_LIMIT_EXCEEDED", "TotalRequests Limit exceeded.", null, pathContains);

        /// <summary>次の count 回の要求に、何も実行せずに任意の本文 (JSON でない応答など。既定 text/html) を返す。</summary>
        public void FailNextRaw(int status, string body, string contentType = "text/html", int count = 1, string? method = null, string? pathContains = null)
            => AddFault(new Fault { Timing = FaultTiming.Before, Status = status, Remaining = count, Method = method, PathContains = pathContains, RawBody = body, RawContentType = contentType });

        /// <summary>次の count 回の要求に、何も実行せずにリダイレクト (status・Location) を返す。</summary>
        public void RedirectNext(string location, int status = 302, int count = 1, string? method = null, string? pathContains = null)
            => AddFault(new Fault { Timing = FaultTiming.Before, Status = status, Remaining = count, Method = method, PathContains = pathContains, Location = location, RawBody = string.Empty, RawContentType = "text/plain" });

        /// <summary>次の count 回の要求で、何も実行せずに接続を切る (応答を返さない)。</summary>
        public void DisconnectNext(int count = 1, string? method = null, string? pathContains = null)
            => AddFault(new Fault { Timing = FaultTiming.Before, Disconnect = true, Remaining = count, Method = method, PathContains = pathContains });

        /// <summary>次の count 回の要求を、delay だけ待ってから処理する (タイムアウトの確かめ用)。</summary>
        public void DelayNext(TimeSpan delay, int count = 1, string? method = null, string? pathContains = null)
            => AddFault(new Fault { Timing = FaultTiming.Delay, Delay = delay, Remaining = count, Method = method, PathContains = pathContains });

        /// <summary>次の count 回の書き込み (sobjects の POST / PATCH / DELETE とアクションの実行のうち成功したもの) を、実行したうえで status のエラーにする。</summary>
        public void FailAfterWrite(int status = 500, int count = 1, string? method = null)
            => AddFault(new Fault { Timing = FaultTiming.AfterWrite, Status = status, Remaining = count, Method = method });

        /// <summary>次の count 回の書き込み (アクションの実行も。成功したもの) を、実行したうえで接続を切る (応答を返す前に切る)。</summary>
        public void DisconnectAfterWrite(int count = 1, string? method = null)
            => AddFault(new Fault { Timing = FaultTiming.AfterWrite, Disconnect = true, Remaining = count, Method = method });

        /// <summary>仕込んだ障害を全部取り消す (<see cref="FailDescribe"/> は別)。</summary>
        public void ClearFaults()
        {
            lock (_lock) _faults.Clear();
        }

        static MockResponse FaultResponse(Fault fault)
        {
            if (fault.Disconnect) return new MockResponse { Abort = true };
            MockResponse response;
            if (fault.RawBody != null)
            {
                response = new MockResponse { Status = fault.Status, Body = fault.RawBody, ContentType = fault.RawContentType ?? "text/plain" };
            }
            else
            {
                var code = fault.ErrorCode ?? fault.Status switch
                {
                    401 => "INVALID_SESSION_ID",
                    404 => "NOT_FOUND",
                    503 => "SERVER_UNAVAILABLE",
                    _ => "UNKNOWN_EXCEPTION",
                };
                response = Error(fault.Status, code, fault.Message ?? $"Injected fault (HTTP {fault.Status.ToString(CultureInfo.InvariantCulture)}).");
            }
            if (fault.RetryAfterSeconds is { } seconds) response.Headers["Retry-After"] = seconds.ToString(CultureInfo.InvariantCulture);
            if (fault.Location != null) response.Headers["Location"] = fault.Location;
            return response;
        }
    }
}
