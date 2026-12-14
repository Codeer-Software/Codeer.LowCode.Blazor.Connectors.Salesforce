# Codeer.LowCode.Blazor.Connectors.Salesforce

[Elaphos](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual) (NuGet: `Codeer.LowCode.Blazor`) のモジュールを、Salesforce のオブジェクト (標準オブジェクト・カスタムオブジェクト) に結び付けるコネクターです。

Salesforce をデータソースの 1 つとして登録すると、DB のテーブルと同じ手順で Salesforce のオブジェクトからモジュールを作れます。
一覧・検索・詳細・保存・集計といったいつもの操作が、そのまま Salesforce の読み書きになります。

- 読み出し・検索・集計は SOQL (REST API の `query`)、作成・更新・削除は REST API の sObject の操作
- 認証は OAuth 2.0 のクライアント資格情報フロー (連携用の実行ユーザー 1 人の権限で読み書きします)
- オブジェクトと項目の定義 (メタ情報) はデザイナで取り込み、デザインと一緒にアプリへ配ります (アプリの実行中に定義を取りに行きません)
- レコードに付いたファイル (Salesforce Files) は専用のフィールドで、一覧・追加・ダウンロード・関連付けを外す
- Salesforce 側へのコードの配備 (Apex・パッケージ) は不要
- アプリのログインに Salesforce のアカウントを使うこともできます (下の「Salesforce のアカウントでログインする」)

> 実物の Salesforce での確認は、Developer Edition の組織 1 つで行いました (結果は [Docs/RealOrg-TestResults.md](Docs/RealOrg-TestResults.md))。組織の設定やロケールで挙動が変わる点があるので、本番の前に Sandbox で動作を確かめてください。

## パッケージ

| パッケージ | 入れる先 |
|---|---|
| `Codeer.LowCode.Blazor.Connectors.Salesforce.Server` | アプリ (サーバー) |
| `Codeer.LowCode.Blazor.Connectors.Salesforce.Designer` | デザイナ |
| `Codeer.LowCode.Blazor.Connectors.Salesforce` | クライアント (Blazor) とアプリ (サーバー)。ファイルのフィールドを使うときだけ |

## Salesforce 側の準備

1. **連携用の実行ユーザー**を用意します。読み書きさせたいオブジェクト・項目の権限 (プロファイル・権限セット) と、API の利用の権限を持たせます。
   アプリの利用者が誰であっても、Salesforce にはこのユーザーとして読み書きします。利用者ごとの権限は Elaphos のモジュールの権限で決めます
2. **外部クライアントアプリケーション** (External Client App。既存の接続アプリケーションでも可) を作り、OAuth を有効にして次を設定します
   - OAuth のスコープに API の利用 (`api`) を含める
   - **クライアント資格情報フロー**を有効にし、実行ユーザー (Run As) に 1. のユーザーを割り当てる
3. アプリのコンシューマー鍵 (ClientId) とコンシューマーの秘密 (ClientSecret)、組織の **My Domain の URL** (`https://example.my.salesforce.com`。Sandbox はその Sandbox の My Domain) を控えます

画面の名前・手順は Salesforce の版によって変わります。Salesforce のヘルプの「外部クライアントアプリケーション」「OAuth 2.0 クライアントログイン情報フロー」を見てください。

## 接続文字列

データソースに Salesforce の接続を書きます。`DataSourceType` は `Connector` です。

```json
{
  "Name": "Salesforce",
  "DataSourceType": "Connector",
  "ConnectionString": "Provider=Salesforce;Url=https://example.my.salesforce.com;ClientId=...;ClientSecret=...;ApiVersion=68.0;Objects=Account,Contact,Opportunity,OpportunityLineItem,Delivery__c"
}
```

