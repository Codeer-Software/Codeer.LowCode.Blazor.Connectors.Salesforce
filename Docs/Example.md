# サンプルアプリ (Source/Example) を手元で動かす

`Source/Example` は、コネクターを組み込んだ Web アプリ (Cookie 認証のテンプレート) とデザイナ、そのデザインのプロジェクトです。
Salesforce のモックにつないで、取引先・取引先責任者・商談 (商談品目つき)・納品の一覧・検索・詳細・保存と、集計・フローの実行・ファイル (取引先に付いたファイルの一覧・追加・ダウンロード・外す) を試せます。

| フォルダ | 内容 |
|---|---|
| `LowCodeApp.Server` / `LowCodeApp.Client` / `LowCodeApp.Client.Shared` | Web アプリ。コネクターの組み込みは `LowCodeApp.Server/Infrastructure/DataService.cs` (`DbAccessor` の `Connectors` に `SalesforceConnector` を渡す所)。ファイルのフィールドの組み込みは `LowCodeApp.Server/Program.cs` と `LowCodeApp.Client.Shared/Services/AppInfoService.cs` (`SalesforceFieldsInitializer.Initialize()`)・ダウンロードの口 `LowCodeApp.Server/Controllers/SalesforceFilesController.cs` |
| `LowCodeApp.Designer` | コネクターを組み込んだデザイナ (結線は `App.xaml.cs` と `DbAccessorFactory.cs`) |
| `Design` | デザインのプロジェクト (`app.clprj`)。モジュール `Account` / `Contact` / `Opportunity` / `OpportunityLineItem` / `Delivery` (Salesforce)、`SalesByAccount` (集計の画面)・`AccountCountFlow` (フローの実行の画面)・`SalesforceUser` (Salesforce のユーザー。読むだけ) と `AppUser` (ログインするユーザー・SQLite) |
| `Data/main.sql` | ログインするユーザーの表と、最初のユーザー (admin / admin) と、Salesforce でだけログインするユーザー (モックのユーザー `taro.yamada@example.com`。パスワードなし) |

.NET 10 の SDK が要ります (デザイナとモックは .NET 8)。Elaphos のライセンスを登録したマシンで動かします。
以下のパスは例です。変えるときは、それぞれの設定を同じ値にそろえます。

## 1. モックを起動する

```
dotnet run --project Source/Salesforce.Mock
```

`http://localhost:5083` で待ち受けます。接続文字列は次のとおりで、このあと 2 か所で使います (資格情報はモックの架空のものです)。

```
Provider=Salesforce;Url=http://localhost:5083;ClientId=mock-client-id;ClientSecret=mock-client-secret;ApiVersion=68.0
```

モックを止めるとデータは最初に戻ります。モックの使い方は [SalesforceMock.md](SalesforceMock.md) にあります。

## 2. デザイナの設定を作る

`Source/Example/Design/designer.settings.Development.json` を作ります (リポジトリには入れません)。

```json
{
  "ConnectionStrings": {
    "Main": "Data Source=C:/Codeer.LowCode.Blazor.Local/Data/salesforce_example.db;",
    "Salesforce": "Provider=Salesforce;Url=http://localhost:5083;ClientId=mock-client-id;ClientSecret=mock-client-secret;ApiVersion=68.0"
  },
  "CurrentDeployInfoName": "local",
  "DeployInfo": {
    "local": {
      "DeployMethod": "FileSystem",
      "AppName": "App",
      "Directory": "C:\\Codeer.LowCode.Blazor.Local\\Designs\\Salesforce",
      "AllowCliDeploy": true
    }
  }
}
```

オブジェクトと項目の定義は `Design/ServerFiles/salesforce.Salesforce.metadata.json` (モックの定義から作ったもの) から読みます。デザイナもアプリも Salesforce (モック) には定義を取りに行きません。
モックのデータのファイルを変えたときは、デザイナで Tools > Salesforce のメタ情報を更新 を実行し、デザインをデプロイし直します。

