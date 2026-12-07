using Codeer.LowCode.Blazor.SystemSettings;
using System.Data.Common;
using System.Text.RegularExpressions;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Server
{
    /// <summary>
    /// Salesforce への接続 1 つ分の設定。データソース (DataSources) の ConnectionString に "Provider=Salesforce;..." の形で書く。
    /// </summary>
    public class SalesforceConnectionSettings
    {
        /// <summary>ConnectionString の Provider の値。これがあるデータソースを Salesforce として扱う。</summary>
        public const string ProviderName = "Salesforce";

        /// <summary>データソース名 (モジュールの DataSourceName)。</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>組織の My Domain の URL (例: https://example.my.salesforce.com)。トークンの取得先。</summary>
        public string Url { get; set; } = string.Empty;

        /// <summary>外部クライアントアプリケーション (接続アプリケーション) のコンシューマー鍵。</summary>
        public string ClientId { get; set; } = string.Empty;

        /// <summary>コンシューマーの秘密。</summary>
        public string ClientSecret { get; set; } = string.Empty;

        /// <summary>REST API の版 (数字.数字)。</summary>
        public string ApiVersion { get; set; } = "68.0";

        /// <summary>
        /// メタ情報に取り込むオブジェクトの API 名。空なら既定の絞り込み (照会できる・隠されていない・カスタム設定でない・付随オブジェクトでない・カスタムかレイアウトを持つ)。
        /// </summary>
        public List<string> Objects { get; set; } = new();

        /// <summary>ページングなしの読み出し・メモリでの処理で受け取る行の上限。超えたらエラーにする (黙って切り捨てない)。</summary>
        public int MaxRows { get; set; } = 10000;

        /// <summary>1 回の要求のタイムアウト (秒)。</summary>
        public int TimeoutSeconds { get; set; } = 100;

        /// <summary>
        /// データソースが Salesforce 用 (ConnectionString が Provider=Salesforce) なら設定を読む。違えば null。
        /// </summary>
        public static SalesforceConnectionSettings? FromDataSource(DataSource dataSource)
        {
            DbConnectionStringBuilder builder;
            try
            {
                builder = new DbConnectionStringBuilder { ConnectionString = dataSource.ConnectionString };
            }
            catch (ArgumentException)
            {
                return null;
            }
            if (!builder.TryGetValue("Provider", out var provider) ||
                !string.Equals(provider?.ToString(), ProviderName, StringComparison.OrdinalIgnoreCase)) return null;

            string Get(string key) => builder.TryGetValue(key, out var v) ? v?.ToString() ?? string.Empty : string.Empty;
            int GetInt(string key, int defaultValue) => int.TryParse(Get(key), out var v) && 0 < v ? v : defaultValue;

            var defaults = new SalesforceConnectionSettings();
            var apiVersion = Get(nameof(ApiVersion)).Trim();
            return new SalesforceConnectionSettings
            {
                Name = dataSource.Name,
                Url = Get(nameof(Url)).Trim().TrimEnd('/'),
                ClientId = Get(nameof(ClientId)),
                ClientSecret = Get(nameof(ClientSecret)),
                ApiVersion = apiVersion.Length == 0 ? defaults.ApiVersion : apiVersion,
                Objects = Get(nameof(Objects)).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToList(),
                MaxRows = GetInt(nameof(MaxRows), defaults.MaxRows),
                TimeoutSeconds = GetInt(nameof(TimeoutSeconds), defaults.TimeoutSeconds),
            };
        }

        //HttpClient のタイムアウトの上限 (int.MaxValue ミリ秒) に収まる秒数
        const int MaxTimeoutSeconds = int.MaxValue / 1000;

        static readonly Regex ApiVersionText = new(@"^[0-9]{1,4}\.[0-9]{1,2}$", RegexOptions.CultureInvariant);

        internal void Validate()
        {
            if (MaxTimeoutSeconds < TimeoutSeconds) throw new SalesforceException($"Salesforce data source '{Name}': {nameof(TimeoutSeconds)} must be {MaxTimeoutSeconds} or less.");
            void Require(string value, string name)
            {
                if (string.IsNullOrWhiteSpace(value)) throw new SalesforceException($"Salesforce data source '{Name}': {name} is required.");
            }
            Require(Url, nameof(Url));
            Require(ClientId, nameof(ClientId));
            Require(ClientSecret, nameof(ClientSecret));
            //https だけ。このマシン自身 (localhost / 127.0.0.1) で動かすモックに限り http を許す (秘密とトークンを平文で流さない)
            if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri) ||
                !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && (uri.Host == "localhost" || uri.Host == "127.0.0.1"))))
                throw new SalesforceException($"Salesforce data source '{Name}': {nameof(Url)} must be an https URL.");
            if (uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || !string.IsNullOrEmpty(uri.UserInfo))
                throw new SalesforceException($"Salesforce data source '{Name}': {nameof(Url)} must be the URL of the org (My Domain) without a path, a query or a fragment.");
            if (!ApiVersionText.IsMatch(ApiVersion))
                throw new SalesforceException($"Salesforce data source '{Name}': {nameof(ApiVersion)} must be in the form of 'number.number' (for example 68.0){Shown(ApiVersion)}.");
            foreach (var name in Objects)
            {
                if (!SalesforceTableDefinition.IsUsableName(name))
                    throw new SalesforceException($"Salesforce data source '{Name}': {nameof(Objects)} must be a comma separated list of API names of objects{Shown(name)}.");
            }
        }

        //設定の誤りの文言に値を出すのは、安全な文字だけで短いときに限る (秘密を別のキーに書き間違えた値などを出さない)
        static string Shown(string value)
            => value.Length is > 0 and <= 40 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') ? $" ('{value}')" : string.Empty;

        /// <summary>
        /// HTTP の送信の口。リダイレクトには従わない (書き込みが GET に化ける・トークンと本文が別のホストへ送られるため)。Cookie は持たない。
        /// 接続は数分で張り直す (DNS の変更に追従する)。
        /// </summary>
        internal static SocketsHttpHandler CreateHandler()
            => new() { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) };

        //同じ接続先・同じ資格情報なら同じ接続 (トークン) を使う。秘密は変えたら別の接続になるように含める
        internal string GetIdentityKey()
            => string.Join("\n", Name, Url, ClientId, ClientSecret, ApiVersion, string.Join(",", Objects), MaxRows, TimeoutSeconds);
    }
}