| キー | 内容 |
|---|---|
| `Provider` | `Salesforce` 固定 (これがあるデータソースだけを Salesforce として扱います) |
| `Url` | 組織の My Domain の URL (`https://` 必須。パス・問い合わせは付けない)。トークンをここから取ります |
| `ClientId` / `ClientSecret` | 外部クライアントアプリケーションのコンシューマー鍵と秘密 |
| `ApiVersion` | REST API の版 (既定 `68.0`)。組織が対応していない版ならメタ情報の更新がエラーになります |
| `Objects` | メタ情報に取り込むオブジェクトの API 名 (カンマ区切り)。**指定をお勧めします** (下記) |
| `MaxRows` | ページングなしの読み出し・コネクターがメモリで処理するときに受け取る行の上限 (既定 10000)。超えたら黙って切らずにエラーにします |
| `TimeoutSeconds` | 1 回の要求のタイムアウト (秒。既定 100) |

`Objects` を書かないと、組織のオブジェクトの一覧から「照会できる・隠されていない・カスタム設定でない・共有や履歴などの付随オブジェクトでない・カスタムかページレイアウトを持つ」ものを取り込みます。
Salesforce に「業務用のオブジェクト」を表す印は無いので、これは目安です。要らないオブジェクトが入ったり、要るものが漏れたりするので、使うオブジェクトを `Objects` に並べてください。

秘密 (`ClientSecret`) を含むので、接続文字列は `appsettings.json` に書かず、環境変数 (`ConnectionStrings__Salesforce`) やシークレットの保管場所から渡してください。
デザイナの接続文字列は、リポジトリに入れない `designer.settings.Development.json` に書きます。

## アプリとデザイナへの組み込み

アプリとデザイナの `DbAccessor` に、Salesforce のコネクター (`SalesforceConnector`) を渡します (`Connectors`)。

```csharp
//アプリ (サーバー。定義は、配られたデザインに入ったメタ情報のファイルから読む)
var metadataFile = SalesforceMetadataFile.FromDeployedDesign(designFileDirectory);
var db = new DbAccessor(dataSources)
{
    Connectors = SalesforceConnection.FromDataSources(dataSources).Select(e => new SalesforceConnector(e, metadataFile)).ToArray(),
};
```

```csharp
//デザイナ (IDbAccessorFactory の実装。定義は、Tools > Salesforce のメタ情報を更新 でプロジェクトに保存したファイルから読む)
var db = new DbAccessor(dataSources) { Connectors = SalesforceDesignerInitializer.CreateConnectors(dataSources) };
```

デザイナのアプリの `OnStartup` で、`base.OnStartup(e)` の前に `SalesforceDesignerInitializer.Initialize(DesignerEnvironment)`、後に `SalesforceDesignerInitializer.Setup(DesignerEnvironment)` を呼びます。
`Initialize` は AI 用の仕様ドキュメント (`Salesforce.md`) を登録し、`Setup` はメニュー Tools > Salesforce のメタ情報を更新 と、接続文字列の誤り・メタ情報が無いときのデザインチェックを足します。

ファイルのフィールドを使うときは、クライアント (Blazor) とサーバーに `Codeer.LowCode.Blazor.Connectors.Salesforce` を追加し、起動時に `SalesforceFieldsInitializer.Initialize()` を呼びます
(クライアントとサーバーの両方。デザイナは `.Designer` が呼びます)。ダウンロードの口はアプリに置きます。手順は下の「ファイル (Salesforce Files)」にあります。

`SalesforceConnection` は HTTP の接続とアクセストークンを持ちます。`FromDataSources` は同じ設定に同じ接続を返すので、要求ごとに呼んで構いません。

## メタ情報の更新

デザイナのメニュー **Tools > Salesforce のメタ情報を更新** で、Salesforce からオブジェクトと項目の定義 (describe) を読み、デザインのプロジェクトのサーバー専用ファイル `ServerFiles/salesforce.<データソース名>.metadata.json` に保存します。
このファイルはデザインと一緒にアプリへ配られ (App.zip に入ります)、デザイナもアプリもここから定義を読みます。接続先・鍵・秘密・トークンは入りません。

Salesforce でオブジェクトや項目・選択リストの値を変えたら、メタ情報を更新してデザインをデプロイし直してください。ファイルに無いオブジェクトのモジュールは「メタ情報を更新してください」というエラーになります。
デザイナを使わずに更新するときは、`SalesforceMetadataFile.UpdateAsync(接続, プロジェクトのフォルダ)` を呼びます。