## 3. ログインするユーザーの DB を作る

`C:\Codeer.LowCode.Blazor.Local\Data` のフォルダを作ってから、デザイナをビルドして (WPF なので VS の MSBuild)、`sql` コマンドで `Data/main.sql` を流します。

```
LowCodeApp.Designer.exe sql Source/Example/Design --datasource Main --file Source/Example/Data/main.sql --out sql-result.json
```

## 4. デザインを送る

デザイナで `Source/Example/Design/app.clprj` を開いてデプロイするか、`LowCodeApp.Designer.exe deploy Source/Example/Design` を実行します。`C:\Codeer.LowCode.Blazor.Local\Designs\Salesforce\App.zip` ができます。
メタ情報のファイル (`ServerFiles/`) もこの中に入り、アプリはここから定義を読みます。

## 5. アプリを起動する

Salesforce の接続文字列は `appsettings` に書かず、環境変数で渡します (PowerShell の例)。

```
$env:ConnectionStrings__Salesforce = "Provider=Salesforce;Url=http://localhost:5083;ClientId=mock-client-id;ClientSecret=mock-client-secret;ApiVersion=68.0"
dotnet run --project Source/Example/LowCodeApp.Server --launch-profile http
```

`http://localhost:5085` を開き、admin / admin でログインします。メニューの「取引先」から一覧・検索・詳細・保存を試せます。保存はモックのデータに入ります。

| モジュール | 内容 |
|---|---|
| `Account` (メニューの「取引先」) | `Account`。種別・業種は選択リストを写した Enum (`AccountType` / `AccountIndustry`。画面には表示ラベル、Salesforce には API 値)。詳細に取引先責任者と商談の一覧 (行を押すとその詳細へ) と、ファイル (列 `Files`・Salesforce のファイルのフィールド。「サンプル商事」に 2 つ付いています。足す・外すは保存で反映) |
| `Contact` (「取引先責任者」) | `Contact`。取引先へのリンク (取引先名を表示・取引先名で検索) |
| `Opportunity` (「商談」) | `Opportunity`。取引先へのリンク・フェーズ (Enum `OpportunityStage`)・数式の税込金額 (表示だけ)・楽観ロック (`SystemModstamp`) と、商談品目の一覧 (詳細の中で足す・直す・消す)・納品の一覧。一覧は取引先名と完了予定日で並ぶ (親の項目での並び) |
| `OpportunityLineItem` | 商談品目。商談の詳細の中の一覧の行。合計金額は数式 (表示だけ)。メニューには出しません |
| `Delivery` (「納品」) | カスタムオブジェクト `Delivery__c`。自動採番の納品番号 (表示だけ)・日時 (`SaveAsUtc`)・時刻・複数選択リスト (`Gift;Express` の文字)・状況 (Enum `DeliveryStatus`)・長いテキストエリアの備考 |
| `SalesByAccount` (「取引先別の商談金額」) | 商談の金額を 取引先 × フェーズ で集計するクロス集計 (スクリプトの `ModuleAggregator`)。金額の多い 5 社だけを出す |
| `SalesforceUser` (「Salesforce のユーザー」) | `User`。氏名・メール・部署・有効を読むだけ (作成・更新・削除はしない)。Salesforce のアカウントでのログインの方式 2 で、ユーザーモジュールにするときに使う |
| `AccountCountFlow` (「取引先の件数 (フロー)」) | 業種を選んでボタンを押すと、フロー `CountAccounts` を実行して取引先の件数を出す (ExecuteSqlField のストアドプロシージャ。文は `flow/CountAccounts`)。モックにあるフローなので、実物の組織では同じ API 名の自動起動フロー (入力 `Industry`・出力 `Count`) を作る |

