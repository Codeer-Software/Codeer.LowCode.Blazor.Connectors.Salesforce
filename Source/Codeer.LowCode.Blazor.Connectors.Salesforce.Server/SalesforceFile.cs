namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Server
{
    /// <summary>ファイル (Salesforce Files) 1 つ (<see cref="SalesforceFiles.GetFileAsync"/> の結果)。</summary>
    public sealed class SalesforceFile
    {
        internal SalesforceFile(string fileName, byte[] content)
        {
            FileName = fileName;
            Content = content;
        }

        /// <summary>
        /// ファイル名 (フィールドの値の一覧の Name = Salesforce の Title に、付いていなければ拡張子を足したもの)。
        /// 応答のヘッダに入れるときはホストが安全な形にする。
        /// </summary>
        public string FileName { get; }

        /// <summary>中身。</summary>
        public byte[] Content { get; }
    }
}