## 型の対応

| Salesforce の型 | 列の型 (.NET) | フィールドの例 |
|---|---|---|
| `id` / `reference` | string | Id / LinkField |
| `string` / `textarea` / `phone` / `url` / `email` / `combobox` / `encryptedstring` | string | TextField |
| `picklist` | string (API 値) | SelectField + Enum (値 = API 値・表示 = ラベル) |
| `multipicklist` | string (`a;b`) | TextField |
| `boolean` | bool | BooleanField |
| `int` / `long` | long | NumberField |
| `double` / `currency` / `percent` | decimal | NumberField |
| `date` | DateOnly | DateField |
| `time` | TimeOnly | TimeField |
| `datetime` | DateTime (UTC の時点) | DateTimeField (`SaveAsUtc: true`) |

`base64`・`address`・`location` などの型の項目は取り込みません (住所は構成する項目 `BillingCity` などを使います)。
表示ラベルではなく API 名 (`Account`・`Delivery__c`・`Status__c`) がモジュールのテーブル名・列名になります。

## フロー・Apex の実行

ExecuteSqlField のストアドプロシージャで、Salesforce の**自動起動フロー**と**呼び出し可能 Apex** (`@InvocableMethod` のクラス) を実行できます。
ExecuteSqlField の種類をストアドプロシージャにし、文に処理の名前を書きます。

| 文 | 実行するもの |
|---|---|
| `flow/<フローの API 名>` | 自動起動フロー (`POST actions/custom/flow/<API 名>`) |
| `apex/<クラス名>` | 呼び出し可能 Apex (`POST actions/custom/apex/<クラス名>`) |

- 名前に使えるのは英数字と `_` です (名前空間つきの `ns__Name` も可)。ほかの形の文はエラーになり、Salesforce には送りません。Apex REST (`/services/apexrest/...`) は呼べません
- 入力・入出力のパラメータが、フローの入力の変数・Apex の引数になります (パラメータの名前 = 変数名)。値の書き方は保存と同じです (日付 `yyyy-MM-dd`・日時は UTC・数値・true / false・空は null)
- 出力・入出力のパラメータには、フローの出力の変数の同じ名前の値が入ります (無ければ空)。Apex の戻り値 (`output`) は「実行の結果」と方向が戻り値のパラメータに入ります
- 出力の値は Salesforce が返した JSON の値のまま (文字・数・真偽) です。日時は文字で返るので、TextField で受けてください
  (DateTimeField に結ぶと、本体がサーバーのタイムゾーンの時刻として読むので、時刻がずれます)
- フロー・Apex が失敗した (`isSuccess` が false) ときは、保存がエラーになります (`SalesforceException`。種類は `InvalidRequest`・メッセージに Salesforce のエラーの文言)。無い名前は `SalesforceErrorKind.NotFound` です。
  利用者の画面に出す文言はアプリ (ホスト) が決めます。Example は、本番では種類ごとの固定の文言を出し、Salesforce の文言はログに残します (開発時は原文を出します)
- 日時の引数は UTC で送ります。値の `DateTime` の Kind が Unspecified のときは、UTC の時刻として送ります (Local は UTC に換算します)。
  表を持たない実行用のモジュールの DateTimeField は、`SaveAsUtc` をオンにしてください (オフだと、画面の時刻がそのまま UTC の時刻として送られます)
- 実行は送り直しません。応答を受け取れなかったときは「結果が分からない」エラーです。トランザクションに入らないので、行の保存と一緒に動かす設定で処理が失敗しても、先に書いた行は残ります (`UnrevertedRecords` で分かります)
- 連携用の実行ユーザーに、フローの実行・Apex クラスへのアクセスの権限が要ります

表を持たない実行用のモジュール (入力のフィールド・結果のフィールド・ボタンだけ) に置くと、ボタンでフローだけを動かせます。見本は Example の `AccountCountFlow` です。

