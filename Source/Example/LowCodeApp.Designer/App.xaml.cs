using Codeer.LowCode.Blazor.Connectors.Salesforce.Designer;
using Codeer.LowCode.Blazor.Designer;
using Codeer.LowCode.Blazor.Extras.Designer;
using Microsoft.Extensions.DependencyInjection;
using System.Windows;

namespace LowCodeApp.Designer;

public partial class App : DesignerApp
{
    protected override void OnStartup(StartupEventArgs e)
    {
        //DB への接続 (Salesforce のデータソースは DbAccessorFactory でコネクターを渡す)
        Services.AddSingleton<IDbAccessorFactory, DbAccessorFactory>();

        //Extras のフィールド (Example/Design のユーザーモジュールのログイン設定)
        ExtrasDesignerInitializer.Initialize(BlazorRuntime);

        //Salesforce: AI 用の仕様ドキュメントの登録と、メタ情報をファイルから読む設定。base.OnStartup より前に呼ぶ
        SalesforceDesignerInitializer.Initialize(DesignerEnvironment);

        base.OnStartup(e);

        //Salesforce: メニュー Tools > Salesforce のメタ情報を更新と、接続文字列・メタ情報のデザインチェック。base.OnStartup の後に呼ぶ
        SalesforceDesignerInitializer.Setup(DesignerEnvironment);
    }
}