DB とデザインの置き場所は `LowCodeApp.Server/appsettings.Development.json` (`ConnectionStrings:Main`・`DesignFileDirectory`) です。環境変数 `ConnectionStrings__Main`・`DesignFileDirectory` でも上書きできます。

## Salesforce のアカウントでログインする

モックを https つきで起動していれば、ログイン画面の「Salesforce」のボタンからモックのユーザーでログインできます。
ASP.NET Core の開発用証明書を信頼済みにしてから (`dotnet dev-certs https --trust`)、待ち受ける URL に https を足してモックを起動します ([SalesforceMock.md](SalesforceMock.md))。

```
dotnet run --project Source/Salesforce.Mock -- --urls "http://localhost:5083;https://localhost:5084"
```

ログインの設定 (`SalesforceLogin`) はリポジトリに入れず、環境変数か `appsettings.Development.json` で渡します (PowerShell の例。`ClientId`・`ClientSecret` はモックなら空でなければ何でもよい)。

```
$env:SalesforceLogin__ClientId = "mock-client"
$env:SalesforceLogin__ClientSecret = "mock-secret"
$env:SalesforceLogin__Url = "https://localhost:5084"
```

ユーザーモジュールは `AppUser` のままで、Salesforce のユーザーの Id を `AppUser` の SalesforceユーザーID の列 (契約の `ExternalLoginName`) と突き合わせます ([README](../README.md) の方式 1)。
このサンプルの `AppUser` の外部ログイン名は Salesforce の突き合わせ用です (ほかの外部ログインと併用するときは [README](../README.md) の方式 1 のとおり、引く列を分けます)。
モックの画面で「山田 太郎」を選ぶと「山田 太郎」でログインします。ほかのユーザーは `AppUser` に行が無いので「このアカウントは登録されていません」で戻ります。admin / admin のログインもそのまま使えます。

ユーザーモジュールを `SalesforceUser` にする方式 2 も、このサンプルで動きます (デザインの `app.clprj` の `CurrentUserModuleDesignName` を `SalesforceUser` にしてデザインを配り直す)。
ログインの仕組みには `DataService.DbAccess` (Salesforce のコネクターを渡したもの。`ModuleDataIO` に渡すのと同じ) を渡しているので、Salesforce のユーザーをアプリのユーザーとして読めます。
このときモックの画面で選んだユーザーが、そのままアプリのユーザーになります (admin / admin のログインは使えなくなります)。

## 実物の Salesforce につなぐ

サンプルのデザインはモックのオブジェクト (カスタムオブジェクト `Delivery__c` と、`Opportunity` のカスタム項目 `AmountWithTax__c`・`Account` の `AccountCode__c`) とフロー `CountAccounts` を前提にしています。
実物の組織で試すときは、これらを組織に作るか、デザインから外してください。実物の商談品目は価格表エントリ (`PricebookEntryId`) などが要るので、サンプルの商談品目の一覧のままでは追加できません。

1. **デザインのプロジェクトを写す**: `Source/Example/Design` をリポジトリの外のフォルダに写し、以下はその写しで行います (リポジトリのメタ情報のファイルはモックの定義なので、書き換えない)
2. **デザイナの設定**: 写しの `designer.settings.Development.json` に、`Main` の DB・デプロイ先と、実物の接続文字列 (`Url` は My Domain・`Objects` に使うオブジェクト) を書きます。
   秘密を書いたファイルは、終わったら消すか、リポジトリに入らない場所に置きます
3. **メタ情報を実物から更新する**: デザイナで写しの `app.clprj` を開き、Tools > Salesforce のメタ情報を更新 を実行します。選択リストの値が組織と違えば、Enum の定義を直します
4. **ログインするユーザーの DB とデプロイ**: 上の「3.」「4.」と同じ手順を写しに対して行います
5. **アプリを起動する**: 環境変数の接続文字列を実物にして、DB とデザインの置き場所を写しのものにします (`ConnectionStrings__Main`・`DesignFileDirectory`)