## ファイル (Salesforce Files)

レコードに付いたファイルを、**Salesforce のファイルのフィールド** (`SalesforceFilesField`) で一覧・追加・ダウンロード・関連付けを外す、ができます。

ファイルを付けられるオブジェクトには、メタ情報の更新で疑似の列 `Files` ができます (付けられるかどうかは Salesforce の `ContentDocumentLink` の定義から決めます。連携用の実行ユーザーにその定義が見えなければ、どのオブジェクトにもできません)。
デザイナでこの列からフィールドを作ると、Salesforce のファイルのフィールドになります。手で置くときは、ツールボックスの「Salesforce のファイル」を置いて `DbColumn` を `Files` にします。

| 設定 | 内容 |
|---|---|
| `DbColumn` | `Files` |
| `MaxFileSizeMB` | 1 ファイルの大きさの上限 (MB。既定 10)。超えたファイルは画面で足せません |

- 足したファイル・外したファイルは、レコードの保存で Salesforce に送ります。レコードのほかの項目を保存した後に、外す → 足す の順です
- **外すのはレコードとの関連付けだけです。** ファイルそのものは Salesforce に残ります (ほかのレコードにも付いていれば、そちらはそのままです)
- 途中で失敗すると保存はエラー (`SalesforceErrorKind.WriteResultUnknown`) になりますが、レコードの項目と、そこまでに外した・足したファイルは保存されたままです (送り直しません)。画面を読み直して確かめてください。
  新規のレコードでこのエラーになったときは、レコードは作られています (そのまま保存し直すと、もう 1 件できます)
- 外すファイルが、もうそのレコードに付いていない (ほかの人が先に外した・前の保存で外れていた) ときは、エラーにせず飛ばします
- 0 バイトのファイルは足せません
- **1 回の保存で足せる大きさの目安は、合計で約 20 MB です。** 足したファイルは全部、Base64 にして 1 つの保存の要求に入ります (約 1.4 倍になります)。ASP.NET Core の要求の本文の既定の上限は約 28.6 MB です。
  同じモジュールに ExecuteSqlField か JsonField があると、値が保存の要求に 2 回入るので、目安は約 10 MB です。
  それより多く足すときは、アプリ (ホスト) で保存の口の本文の上限を上げてください (コネクターは合計を確かめません)。Salesforce 側の上限は 1 ファイル 37.5 MB (JSON の本文の Base64 で送る場合) です
- 一覧に出る名前は、Salesforce のタイトルに拡張子を付けたものです。名前 → 関連付けの Id の順に並びます
- `Files` の列は検索・並び・集計・LinkField / ListField の結び付けには使えません (エラーになります)。一覧のレイアウトに置くと、行ごとのファイルを 1 回の照会でまとめて読みます。
  一覧の列にするなら、その列の並べ替えをオフにしてください (`CanUserSort: false`。オンのまま見出しを押すとエラーになります)
- レコードのコピーではファイルを写しません。レコードを削除しても、コネクターはファイルに何もしません
- 連携用の実行ユーザーに見えるファイルだけが出ます。利用者ごとの権限は、モジュールとこのフィールドの権限で決めます

### ダウンロードの口

フィールドは `api/salesforce/files/download?module=...&id=...&field=...&versionId=...` (`SalesforceFilesFieldDesign.DownloadUrl`) を GET します。アプリ (サーバー) にこの口を置き、`SalesforceFiles.GetFileAsync` を呼びます。
`GetFileAsync` は、利用者の権限でそのレコードとフィールドを読めて、`versionId` がそのレコードのファイルのときだけ中身を返します (それ以外は null)。

```csharp
[Authorize]
[HttpGet(SalesforceFilesFieldDesign.DownloadUrl)]
public async Task<IActionResult> DownloadAsync(string? module, string? id, string? field, string? versionId)
{
    var file = await SalesforceFiles.GetFileAsync(dbAccessor, moduleDataIO, designData, module, id, field, versionId);
    if (file == null) return NotFound();
    Response.Headers.XContentTypeOptions = "nosniff";
    return File(file.Content, "application/octet-stream", fileName);  //fileName は file.FileName からパスの区切り・制御文字を外したもの
}
```

