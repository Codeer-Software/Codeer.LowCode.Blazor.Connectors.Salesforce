using Codeer.LowCode.Blazor.Repository.Data;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce
{
    /// <summary>
    /// ファイルのフィールドのデータ。Value は JSON の文字。
    /// 読んだ値はその行に付いているファイルの一覧 [{"LinkId","VersionId","Name","Size"}...]。
    /// 保存で送る値は、足すファイルと外す関連付け {"Add":[{"Name","Base64"}],"Remove":["LinkId"]}。
    /// </summary>
    public class SalesforceFilesFieldData() : ValueFieldDataBase<string>(typeof(SalesforceFilesFieldData).FullName!), ICloneable<SalesforceFilesFieldData>
    {
        public SalesforceFilesFieldData Clone() => (SalesforceFilesFieldData)MemberwiseClone();
    }
}