見本は Example の `LowCodeApp.Server/Controllers/SalesforceFilesController.cs` です。ブラウザで開かせず保存させる (`application/octet-stream`・添付・`nosniff`) ようにしてください。名前は利用者が付けたものです。

## Salesforce のアカウントでログインする

Salesforce は OpenID Connect のプロバイダになれます。コネクターの `SalesforceLoginProvider` (`.Server`) をアプリの外部ログインの対応表に足すと、
ログイン画面に「Salesforce」のボタンが出て、Salesforce のアカウントでアプリにログインできます (Extras の Entra ID / Google と同じ外部ログインの口 `IExternalLoginProvider` の Salesforce 版)。

> 実物の Salesforce では、Developer Edition の組織 1 つで方式 1 (下記) のログインを確かめました (結果は [Docs/RealOrg-TestResults.md](Docs/RealOrg-TestResults.md))。
> 方式 2 は手元のモックでだけ確かめています。本番の前に Sandbox で確かめてください。

**本人は Salesforce のユーザーの Id (`user_id`) で決めます。メールやユーザー名は突き合わせに使いません。**
ユーザー名やメールは変えられるので、変わらないユーザーの Id をユーザー名 (アプリのユーザーと突き合わせる値) にします。
Id はログインの後に Salesforce のユーザー情報 (UserInfo) から読みます。ID トークンの `sub` (利用者を表す URL) の末尾がその Id と合わないときは、ログインさせません。

ログインした人をアプリのどのユーザーにするかで、2 つの方式があります。

| | 方式 1: ユーザーの表は DB | 方式 2: Salesforce のユーザーをアプリのユーザーにする |
|---|---|---|
| ユーザーモジュール | DB の表 (`AppUser` など) | Salesforce の `User` のモジュール |
| 突き合わせ | ユーザーの Id と、ユーザーの表の外部ログイン名の列 | ユーザーの Id と、`User` の Id |
| ユーザーの登録 | アプリの側で行を作る (行の無い人はログインできない) | 要らない (Salesforce のユーザーがそのままアプリのユーザー) |
| パスワードのログイン | 併用できる | できない (パスワードの列を持たない) |
| セッションの失効 (DbColumnSessionStamp) | 使える | 使えない |

### Salesforce 側の準備

- **外部クライアントアプリケーション**で OAuth を有効にし、ブラウザーを経由する認可コードフロー (Web サーバーフロー) で使えるようにします
- コールバック URL に `https://<アプリのホスト>/signin-salesforce` を書きます
- OAuth のスコープに `openid` と、`profile`・`email` を含む項目を選びます (アプリは `openid profile email` を要求します)
- PKCE を必須にしてかまいません (アプリは PKCE を付けて要求します)。Web サーバーフローの秘密も必須にしてかまいません (アプリは ClientSecret を送ります)
- コンシューマー鍵 (ClientId) とコンシューマーの秘密 (ClientSecret) を控えます
- アプリは ID トークンの署名・発行者・宛先・期限・nonce を確かめます

確かめた組織では、ログイン専用の外部クライアントアプリケーションを作り (認可コードフロー・PKCE 必須・Web サーバーフローの秘密必須・クライアント資格情報フローはオフ)、
登録の画面で openid と、id・profile・email・address・phone をまとめた項目を選びました。初回のログインでは、Salesforce がアクセスを許可するかを聞く画面を出しました。

データソースの接続 (クライアント資格情報フロー) とは別の設定にします。同じ外部クライアントアプリケーションに両方を持たせることもできると見ていますが、確かめていません (確かめたのは別のアプリにした構成です)。
画面の名前・手順は Salesforce の版によって変わります。Salesforce のヘルプで、外部クライアントアプリケーションと Web サーバーフロー (Web Server Flow) の説明を見てください。

ログアウトはアプリのログアウトだけです (アプリのログイン画面に戻ります。Salesforce のログアウトはしません)。

### アプリの設定

ホストの外部ログインの対応表 (`Source/Example` では `Extras/ExternalLoginTable.cs`) に 1 行足し、設定は `appsettings.json` の `SalesforceLogin` に書きます。
ClientSecret は `appsettings.Development.json` か環境変数 (`SalesforceLogin__ClientSecret`) に置き、リポジトリに入れないでください。

```csharp
if (config.SalesforceLogin.IsConfigured) list.Add(new SalesforceLoginProvider(config.SalesforceLogin));
```

```json
{
  "SalesforceLogin": {
    "ClientId": "<外部クライアントアプリケーションのコンシューマー鍵>",
    "ClientSecret": "<コンシューマーの秘密>",
    "Url": "https://example.my.salesforce.com"
  }
}
```

| キー | 書く値 |
|---|---|
| `ClientId` / `ClientSecret` | 外部クライアントアプリケーションの値。`ClientId` が空ならログインのボタンは出ない |
| `Url` | 組織の My Domain の URL (データソースの `Url` と同じ。Sandbox はその Sandbox の My Domain)。`<Url>/.well-known/openid-configuration` を読む |
| `DisplayName` | (任意) ボタンに出す名前。空なら `Salesforce` |

`Url` は https でないと動きません (ASP.NET Core の OpenID Connect が https でしか設定を読まないため)。手元のモックで試すときも https で起動します ([Docs/SalesforceMock.md](Docs/SalesforceMock.md))。

### 方式 1: ユーザーの表は DB

ユーザーモジュール (`AppUser` など) にユーザーの Id を入れるフィールド (TextField など) を足し、ログインアカウントの契約 (`LoginAccount`) の `ExternalLoginName` にそのフィールドを選びます。
Salesforce でログインした人のユーザーの Id が、どれかの行のそのフィールドと一致すればその行のユーザーになります。一致する行が無ければ、ログイン画面に「このアカウントは登録されていません」で戻ります。

**ユーザーの Id は 18 桁のものを入れてください。** ログインで受け取る Id は 18 桁です。Salesforce の画面の URL に出る 15 桁の Id では一致しません。
パスワードのログイン (`LoginName` / `PasswordHash`) はそのまま使えます。パスワードを持たない行 (Salesforce でだけログインする人) も作れます。

**外部ログイン名の列 (`ExternalLoginName`) は、外部ログインの全部で共通の 1 列です。** Entra ID / Google など、ほかの外部ログインはこの列をメールや UPN と突き合わせます。
Salesforce のユーザーの Id を入れると、ほかの外部ログインはその列で本人を見つけられなくなります。
併用するときは、ホストの `ExternalLoginUserResolver` で `identity.Provider` ごとに引く列を分けてください
(Salesforce のときだけ Id の列 = `FindByExternalLoginNameAsync`、ほかはログイン ID の列 = `FindByLoginNameAsync` など)。

### 方式 2: Salesforce のユーザーをアプリのユーザーにする

デザインのユーザーモジュール (`CurrentUserModuleDesignName`) を、Salesforce の `User` のモジュールにします (Example の `SalesforceUser`)。

| フィールド | DbColumn | |
|---|---|---|
| Id (IdField) | `Id` | Salesforce のユーザーの Id がアプリのユーザーの Id になる |
| 表示名 (TextField) | `Name` | 画面に出す名前 |
| メール (TextField) | `Email` | ユーザーのメール |
| LoginAccount (ログインアカウントの契約) | | `LoginName` = メール、`ExternalLoginName` = Id、`DisplayName` = 表示名。パスワード・有効フラグ・セッションの印は選ばない |

- モジュールは読むだけにします (CanCreate / CanUpdate / CanDelete をオフ)。ユーザーの登録・無効化は Salesforce でします
- **Salesforce でユーザーを無効にしても、すでにログインしている人は、アプリのログインの有効期間 (Cookie) が切れるまでアプリを使えます。** 止まるのは、次に Salesforce のログインを通るときです。
  早く止めたいときは、ホストの Cookie の有効期間を短くしてください (Example は 8 時間で、使っている間は延びます)
- データソースの連携用の実行ユーザーに `User` を読む権限が要ります (ログインする人の権限ではありません)。接続文字列に `Objects` を書くときは `User` も入れてください
- パスワードのログインはできません。管理者もパスワードでは入れないので、最初から Salesforce でログインできる人をそろえておきます
- セッションの失効 (DbColumnSessionStamp) は使えません (ログインの仕組みは、Salesforce のようなコネクターのデータソースではユーザーの行を読むことだけに対応していて、セッションの印には対応していません。契約で選ぶとエラーになります)

**ホストの結線**: ログインの仕組み (Extras の `LoginAccountStore`) は、ユーザーの行をモジュールの読み書きを通さずに、ホストから渡された `IDbAccessor` で読みます。
方式 2 では、そこに Salesforce のコネクターを渡した `DbAccessor` (`ModuleDataIO` に渡すのと同じもの) を渡してください。コネクターを渡していない `DbAccessor` を渡すと、Salesforce のデータソースを DB として開こうとしてログインが失敗します。
`Source/Example` では `DataService` にコネクターを渡した `DbAccess` を 1 つだけ持たせ、`ModuleDataIO`・ログイン (パスワード・外部ログイン・Cookie の照合)・一時ファイルの管理に渡しています。

**ログインした人と、Salesforce への読み書きをするユーザーは別です。**
Salesforce への読み書きは、ログインした人ではなく、データソースの連携用の実行ユーザーの権限で行われます。利用者ごとの権限は Elaphos のモジュールの権限で決めます。

## 動きと制限

- **保存はレコード 1 件ごとに確定します。** 1 回の保存で複数のレコードを書く画面 (親と子の一覧) で途中が失敗すると、そこまでに書いたレコードは残ります。
  残ったレコードは保存の結果 (`ModuleSubmitResult.UnrevertedRecords`) で分かります
- 書き込みは送り直しません。送ったあと応答を受け取れなかったとき・Salesforce が 5xx を返したときは「結果が分からない」エラー (`SalesforceErrorKind.WriteResultUnknown`) にします。Salesforce で保存されたかを確かめてからやり直してください
- 読み出しは、混雑・一時的な障害 (429・5xx・通信の失敗) のとき 3 回までやり直します。トークンが切れたら取り直して 1 回だけ送り直します
- **楽観ロック**は最終更新日時 (`SystemModstamp` / `LastModifiedDate`) で行います (OptimisticLockingField の `IncrementVersion` は false)。保存の直前に読み直して比べ、保存の要求にも `If-Unmodified-Since` を付けます。
  **日時は秒までなので、読んだのと同じ秒の中で入った別の更新は見つけられません**
- 削除はごみ箱へ移す削除です。削除済みの行は読み出しに出ません (ごみ箱の行の読み出し・復元はしません)。
  更新・削除の相手の行が無い (Salesforce が 404 を返す) ときは、更新は失敗・削除は何もしません。404 以外で返るエラーは、Salesforce の文言のままエラーにします
- 検索・並びは Salesforce の項目の性質に従います。検索の条件にできない項目 (長いテキストエリアなど)・並べられない項目 (複数選択リストなど) を使うとエラーになります。
  選択リストは等しい・等しくない・候補の中のどれか、だけです。複数選択リストは、値を `;` でつないだ文字 (`Gift;Express`) のままの等しい・等しくない・空欄の判定だけです (候補の中のどれか、は使えません)
- 親への参照でたどれる項目 (`Account.Name` など) の表示・検索・並びは SOQL の親へのドット記法で、子の一覧の項目での検索は副照会で書きます。書けない形は、コネクターが相手のオブジェクトを先に読んで値を集めます (`MaxRows` まで)
- 2,000 件より先のページ・Salesforce の GROUP BY で書けない集計は、行を読んでコネクターが処理します (`MaxRows` まで)
- 並びのうち、2 つ目以降の並びが LinkField 越しの項目のとき・LinkField 越しの項目の並びが 2 つ以上あるとき・親へのドット記法で書けない LinkField 越しの項目で並べるときは、
  条件に合う行を全部読んでコネクターが並べます (`MaxRows` まで)。先頭の 1 つだけが LinkField 越しの項目の並びは、Salesforce に並べさせます
  (その項目が空の行 = リンク先が無い行・リンク先の項目が空の行は、昇順で先頭・降順で末尾にまとまります。空の行と空でない行を別々に読むので、照会は 2 回です)
- Id・参照の項目の条件には 15 桁の Id も使えます (18 桁の Id と同じ行に合います)
- **文字の項目に Id を入れて LinkField や一覧で結ぶときは、18 桁の Id を入れてください。** 文字の項目は大文字・小文字を区別せずに比べるので、
  大文字・小文字だけ違う別のレコードがありうる 15 桁の Id は、どのレコードとも結びません (18 桁の Id は大文字・小文字が違っていても同じレコードに結びます)。
  大文字・小文字を区別しない文字の項目と、区別する設定の文字の項目 (一意の項目) を結ぶことはできません (エラーになります)
- LinkField・ListField で結べる項目の組は、同じ種類どうし (文字と文字・数値と数値・日付と日付・日時と日時・Id / 参照どうし)、Id / 参照と文字、数値と文字です。
  それ以外の組 (日付と文字など) と、チェックボックス・時刻・複数選択リストの項目で結ぶ設計はエラーになります。数値の項目どうしでも、整数の項目には小数の値は結びません
- 重複なしの件数・最小・最大は、大文字・小文字を区別しない文字の項目 (選択リストも) では行を読んでコネクターが集計します (`MaxRows` まで。重複なしの件数は大文字・小文字だけ違う値を 1 つと数えます)。
  LinkField 越しのチェックボックスを軸にした集計も、リンク先が無い行がありうるときは行を読んで集計します (リンク先が無い行は空欄の組)
- **文字の比較・グループ・並びは、連携ユーザーのロケールの照合に従います** (Salesforce が比べるため)。ロケールが ja_JP のとき、
  検索の等しい・含むは大文字・小文字と英字の全角・半角を区別せず、ひらがな・カタカナ・半角カナは区別します。en_US では英字の全角・半角も区別します。
  コネクターがメモリで比べる・並べるとき (上の `MaxRows` までの処理) は、大文字・小文字だけを区別しない文字の並び順の比較です (Id と、大文字・小文字を区別する設定の項目は区別します)
- **ja_JP では、文字の項目を軸にした集計で、グループの件数が検索で絞った件数と合わないことがあります。** Salesforce の集計は、ひらがな・カタカナ・半角カナ
  (`か`・`カ`・`ｶ`) や英字の全角・半角 (`A`・`Ａ`) を 1 つのグループにまとめます (グループの値はそのうちの 1 つ)。一方、検索の等しいはかなの違いを区別するので、
  グループの値で絞ると件数が少なくなります。選択リスト・参照の項目の軸では起きません。en_US では、集計も検索と同じ規則です
- 1 回の照会の URL が長すぎる (値の多い条件など) ときは、照会を分けます
- 使えないもの: QueryField のモジュール・SQL 文の ExecuteSqlField (ストアドプロシージャはフロー・Apex の実行。上記)・Apex REST・退避つきの削除・ファイルそのものの削除と版の履歴・レコードタイプごとの選択リストの候補・外部 ID での upsert・
  利用者本人の Salesforce の権限での読み書き。予定は [Docs/TODO.md](Docs/TODO.md) にあります

## モックとサンプル

Salesforce の組織が無くても、手元で動くモック (`dotnet run --project Source/Salesforce.Mock`) にアプリとデザイナをつないで試せます。使い方と、実物と違う点は [Docs/SalesforceMock.md](Docs/SalesforceMock.md) にあります。

コネクターを組み込んだ Web アプリとデザインのサンプルが `Source/Example` にあります。モックにつないで動かす手順は [Docs/Example.md](Docs/Example.md) にあります。

## ライセンス

MIT
