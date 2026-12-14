# Codeer.LowCode.Blazor.Connectors.Salesforce - Project Guide

引き継ぎの入口は `Docs/Handover.md` (人が読む引き継ぎ。いまの状態・準備・次にやること)。

## プロジェクト概要

製品名は Elaphos (旧称 Codeer.LowCode.Blazor。文中の CLB はその略)。パッケージ ID・名前空間・リポジトリ名は `Codeer.LowCode.Blazor` のまま。

Elaphos のモジュールを Salesforce のオブジェクト (標準オブジェクト・カスタムオブジェクト) に結び付けるコネクター。
NuGet パッケージ `Codeer.LowCode.Blazor.Connectors.Salesforce.Server` / `Codeer.LowCode.Blazor.Connectors.Salesforce.Designer` / `Codeer.LowCode.Blazor.Connectors.Salesforce` (クライアント用。ファイルのフィールド) (MIT) として配布する。

- **ターゲット**: .NET 8.0 / C# (Nullable 有効, ImplicitUsings 有効)。Example の Web アプリだけ net10
- **本体**: NuGet パッケージ `Codeer.LowCode.Blazor` で参照する (ビルドとテストはパッケージだけでできる。参照するパッケージは全部 nuget.org にあり、リポに NuGet.config は無い)。
  本体のソース (社内のリポジトリ `Codeer.LowCode.Blazor`。公開していない) は参照用で、直接編集しない。
  コネクターの約束は、マニュアルの「データソースのコネクターを作る」(https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual/blob/main/JP/user_code/data_source_connector.md) にある。
  本体のソースが手元にあれば、`DataIO/Connectors/` の doc コメントが正本
- **作りの手本**: FileMaker 版 (https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.FileMaker) / NetSuite 版 (https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.NetSuite)
  (同じ構成の先行コネクター。プロジェクトの分け方・csproj・テストのハーネス・Example・Designer の結線はここに揃える)。
  SeleniumTest / DesignerTest は desknet's NEO 版 (https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.DeskNets) と同じ形。手元に無ければこのリポの隣に clone して読む
- **現在地と次にやること**: `Docs/Handover.md` と `Docs/TODO.md`
- **利用者向けドキュメント**: `README.md` / モックは `Docs/SalesforceMock.md` / サンプルは `Docs/Example.md`
- **TODO**: `Docs/TODO.md` (これから対応する予定のもの)
- **調査資料**: `Docs/04-Salesforce-API.md` (API の資料) / `Docs/Bk/04-Salesforce-Design.md` (実装前の設計メモ。実装とは違う) / `Docs/05-Research-Request.md` (追加調査の依頼) /
  `Docs/05-Salesforce-Research-Answers.md` (05 への回答。公式資料・公開された応答による。実組織での測定は 0 件) / `Docs/05-Salesforce-Public-Examples.json` (回答が引いた公開の応答例)

## リポジトリ構成

```
Source/
├── Codeer.LowCode.Blazor.Connectors.Salesforce.slnx
├── Codeer.LowCode.Blazor.Connectors.Salesforce.Server/   # サーバー側ライブラリ (WPF に依存しない。ログインのために Extras.Server を参照するので ASP.NET Core に依存する)
│   ├── SalesforceConnector.cs           # 本体の IDataSourceConnector / IDataSourceProcedureConnector の実装 (公開の入口)。表の定義・読み出し・集計・作成・更新・削除・フロー / Apex の実行 (CallProcedureAsync)。ファイルの列 (Files) の読み書きもここで差し込む
│   ├── SalesforceConnection.cs          # 接続 1 つ: トークン・送信 (再試行・エラーの分類)・メタ情報の読み出し (versions / sobjects / describe)・照会・行の作成 / 更新 / 削除・アクションの実行 (InvokeActionAsync)
│   ├── SalesforceConnectionSettings.cs  # ConnectionString "Provider=Salesforce;..." の読み取り
│   ├── SalesforceTableDefinition.cs     # describe → 表と列の定義 (型の対応・読み取り専用・filterable / sortable などの性質)
│   ├── SalesforceMetadataFile.cs        # 定義を保存したファイル (デザインのサーバー専用ファイル。デザイナ = FromProject / アプリ = FromDeployedDesign・UpdateAsync で更新)
│   ├── SoqlBuilder.cs                   # 本体の部品 (ConnectorSelectQuery / ConnectorAggregateQuery / 条件) → 読み出し・集計の計画
│   ├── Soql.cs                          # 計画と条件の構文木 (FilterNode)・WHERE / ORDER BY の書き出し・リテラル・値の読み取り
│   ├── SoqlExecutor.cs                  # 計画の実行 (値を集める条件の読み替え・照会の分割・メモリでの並び / 結合 / 集計・OFFSET 2,000 より先のページ)
│   ├── SalesforceFiles.cs               # ファイル (Salesforce Files): 列 Files の値の読み書き (関連付けの照会・追加・外す) と、ダウンロード (GetFileAsync = 公開の入口。権限つきで行を読んでから中身を取る) / SalesforceFile.cs = その戻り値
│   ├── SalesforceLoginProvider.cs       # Salesforce のアカウントでアプリにログインする (Extras の OidcLoginProvider の派生 + SalesforceLoginSettings)。下の「Salesforce のアカウントでのログイン」
│   └── SalesforceException.cs           # SalesforceErrorKind (NotSupported / Authentication / NotFound / InvalidRequest / ServiceUnavailable / WriteResultUnknown / LimitExceeded / Unknown)
├── Codeer.LowCode.Blazor.Connectors.Salesforce/          # クライアント用 (Razor クラスライブラリ)。ファイルのフィールド (SalesforceFilesFieldDesign / Data / SalesforceFilesField / Component) と SalesforceFieldsInitializer
├── Codeer.LowCode.Blazor.Connectors.Salesforce.Designer/ # デザイナ用 (WPF)。SpecDocs の登録・メタ情報の更新メニュー・デザイナ用のコネクター
│   ├── SalesforceDesignerInitializer.cs # Initialize(env) = SpecDocs の登録とフィールドの読み込み / Setup(env) = Tools のメニュー (メタ情報の更新)・デザインチェックの案内・列 Files (型の名前 salesforce_files) → ファイルのフィールドの対応 (AddDbColumnTransformHandler) / CreateConnectors (DbAccessor の Connectors に渡すコネクター。定義はプロジェクトのサーバー専用ファイルから読む)
│   │                                    # 接続文字列が誤っているデータソースは CreateConnectors が飛ばし (開いても落ちない)、使っていればデザインチェックに「接続文字列に誤りがあります」を 1 件。
│   │                                    # メタ情報のファイルが無い (表が 1 つも読めない) データソースを使っていれば「メタ情報を更新してください」を 1 件。プロジェクトを開いていなければ CreateConnectors は空
│   └── SpecDocs/Salesforce.md           # AI が Salesforce のモジュールを設計するための仕様 (デザイン側のことだけを書く)
├── Salesforce.Mock/                                      # Salesforce の REST API のモック (ASP.NET Core・メモリ上のデータ・自前の SOQL の評価器)。パッケージにしない
│                                                         # MockOidc.cs = ログインの OpenID Connect のプロバイダの代わり (discovery・authorize・token の authorization_code・userinfo・/id/keys)
├── Codeer.LowCode.Blazor.Connectors.Salesforce.Test/     # NUnit。HTTP の偽物 (Harness/FakeSalesforce) の単体テストと、モック + 本体の ModuleDataIO の結合テスト (Mock*Test)
│                                                         # 結合テストは同じ操作を SQLite (Harness/SqliteMirror) で行って結果を突き合わせる (Harness/DifferentialFixture)。モックの切り替えは既定と Reversed の 2 通り
├── Codeer.LowCode.Blazor.Connectors.Salesforce.DesignerTest/ # NUnit の GUI テスト。Example のデザイナを起動して Friendly で操作する (Tools > Salesforce のメタ情報を更新・表からのモジュール作成・デザインチェック)
├── Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest/ # NUnit のブラウザテスト (ヘッドレス Chrome)。Example の Web アプリを別プロセスで起動して操作する (モックはテストのプロセスの中・実物の組織は Live)
└── Example/                                              # サンプル (パッケージにしない)。動かし方は Docs/Example.md
    ├── LowCodeApp.Designer/         # コネクターを組み込んだデザイナ (WPF・net8)。結線の見本 (App.xaml.cs / DbAccessorFactory.cs)
    ├── LowCodeApp.Server/ LowCodeApp.Client/ LowCodeApp.Client.Shared/   # Web アプリ (net10)。NetSuite / FileMaker の Example (Starter の Cookie ホストを書き出したもの) と同じ
    │                                # テンプレートとの違い: DataService.cs の DbAccessor の Connectors に SalesforceConnector を渡す結線 (定義は SalesforceMetadataFile.FromDeployedDesign)・.Server の ProjectReference・
    │                                # appsettings (Main = SQLite / Salesforce)・ExceptionHandlerUtils の SalesforceException の文言 (本番だけ。種類ごとの日本語)・
    │                                # ファイルのダウンロードの口 (Controllers/SalesforceFilesController.cs)・SalesforceFieldsInitializer.Initialize() (Server の Program.cs と Client.Shared の AppInfoService.cs)・Client.Shared の ProjectReference・
    │                                # Salesforce のログイン (SystemConfig.SalesforceLogin・Extras/ExternalLoginTable.cs の 1 行・appsettings の空の SalesforceLogin)
    │                                # Salesforce の接続文字列は appsettings に書かない (環境変数 ConnectionStrings__Salesforce)
    ├── Design/                      # デザインのプロジェクト。Account (ファイルのフィールド) / Contact / Opportunity (楽観ロック・商談品目と納品の一覧) / OpportunityLineItem / Delivery (Delivery__c) (Salesforce)・
    │                                # SalesByAccount (集計 = ModuleAggregator のクロス集計)・AccountCountFlow (フローの実行 = ExecuteSqlField のストアドプロシージャ)・SalesforceUser (User。読むだけ。ログインの方式 2 のユーザーモジュール)・
    │                                # AppUser (SQLite。ExternalLoginName = SalesforceユーザーID)・Enums (選択リストを写したもの)・ServerFiles/salesforce.Salesforce.metadata.json (モックの定義)
    └── Data/main.sql                # ログインするユーザーの表と admin / admin と taro.yamada (Salesforce のログイン専用。モックの yamada の Id)
```

パッケージは 3 つ: サーバーは `.Server`、デザイナは `.Designer` (`.Server` とクライアント用に依存)、クライアント (Blazor) とサーバーに入れる `Codeer.LowCode.Blazor.Connectors.Salesforce` (ファイルのフィールド。使わないアプリには要らない)。
クライアント用は `.Server` を参照しない (逆も)。`.Server` はフィールドを型名の文字 (`SalesforceFiles.FilesFieldDesignTypeFullName`) で見分ける。

## ビルド・テスト

```bash
cd Source
MSBUILDDISABLENODEREUSE=1 dotnet build Codeer.LowCode.Blazor.Connectors.Salesforce.Server -m:1
MSBUILDDISABLENODEREUSE=1 dotnet test Codeer.LowCode.Blazor.Connectors.Salesforce.Test -m:1
```

テストは `Salesforce.Mock` も参照してビルドする (結合テストはモックの `mock-data.json` を使う)。結合テストだけ流すなら `--filter "FullyQualifiedName~Mock"`。

`.Designer` と `Example/LowCodeApp.Designer` は WPF なので dotnet CLI ではなく VS の MSBuild でビルドする
(`"<VS の MSBuild.exe>" <csproj> -restore -m:1 -v:m -p:UseSharedCompilation=false`)。
MSBuild.exe の場所は VS の版とエディションで変わる (例: VS 2026 Professional なら `C:/Program Files/Microsoft Visual Studio/18/Professional/MSBuild/Current/Bin/MSBuild.exe`)。
slnx の全体と Example の Web アプリ (net10) は VS 2026 (18) の MSBuild が要る。

### GUI テスト (DesignerTest)

`DesignerTest` も WPF なので VS の MSBuild でビルドする (DesignerTest をビルドすると Example のデザイナも先にビルドされる)。
テストの実行は別コマンドで `dotnet test --no-build`。

```bash
cd Source
MSBUILDDISABLENODEREUSE=1 "<VS の MSBuild.exe>" Codeer.LowCode.Blazor.Connectors.Salesforce.DesignerTest/Codeer.LowCode.Blazor.Connectors.Salesforce.DesignerTest.csproj -restore -m:1 -v:m -p:UseSharedCompilation=false
dotnet test Codeer.LowCode.Blazor.Connectors.Salesforce.DesignerTest/bin/Debug/net8.0-windows/Codeer.LowCode.Blazor.Connectors.Salesforce.DesignerTest.dll --no-build --filter "TestCategory!=SalesforceLive"
```

- 実行するとデザイナの画面が実際に立ち上がる (テストごとに起動して閉じる)。操作中はマウス・キーボードに触らない
- CLB のライセンスを登録したマシンで動かす (起動時のライセンス確認を通る前提)
- モックはテストのプロセスの中で Kestrel に立てる (127.0.0.1 の空きポート・テストの間だけ)。項目を足す・消すときは、データの JSON (mock-data.json) を差し替えて同じポートで立て直す
- デザインのプロジェクトはテストごとの一時フォルダに `Example/Design` を写したもの (Example/Design そのものは変えない)。設定 `designer.settings.Development.json` はその写しに書き、テストの後にフォルダごと消す
- デザイナのプロセスには環境変数 `ConnectionStrings__*` を渡さない (テストを動かす環境に実物の組織の接続文字列があっても、モックのテストは写しの設定ファイルの接続文字列だけでつなぐ)
- 1 回の起動に上限 (120 秒) があり、超えるとそのテストが起動したデザイナだけを止める (プロセス名で一括に止めない)
- WebView (Blazor) の中は WPF のラッパーで触れないので、表からのモジュール作成とデザインチェックは対象プロセスの中の API を直接呼ぶ
  (作成は DB から取り込むときと同じ変換 `DbColumnFieldConverter.ConvertForModule` + デザイナの保存)。Id → Id のフィールド、`Files` → ファイルのフィールド、日時 → `SaveAsUtc` の日時のフィールドになることを確かめる
- 更新したメタ情報のファイルは `Example/Design/ServerFiles/salesforce.Salesforce.metadata.json` と同じ内容になることを確かめる (モックの定義を変えたら、Example のファイルもメニューで更新し直す)
- デザインチェックは Example の Salesforce のモジュールだけを見る (`AppUser` は SQLite で、一時の SQLite に表が無いので指摘が出る)
- 接続文字列の誤りのテスト (`UpdateMetadata_WithInvalidConnectionString_*`): 誤りのあるデータソースは飛ばし、デザインチェックで知らせる (デザイナは落ちない)
- 実物の組織 (`Live_*`・カテゴリ `SalesforceLive`) は `SALESFORCE_RUN_LIVE=1` のときだけ (無ければ Ignore。`ConnectionStrings__Salesforce` が無ければ設定不足で失敗)。
  接続文字列 (`Objects` はテストが Account / Contact / Opportunity / OpportunityLineItem / Delivery__c / CLBTest__c / CLBWriteTest__c に決め直す) を一時フォルダの設定に書いてメタ情報を更新するだけで、データは書かない。
  接続文字列・URL・鍵・秘密はテストの出力に出さない。手元で流すときは SeleniumTest と同じく、同じ PowerShell で環境変数を入れてから `dotnet test ... --no-build --filter "TestCategory=SalesforceLive"`

### ブラウザのテスト (SeleniumTest)

```bash
cd Source
MSBUILDDISABLENODEREUSE=1 dotnet build Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest -m:1
dotnet test Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest --no-build
```

- ビルドすると Example の Server も同じ構成 (Debug / Release) でビルドされ、テストはその出力 (`bin/<構成>/net10.0`) を `dotnet` で起動する。CLB のライセンスを登録したマシンで動かす
- モックはテストのプロセスの中で Kestrel に立てる (127.0.0.1 の空きポート)。一時フォルダに SQLite (`Example/Data/main.sql`) と App.zip (`Example/Design` から作る) を作り、設定は環境変数で Web アプリに渡す。
  Salesforce の接続文字列 (`ConnectionStrings__Salesforce`) はいつも上書きして渡す (テストを動かす環境に実物の組織の接続文字列があっても、モックのシナリオは実物につながない)
- 一覧・検索はモックの初期データ (mock-data.json) を前提にしている。保存の結果はモックのデータ (`MockSalesforce.GetRows` など) で確かめる。ページ送りはモックに行を足して確かめ、終わったら消す
- 画面の変化は条件待ち (上限 30 秒 = `WebDriverManager.WaitTimeout`)。超えたらフリーズとして失敗にする。失敗するとスクリーンショット (出力の `TestResults`) とサーバーの出力が残る
- モックのシナリオ (`Scenario`) は SetUpFixture (`ScenarioSetUp`) がモック・Web アプリ・Chrome を 1 つずつ立てる。取引先 (一覧・検索・ページ送り・詳細・作成 / 更新 / 削除・楽観ロック)・ファイル・商談 (親の項目での並び・商談品目の一覧の編集)・集計・フローの画面を操作する
- ファイルのフィールドの文言は画面の言語で変わるので、ボタンと印はアイコン・クラス (`i.bi-x-circle`・`.badge.bg-info` / `.badge.bg-danger`) で探す
- ログイン (`Scenario/SalesforceLoginTest`) は SetUpFixture を使わず、テストが自分でモックを https (`MockServer.StartAsync(https: true)`・`OidcUrl`) で立て、`SalesforceLogin__*` を渡して Web アプリを起動する。
  ASP.NET Core の開発用証明書を信頼済みにしたマシンで動かす (`dotnet dev-certs https --trust`)。方式 2 は App.zip の `app.clprj` の `CurrentUserModuleDesignName` を `SalesforceUser` に書き換えて確かめる
- 実物の組織 (`Live/LiveAccountTest`・カテゴリ `SalesforceLive`) は `SALESFORCE_RUN_LIVE=1` のときだけ (無ければ Ignore。`ConnectionStrings__Salesforce` が無ければ設定不足で失敗)。
  `Example/Design` を一時フォルダに写し、写しのメタ情報を実物の組織から作り直して (`SalesforceMetadataFile.UpdateAsync`。取り込むオブジェクトは接続文字列の `Objects` をテストが決め直す) から起動する。
  取引先の画面 (既存の取引先 `CLB Files Test` のファイルのダウンロード・一時の取引先の作成 / 更新 / ファイルの追加と外す / 削除)・フロー `CountAccounts`・集計の画面を操作する。
  既存の行は読むだけ。書くのは `CLB-RUN-<GUID>` の取引先とファイルだけで、失敗しても後始末 (コネクターで直接削除。ファイルは関連付けを外しても残るので `ContentDocument` ごと消す) する。
  接続文字列・URL・鍵・秘密はテストの出力に出さない (サーバーの出力は伏せてから出す)。手元で流すときは同じ PowerShell で
  `$env:ConnectionStrings__Salesforce = [Environment]::GetEnvironmentVariable('ConnectionStrings__Salesforce','User'); $env:SALESFORCE_RUN_LIVE='1'` としてから `dotnet test ... --no-build --filter "TestCategory=SalesforceLive"`
  (接続文字列をユーザーの環境変数に置いている場合。置いていなければ `Docs/Set-SalesforceTestConnection.ps1` でそのセッションに入れる)。
  実物の組織に要る準備 (オブジェクト・項目・フロー・Apex・権限セット・取引先 `CLB Files Test` とファイル 2 つ) は `Docs/SalesforceTestMetadata/`。
  新しい組織からテスト環境を作る手順は `Docs/TestEnvironment.md` (`Docs/ChatGPT-Salesforce-Setup*.md` は前任者の準備の経緯の資料)

### リリース (NuGet パッケージ)

- 公開済み (2026-12-07): `.Server` 0.1.1・`.Designer` 0.1.0・クライアント用 0.1.0。製品の csproj が参照する本体は `Codeer.LowCode.Blazor` 1.3.79・`Codeer.LowCode.Blazor.Designer` 1.3.77
  (Example とテストは本体 1.3.80。集計の Enum の表示名の不具合が直った版)
- 3 つの csproj は `GeneratePackageOnBuild`。VS 2026 (18) の MSBuild で Release の Rebuild をして作る。`.Designer` は `.Server` とクライアント用を ProjectReference で作り直すので、`.Designer` を最後にする
- 未公開 (ログインの追加): `.Server` 0.1.2 (Extras.Server 0.39.0 を参照)・`.Designer` 0.1.1 (SpecDocs だけ)。クライアント用は変更なし (0.1.0 のまま)
- 変えたパッケージだけ版を上げる (変更の無いパッケージは上げない)。公開済みの版の番号で作り直さない。上の未公開の版は、公開するまではその番号のまま変更を足してよい
- `PackageReleaseNotes` は英語で、その版の変更だけ (前の版の文は消す)。書く前に nuget.org の公開済みの版を確かめる
- 本体の版を上げるときは、`.Server`・クライアント用・`.Designer` の参照をそろえる (`.Designer` は本体の Designer パッケージも)

## 設計: 本体のコネクター (IDataSourceConnector) として載せる (REST API + SOQL)

本体がモジュールの読み書きを表と列の言葉の部品 (`ConnectorSelectQuery` など) にして渡し、コネクターが SOQL と sObject の操作に訳す。
権限・論理削除の除外は本体が条件に合成済み。コネクターは渡された条件を Salesforce で評価できる形に書き、書けない部分はメモリで評価する (結果を変えない)。

### 設定

接続文字列 (`DataSourceType` は `Connector`):

| キー | 内容 |
|---|---|
| `Provider` | `Salesforce` (これがあるデータソースだけを Salesforce として扱う) |
| `Url` | My Domain の URL。`https` 必須 (`http` は localhost / 127.0.0.1 だけ = モック用)。パス・問い合わせは不可 |
| `ClientId` / `ClientSecret` | 外部クライアントアプリケーションの鍵と秘密 |
| `ApiVersion` | 既定 `68.0`。メタ情報の更新で版の一覧にあるかを確かめる |
| `Objects` | メタ情報に取り込むオブジェクト (カンマ区切り)。省略時は sobjects の一覧から選ぶ (下記) |
| `MaxRows` | ページングなしの読み出し・メモリで処理するときに読む行の上限 (既定 10000)。超えたらエラー |
| `TimeoutSeconds` | 1 回の要求のタイムアウト (既定 100) |

`SalesforceConnection.FromDataSources` は同じ設定に同じ接続 (トークンの持ち合わせ) を返す。正しくない設定は既存の接続に相乗りする前に例外。

### 名前と型

- 表の名前 = オブジェクトの API 名、列の名前 = 項目の API 名。名前は `^[A-Za-z][A-Za-z0-9_]*$` だけを受け付ける (SOQL・URL に囲まずに書くため)
- 型: `id` / `reference` / 文字の系統 / `picklist` / `multipicklist` → string、`boolean` → bool (空にならない)、`int` / `long` → long、`double` / `currency` / `percent` → decimal、
  `date` → DateOnly、`time` → TimeOnly、`datetime` → DateTime (`IsUtcInstant`)。`RawDbTypeName` は `salesforce_<型>`。`base64` / `address` / `location` などは列にしない
- 必須の項目も null を許す列として見せる (必須は Salesforce が保存のときに確かめる)。書けない項目 (createable / updateable でない・数式・自動採番) は読み取り専用

### 読み出しの読み替え (SoqlBuilder / Soql / SoqlExecutor)

- 否定は空の行の扱いを明示して書く: `(F != null AND F != 'x')`・`(F != null AND F NOT IN (...))`・`(F != null AND (NOT F LIKE '...'))`、空を含む否定は `(F = null OR F NOT IN (...))`。後置の `NOT LIKE` は書かない
- AND / OR はいつも括弧で囲む (根だけ除く)
- 部分一致 (LIKE) は文字の項目だけ。選択リストは等しい・等しくない・In だけ。複数選択リストは `a;b` の文字のままの等しい・等しくない・空の判定だけ (In はエラー。`INCLUDES` は意味が違うので使わない)。
  filterable / sortable でない項目の条件・並びはエラー
- 「列が空でない」は 1 つの関数 (`Soql.NotEmptyTerms`) で書く: 親の項目は、空にできる参照の全部の段の `参照の列 != null` と `項目 != null` を and でつなぐ
  (`Account.Parent.Name` なら `AccountId != null AND Account.ParentId != null AND Account.Parent.Name != null`。親の無い行で `親.項目 != null` / `!= 値` がどう評価されるかに頼らない)。
  等しくない (`!=`)・否定の部分一致・どれにも一致しない (`NOT IN`)・空でないの判定・並びの 2 分割の空でない側 (`Soql.Empty`) の全部がこれを使う
- チェックボックスの空の判定は列に書かない (自分の表のチェックボックスは空にならない)。親の項目のチェックボックスは、空にできる参照の全部の段の `!= null` だけを書く
  (`Account.Owner.IsActive` で取引先だけが空にできるなら `AccountId != null`。親の無い行で false と比べて合わないように。参照がどの段も空にできなければ何も足さない)
- 並びは `ASC NULLS FIRST` / `DESC NULLS LAST` を必ず書く。ページングつきは最後に Id。メモリでの並びも同じ空の位置 (最後は Id)
- 先頭の並びが、空の行がありうる親の項目 (参照のどこかの段か、項目そのものが空にできる。`Owner.Department` のように参照が空にできなくても項目が空にできれば当たる。
  分けないのは参照の全部の段と項目そのものが空にできないときだけ = `SoqlColumn.IsParentFieldThatMayBeEmpty`) のときは、並びの列が空の行と空でない行を別の照会で読んでつなぐ (空の位置を Salesforce に任せない)。
  空の側は `Account.X = null` (親の無い行も、親はあるが項目が空の行も合う = メモリで並べるときの「空の値」と同じ行)、空でない側は `AccountId != null AND Account.X != null`
  (空にできる参照の全部の段と項目。親の無い行での `!=` の挙動に頼らない)。空の側は残りの並びだけで並べる。チェックボックスは空の判定を書けないので親の有無 (`AccountId = null` / `!= null`) で分ける。
  2 つ目以降の並びにそういう親の項目がある・2 つ以上あるときは、条件に合う行を全部読んでメモリで並べる (`MaxRows` まで)
- OFFSET は 2,000 まで。それより先のページは先頭から読んで捨てる (`MaxRows` まで)
- 続き (`nextRecordsUrl`) は `done` だけで判断し、`/services/data/vX/query/` の下だけをたどる
- 件数は `SELECT COUNT()` の `totalSize` (LIMIT つきの照会の `totalSize` は使わない)。`records` が null でも [] でもよい
- 結合 (リンク) は親のドット記法 (5 段・1 照会 55 関係まで)。それ以外の結合は結合元の値を集めて結合先を読み、メモリで突き合わせる
- **2 つの列の値の突き合わせの規則は 1 つ (`ColumnMatch`)**。表示の結合 (`ReadJoinAsync`)・結合先の列での条件と一覧をまたぐ条件 (値を集めて `列 IN (値, ...)` に読み替える = `ResolveCoreAsync`。SOQL でもメモリの評価でも)・
  GROUP BY の細かい集計の結合が、同じ `ColumnMatch` の `Comparer` / `Key` / `Literal` を使う (規則を場所ごとに書かない):
  - どちらかが大文字小文字を区別しない文字の列なら区別しない。両方が区別する列 (Id・参照・`caseSensitive`) のときだけ区別する
  - 15 桁の Id を 18 桁に直すのは、両方が Id・参照の列のときだけ。文字の列に入れた Id は 18 桁のものだけが Id・参照の列の値と等しい
    (15 桁の Id には大文字小文字だけ違う別のレコードがありうるので、区別しない文字の列では取り違える。18 桁の Id には無い)。
    Id・参照の列で探すときは、文字の列の値を 18 桁の正しい Id (大文字小文字は末尾 3 文字から戻す = `Soql.LongIdOf`) にして書く。文字の列で探すときは値をそのまま書く (Salesforce は文字の列を区別せずに比べる)
  - 数の列と文字の列 (本体の `ConnectorJoin.CompareAsText`) は、数の文字の表現 (`FormatNumber`: `1`・`1.5`) とちょうど同じ文字だけが等しい (`"01"`・`"1.0"` はどの数とも等しくない = `LiteralFor`)。
    整数の列には整数の表現だけ (`"1.5"` はどの整数とも等しくない。小数のリテラルを整数の項目に書かない)
    数の値も同じ (小数の列の値 1.5 は整数の列のどの行とも等しくない)
  - 突き合わせてよい列の組は、同じ種類どうし (文字と文字・数と数・日付と日付・日時と日時・Id / 参照どうし)・Id / 参照と文字・数と文字だけ。それ以外は計画を作る時点で断る (`ColumnMatch.Check`。列名つき)。
    チェックボックス・時刻・複数選択リストの列は同じ種類どうしでも断る (チェックボックスは `B = null` が false の行に合うので、値の並びとの一致を書けない。複数選択リストは IN を書けない)。
    文字どうしでも、区別しない列と区別する列 (`caseSensitive`) は断る (Salesforce は前者を区別せず・後者を区別して比べるので、値を探す向きで結果が変わる)
- 1 つの列と値の突き合わせ (本体の In・`ValuesNode`) は列の規則 (`Soql.Key`: Id・参照の列は 15 桁の値を 18 桁に直す・文字は列の `TextComparer`)
- 一覧をまたぐ条件 (exists) は、and だけでつながる位置の 2 つまでを半結合 `Id IN (SELECT 参照 FROM 子 WHERE 参照 != null ...)` にする。反結合 (`NOT IN`) は外の列が Id のときだけ。
  副照会は 3,000 文字まで。Task / Event / EventAttendee / Attachment / Note / ActivityHistory / OpenActivity は副照会にしない。書けないものは子を読んで値を集め `IN (値, ...)` に読み替える
- 1 回の照会の URL は 10,000 バイト (`MaxUrlBytes`) に収める。条件が収まらないときは、収まる条件だけを照会に書き、残りは読んだ行をメモリで評価する (値の多い一致は組に分けて読む・Id で重ねを除く)
- 列の種類で書けない値 (数の列に、数の文字の表現でない文字・Id の形でない値など) は送らず、その列のどの行とも一致しない扱い
- 値の読み取り: 数は JSON の字句から (指数表記も読む)、日時は `Z` / `+0000` / `+09:00` のどれも UTC にする

### 集計

`SELECT 軸, COUNT(Id), SUM(...) ... GROUP BY ...` で Salesforce に集計させ、HAVING・並び・上限はメモリで行う (書かない)。
日時の列の期間の軸は `DAY_ONLY` / `HOUR_IN_DAY` (UTC の日と時) で細かく分けて読み、本体が渡す時差 (60 分の倍数のとき) を当ててメモリで丸める。
GROUP BY で書けないもの (groupable でない軸・親の無い行がありうる親のチェックボックスの軸 (親の無い行が false の組に入るか空の組に入るか分からない)・チェックボックス / 時刻 / 複数選択リストの集計・
大文字小文字を区別しない文字の列 (単一の選択リストも。複数選択リストは軸の表示名の MIN も書かない) の重複なしの件数・最小・最大 (大文字小文字だけ違う値をどう数えるか・どれを返すか分からないので書かない。Id・参照・`caseSensitive`・数・日付の列は書く。
軸の表示名のための MIN はグループの中で同じ値なので書く)・まとめ直せない平均や重複なしの件数・結合先の列の合計など・軸の列そのものの集計・
1 回の照会に書けない条件・1 回の応答に収まらない結果) は行を読んでメモリで集計する (`MaxRows` まで)。
GROUP BY が文字をどうまとめるか (大文字小文字だけ違う値を 1 つのグループにするか) には頼らない: 読んだグループはいつも自分の規則 (`TupleKey`: 区別しない列は区別しない) でまとめ直す。
まとめ直すと 1 つの組に読んだグループが複数入り、まとめ直せない値 (平均・重複なしの件数) があるときは、行を読んでメモリで集計し直す (`HasSplitGroups`)。
GROUP BY の無い集計で行が 0 件のとき、0 行の応答と「件数 0 の 1 行」の応答のどちらでも同じ結果にする。メモリの並びの空の値は昇順で後・降順で先。

### 書き込み

- 作成: `POST sobjects/{表}`。createable でない列と null の値は送らない (Salesforce の既定値に任せる)。成功は 201 + 本文の `id` だけ。ほかの 2xx・Id を読めない応答は結果不明
- 更新: `PATCH sobjects/{表}/{Id}` (204)。updateable でない列に値があれば、先の照会で今の値を読み、同じなら送らずに通す (本体は一覧の行の更新にも親への結び付き = 主従の親の参照の値を入れて送る)・違えば InvalidRequest。`LastModifiedDate` / `SystemModstamp` は送らない。チェックボックスの null は false で送る。404 / 412 は「書けなかった」
- 削除: `DELETE sobjects/{表}/{Id}` (204)。無い行 (404) は何もしない
- 更新・削除で「行が無い」として握るのは HTTP 404 のときだけ。404 以外の `NOT_FOUND` / `ENTITY_IS_DELETED` (400 など。参照先が削除済み、のような別の原因がありうる) は例外にして Salesforce の文言を出す
- 版・条件のある更新と、送る列の無い更新は、先に照会で行を確かめる
- 楽観ロックの版が最終更新日時 (`SystemModstamp` / `LastModifiedDate`) のときは、両方を秒に切り捨てて比べ、遅いほうを `If-Unmodified-Since` に付けて送る
  (Salesforce が比べるのがどちらの列でも、読んだ後の更新だけが弾かれる)。それ以外の版は照会での確認だけ (確かめてから書くまでの間の更新は見つけない)
- 書き込みは送り直さない。5xx・応答が無い・想定外の 2xx は `WriteResultUnknown`。ただし `UNABLE_TO_LOCK_ROW` は実行されていないので ServiceUnavailable
- トランザクションに入らない (1 件ずつ確定)。保存が失敗したら本体が書いた行を `UnrevertedRecords` に載せる

### フロー・呼び出し可能 Apex の実行 (2026-12-07)

- **ExecuteSqlField のストアドプロシージャ (`CommandType = StoredProcedure`・文 = 処理の名前) を、自動起動フローか呼び出し可能 Apex の実行にする。** 公開の API は足さない (呼ぶ側が無い)。
  本体の `ExecuteSqlFieldDataIO` が `ConnectorProcedureCall` を組む → `SalesforceConnector.CallProcedureAsync` (`IDataSourceProcedureConnector`) → `SalesforceConnection.InvokeActionAsync` → `POST actions/custom/flow/{API 名}` / `actions/custom/apex/{クラス名}`
- 名前は `flow/<フローの API 名>` か `apex/<クラス名>` だけ (前置きは小文字)。名前は英数字と `_` (名前空間の `ns__Name` も)。ほかの形は送らずに `SalesforceException` (InvalidRequest。トークンも取りに行かない)。Apex REST (`/services/apexrest`) は対象外
- 要求: 本文 `{"inputs":[{ 引数名: 値, ... }]}` (引数なしでも `{"inputs":[{}]}`)。値は書き込みと同じ書き方 (空 = null・長さ 0 の文字も null・日付 `yyyy-MM-dd`・日時は UTC の `yyyy-MM-ddTHH:mm:ss.fffZ`・時刻 `HH:mm:ss.fffZ`・数は数で末尾の 0 を落とす・bool)。列の型が無いので値の .NET の型で書く (`WriteArgument`)
- 応答: 配列の先頭の要素の `isSuccess` / `outputValues` / `errors`。HTTP 200 かつ `isSuccess` true のときだけ成功。`isSuccess` false の結果 (400 でも 200 でも) と、`isSuccess` true でも 400 は InvalidRequest (メッセージに `errors[].message` をつないだもの・ErrorCode は `errors[0].statusCode`)。
  結果の配列でない 400 (エラーの封筒) もエラーコードによらず InvalidRequest (文言とエラーコードはほかの要求と同じ読み方。400 の `NOT_FOUND`・`UNABLE_TO_LOCK_ROW` も)、404 は NotFound、200 で結果を読めない・201 などほかの 2xx は結果不明 (`WriteResultUnknown`)
- 結果: `OutputValues` は `OutputNames` の順に `outputValues[名前]` (無ければ null)。値は JSON の型のまま (文字・整数は long・ほかの数は decimal・bool・null。オブジェクトと配列は JSON の文字)。`ReturnValue` は `outputValues` の `output` (呼び出し可能 Apex の戻り値の名前。無ければ null)。
  日時の出力は文字のまま返す (列の型が無いので日時とは分からない)。DateTimeField に結ぶと本体がサーバーのタイムゾーンの時刻として読むのでずれる = TextField で受ける (README・SpecDocs に記載。DateTimeField で受けるのは TODO)
- 送り直さない (書き込みと同じ送信経路。送ったあと応答が無い・5xx・想定外の 2xx は `WriteResultUnknown`。401 はトークンを取り直して 1 回だけ送り直す)。
  行の保存と一緒に動かす設定で、行を書いた後に処理が失敗したら、書いた行は本体が `UnrevertedRecords` に載せる。フロー・Apex が Salesforce に書いたものは本体は知らない
- テスト: `SalesforceActionTest` (`CallProcedureAsync` を偽の HTTP で。要求・応答・エラー) / `MockActionTest` (モックを相手に本体の `ModuleDataIO` の保存から)

### ファイル (Salesforce Files) (2026-12-07)

レコードに付いたファイルを、疑似の列 `Files` と専用のフィールド (`SalesforceFilesField`) で扱う。一覧・追加・ダウンロード・関連付けを外す、の 4 つだけ。

- **疑似の列 `Files`** (文字・空可・`RawDbTypeName` = `salesforce_files`)。メタ情報の更新で `ContentDocumentLink` を describe し、`LinkedEntityId.referenceTo` に入るオブジェクトだけメタ情報のファイルに `"Files": true` を書く。
  describe できない (404 = 無い・403 = 権限が無い) ならどれにも付けない (例外にしない)。それ以外の 200 でない結果 (5xx など) は例外にしてメタ情報を保存しない (一時的な障害で `Files` の無いメタ情報に書き換えない)。
  同じ名前の実の項目があるオブジェクトには足さない。実行時に describe しない。
  `Objects` に `ContentDocumentLink` が無ければ、この describe を別の composite/batch で 1 回足す (あればその結果を使う)
- **読む**: `Files` が読む列にあるときだけ。主表の列から `Files` を外して (Id を足して) 行を読み、行の Id をまとめて 1 種類の照会で関連付けを読む
  (`SELECT Id, LinkedEntityId, ContentDocument.Title, ContentDocument.FileExtension, ContentDocument.ContentSize, ContentDocument.LatestPublishedVersionId FROM ContentDocumentLink WHERE LinkedEntityId IN (...)`。URL に収まるよう Id を組に分ける)。
  値は行ごとの JSON の文字 `[{"LinkId","VersionId","Name","Size"}]` (無ければ `[]`)。`Name` は Title に拡張子 (`.FileExtension`) が付いていなければ足す (大文字小文字を区別せずに見る)。順は Name → LinkId (序数)。
  読む関連付けは `MaxRows` まで (超えたらエラー)。親 (ContentDocument) を読めない関連付けは名前なし・Size 0 で出す
- **条件・並び・集計・結合に使うと `SalesforceException` (NotSupported)** (`SoqlBuilder.CheckNotFiles`)。結合先の表の `Files` を読む列にするのも同じ。
  件数 (`Count`) は列を見ない既存の動作のまま (列が `Files` でも断らない)
- **書く値**: `{"Add":[{"Name","Base64"}],"Remove":["<LinkId>"]}`。Add も Remove も無い・JSON のオブジェクトでない値 (読んだ値の配列・null) は「送らない」。
  形の誤り (JSON として読めない文字・Add / Remove が配列でない・Name が無い・Base64 を読めない・0 バイト・Remove が Id の形でない) は、何も送る前に InvalidRequest
- **書き込みの順**: ほかの列の作成 / 更新 (楽観ロックを含む) が成功した後に、Remove → Add。ほかの列が無い更新は PATCH を送らず、先の照会で行を確かめる (送る列の無い更新と同じ)。作成は Add だけ (Remove があれば InvalidRequest)。
  Add = `POST sobjects/ContentVersion` `{Title, PathOnClient, VersionData (Base64), FirstPublishLocationId}` (Title は名前の最後の `.` より前・`.` が無い / 先頭だけなら名前の全部。PathOnClient は名前)。
  Remove = その行の関連付けを照会で読み (`SELECT Id FROM ContentDocumentLink WHERE LinkedEntityId = '<Id>'`)、その中にあるものだけ `DELETE sobjects/ContentDocumentLink/{LinkId}` (404 は成功)。
  照会に無い LinkId は「もう外れている」として飛ばし、残りの Remove と Add を続ける (ほかの行の関連付けと、もう無い関連付けは照会で区別できない。どちらも DELETE しないので、ほかの行の関連付けは消えない。
  エラーにすると、途中で失敗した保存のやり直し・ほかの人が先に外した場合に保存が通らなくなる)。Id の形でないものは送る前に InvalidRequest。
  消すのは関連付けだけ (ファイルそのもの = ContentDocument は消さない。ほかのレコードとの関連付けも残る)
- **途中の失敗は例外** (メッセージに「行は保存されたがファイルは全部は保存されていない」)。行は書けていて、外した / 足した分も戻らない。送り直さない。
  **種類は元の種類によらず `WriteResultUnknown`** (ステータス・エラーコードは元のまま。元の種類は文言と InnerException)。ホストは種類ごとの固定の文言を出すので、
  ServiceUnavailable などのままだと「時間をおいてやり直してください」になり、新規のレコードが二重にできる。行を書く前の断り (値の形の誤り) は InvalidRequest のまま。
  コネクターの呼び出しが例外で終わるので、その行は本体の `UnrevertedRecords` に載らない (本体の約束どおり例外で伝える)
- **行の削除ではファイルに何もしない** (関連付けがどうなるかは Salesforce に任せる)
- **ダウンロード**: `SalesforceFiles.GetFileAsync(db, io, designData, module, id, field, versionId)` → `SalesforceFile?` (FileMaker の `GetContainerAsync` と同じ手順: モジュールとフィールドを設計から引く → 本体の `ModuleDataIO` で権限つきで 1 行読む →
  読めた値 (その利用者に見えるファイルの一覧) に `versionId` があるときだけ `GET sobjects/ContentVersion/{Id}/VersionData`)。満たせなければ null (理由を分けない)。Controller はホストに置く (Example の `SalesforceFilesController`)
- **フィールド** (クライアント用パッケージ): `SalesforceFilesFieldDesign` (`DbColumn`・`MaxFileSizeMB` 既定 10・検索の部品なし・コピーで写さない = `IConfirmCopyFieldDesign.NeedCopy` false)。0 バイトのファイルは足せない。
  送る値の JSON は Base64 の `+` を `\u002B` にしない (`UnsafeRelaxedJsonEscaping`。値の文字を膨らませない。ホストが要求の本文にするときのエスケープは別)。
  足したファイルは全部が Base64 で 1 つの保存の要求に入る (合計のチェックはしない。ASP.NET Core の本文の既定の上限 約 28.6 MB → 合計 約 20 MB が目安。同じモジュールに ExecuteSqlField か JsonField があると、値が要求に 2 回入るので約 10 MB。README に記載)。
  保存の後に本体が読み直さず、送ったデータのまま初期化する経路 (利用者がモジュールを読めない設定 = `Module.SubmitAfterAsync` の `!CanUserReadThisModule()`) では、値が変更の形のまま来る。
  `InitializeDataAsync` は変更の形の値を受けたら、今の行に `AcceptChanges` と同じ処理 (`ApplySent`: 外したものを消す・足したものを名前と大きさだけの保存済みの行にする・ほかの行は残す) を当てる (変更なし)。
  今の行が無い (新しいインスタンスを変更の形の値で初期化した) ときは足した分だけになる (付いたままの行は復元できない)。
  新しいレコード (`Module.IsNewData`) に読んだ一覧 (配列) の値を `SetData` しても空として扱う (スクリプトの InsertRows / AddRow で既存の行を写したとき、付いていないファイルを保存済みとして出さない)。
  ダウンロードの URL は `api/salesforce/files/download?module&id&field&versionId` (`SalesforceFilesFieldDesign.DownloadUrl`)。保存の後 (読み直すまで) は、足したファイルは名前と大きさだけ (LinkId / VersionId が無いのでダウンロード・外すは読み直してから)
- テスト: `SalesforceFilesTest` (偽の HTTP で読み書き・値の形) / `FilesFieldTest` (フィールド) / `MockFilesTest` (モックを相手に本体の `ModuleDataIO` から。既定と Reversed) / `MockMetadataUpdateTest` (`Files` の印)

### Salesforce のアカウントでのログイン (SalesforceLoginProvider) (2026-12-07・未公開。方式 1 は 2026-12-08 に実物で確認)

NetSuite 版の `NetSuiteLoginProvider` と同じ形。Extras.Server の `OidcLoginProvider` を継承し、ホストの外部ログインの対応表に 1 行足すだけで使う (Extras・本体は変えていない)。
事実の出所は `Docs/05-Salesforce-Research-Answers.md` の 36 (discovery の場所・UserInfo の項目・ログインのキー)。
2026-12-08 に Developer Edition の組織で方式 1 のログインを確かめた (`Docs/RealOrg-TestResults.md` の「Salesforce のアカウントでのログイン」):
`user_id` は 18 桁で `sub` の末尾と一致・コードはクエリで返る・PKCE 必須の外部クライアントアプリケーションで通る・discovery に `response_modes_supported` は無く `end_session_endpoint` はある。
画面の URL に出る Id は 15 桁なので、ユーザーの表の外部ログイン名の列には 18 桁の Id を入れる (README に記載)

- 設定 `SalesforceLoginSettings{DisplayName, ClientId, ClientSecret, Url}` (`IsConfigured` = ClientId が空でない)。authority = `Url` (末尾の `/` を除く)、scope = `openid profile email`。コールバックは Extras が決める `/signin-salesforce` (名前の小文字)
- **ユーザー名 (LoginName) = UserInfo の `user_id`。** `sub` (ID の URL) が `"/" + user_id` で終わらない・どちらかが無い・user_id に `/` があれば `InvalidClaims`。メール・`preferred_username` は突き合わせに使わない (変えられる)。Subject = `sub`、Email = `email`、DisplayName = `name`、Issuer = `iss`
- **UserInfo は自分で読む。** ASP.NET Core の OpenID Connect は `OnTokenValidated` (Extras がここで `CreateIdentity` を呼んで主体を差し替える) を UserInfo の読み出しより前に呼ぶので、
  `GetClaimsFromUserInfoEndpoint` では user_id が間に合わない (8.0 / 10.0 の `OpenIdConnectHandler` で確かめた)。そこで `GetClaimsFromUserInfoEndpoint = false` にし、
  `Configure` で `OnTokenValidated` の前に UserInfo を Bearer で読む処理を挟む (Extras の `ChainEvents` はプロバイダのイベントを先に呼ぶ)。`ProtocolValidator.ValidateUserInfoResponse` で UserInfo の `sub` と ID トークンの `sub` の一致を確かめ、
  `user_id`・`organization_id`・`preferred_username`・`email`・`name` を (無ければ) クレームに足す
- `ResponseMode = Query` (実物でコードがクエリで返ることを確かめた。discovery に `response_modes_supported` が無く、form_post は試していない)
- `HasIdpSignOutAsync` は false (アプリのログアウトだけ。Salesforce の end_session は確かめていない)
- ログインした人とデータの読み書きは別 (読み書きはいつもデータソースの連携ユーザー)。方式 2 (ユーザーモジュール = `User`) は LoginAccountStore にコネクターを渡した `DbAccessor` を渡すだけで動く (Example の `DataService.DbAccess`)
- テスト: `SalesforceLoginProviderTest` (クレームの判定・設定) / `MockLoginTest` (モックを相手に TestServer のアプリでログインの全体・断る側 (UserInfo の sub / user_id の食い違い・401・キャンセル。UserInfo の応答は DelegatingHandler で差し替える)・ID トークンの user_id が UserInfo で上書きされないこと (モックの `IdTokenIncludesUserId`)・LoginAccountStore で User を引く) / SeleniumTest の `SalesforceLoginTest` (方式 1・2)

### 接続 (SalesforceConnection)

- トークンはクライアント資格情報フロー (`POST /services/oauth2/token`)。失敗はステータスによらず Authentication (通信の失敗だけ ServiceUnavailable)。秘密・トークンは例外に入れない
- `instance_url` は `Url` と同じ起点か https の `*.salesforce.com` のときだけ使う
- 読み出しは 429 / 500 / 502 / 503 / 504・通信の失敗で 3 回までやり直す (`Retry-After` が 60 秒未満ならそれ・ほかは 1 / 2 / 4 秒 + ゆらぎ)。401 はトークンを取り直して 1 回だけ送り直す。リダイレクトはエラー
- エラーの種類: `NOT_FOUND` / `ENTITY_IS_DELETED` と 404 → NotFound (種類はステータスによらない。更新・削除が「行が無い」として握るのは 404 だけ = 上の「書き込み」)、`UNABLE_TO_LOCK_ROW`・429・5xx → ServiceUnavailable、401 → Authentication、403 は `REQUEST_LIMIT_EXCEEDED` なら LimitExceeded・ほかは Authentication、ほかの 4xx → InvalidRequest。
  414 / 431 は InvalidRequest に「条件を減らす」案内。`QueryAsync` は 60,000 文字を超えるパスを送らない

### メタ情報のファイル (SalesforceMetadataFile)

`ServerFiles/salesforce.<データソース名>.metadata.json` (`{ApiVersion, Objects[{Name, Label, ..., Fields[...]}]}`。既定値の項目は書かない)。デザイナのメニューと `UpdateAsync` が書き、デザイナ (`FromProject`) とアプリ (`FromDeployedDesign`) が読む。
実行時に describe を取りに行かない。ファイルに無い表はエラー (メタ情報の更新とデプロイし直しを案内する)。
更新は版の一覧を確かめ、describe を composite/batch で 25 件ずつ読む。`Objects` に書いたオブジェクトが無い・読めなければ失敗、省略時の選び方で選んだものが読めなければ飛ばす。
省略時の選び方: queryable・隠されていない・カスタム設定でない・付随オブジェクト (Share / Feed / History / ChangeEvent / Tag) でない・カスタムかページレイアウトを持つ。

### モック (Salesforce.Mock)

コネクターが使う REST API (トークン・版の一覧・sobjects・composite/batch の describe・query と続き・sObject の作成 / 更新 / 削除・アクションの実行・ファイルの版の作成と中身) を、メモリ上のデータと自前の SOQL の評価器で動かす。
ファイルは `ContentDocument` / `ContentVersion` / `ContentDocumentLink` をデータのファイルのオブジェクトとして持ち、`ContentDocumentLink` の照会は LinkedEntityId / ContentDocumentId の = / IN が無ければ 400 `MALFORMED_QUERY` (実物の制約)。
アクションは決まった名前の動作だけ (`flow/Echo`・`flow/Stamp`・`flow/CountAccounts`・`flow/Fail`・`apex/Greeting`)。
ログインの OpenID Connect は公開の資料の形 (RS256・`sub` = `<issuer>/id/<組織の Id>/<ユーザーの Id>`・ID トークンに `user_id` を入れず UserInfo に入れる・PKCE 必須・クライアントの中身は確かめない)。https が要る (開発用証明書)。
コネクターが出さない約束の形は 400 `MALFORMED_QUERY` で拒否する (通ってしまうと実物で落ちる形に気付けない)。答える口・受け付ける形・実物と違う点・モックが決めたエラーは `Docs/SalesforceMock.md`。

資料から実物の挙動が決まらないものは切り替え (`SalesforceMockOptions`) にしてある。既定は資料からいちばんありそうな側、`Reversed` は全部逆 (1 回の応答の行数は 5):

| 切り替え | 内容 (既定) | コネクターの対応 |
|---|---|---|
| `NegationMatchesNull` | 否定の条件が値の空の行を返すか (返す) | 否定は空の扱いを明示して書く |
| `AntiJoinMatchesNullLeft` | 反結合が左辺の空の行を返すか (返す) | 反結合は外の列が Id のときだけ・副照会に `!= null` |
| `OmitNullParent` | 親の無い行で関係のキーを省くか (`null` で返す) | どちらも親なしとして読む |
| `CountRecordsNull` | `SELECT COUNT()` の `records` が null か ([]) | 件数は `totalSize` だけを見る |
| `EmptyAggregateReturnsNoRow` | GROUP BY なしの集計で行が無いとき 0 行か (1 行) | どちらも件数 0・値は空 |
| `DateTimeSuffixZ` | 日時が `Z` か (`+0000`) | どちらも読む |
| `SmallBatch` | 1 回の応答の行数 (2000) | 続きは `done` だけで判断 |
| `NullsLastIgnoredOnParentField` | 親の項目の並びで親の無い行が先頭に来るか (来ない。実物) | 親の無い行を別の照会にする |
| `AggregateOverflowReturnsNotDone` | GROUP BY が 1 回の応答を超えたとき最初の分を返すか (最初から 400) | どちらもメモリでの集計に切り替える |
| `PreconditionUsesSystemModstamp` | `If-Unmodified-Since` と比べる列 (`LastModifiedDate`) | 両方の遅いほうを送る |
| `ExponentNumbers` | 大きな数を指数表記で返すか (返す。実物) | JSON の字句から読む |
| `GroupByCaseSensitive` | GROUP BY が大文字小文字だけ違う値を別のグループにするか (別のグループ。実物の ja_JP。en_US は 1 つ) | 読んだグループを自分の規則でまとめ直す。平均・重複なしの件数は行から集計し直す |
| `NotEqualMatchesMissingParent` | 親の無い行で、親の項目の `!= null` / `!= 値` が合うか (合わない) | 「空でない」には空にできる参照の全部の段の `!= null` も書く |

## 決めてあること

- **`DataSourceType` は `Connector`。** Salesforce かどうかは接続文字列の `Provider=Salesforce` で見分ける
- **連携用の実行ユーザー 1 人 (クライアント資格情報フロー) でつなぐ。** 利用者ごとの認可は CLB (モジュールの権限) が担保する。利用者本人の権限での読み書きはしない
  (Salesforce のアカウントでのログインを使っても、読み書きは連携ユーザーのまま)
- **分からない挙動に頼らない。** 実物の挙動が資料から決まらないもの (否定と空・反結合と空・親の無い行の並び・応答の形の揺れ・`If-Unmodified-Since` と比べる列など) は、
  どちらの挙動でも同じ結果になる要求を出す。モックはその挙動を切り替えにし、結合テストは既定と `Reversed` の 2 通りで同じ期待値を流す。新しく頼る挙動が出たら、切り替えを足して両側で通す
- **表の定義はデザインのサーバー専用ファイルから読む。** 実行時に describe を取りに行かない (要求数の上限と、デザインと定義の食い違いを避ける)
- **取り込むオブジェクトは `Objects` での指定を勧める。** Salesforce に「業務用のオブジェクト」の印は無いので、省略時の選び方は目安
- **保存は 1 件ずつ確定する。** Salesforce の REST の 1 件の操作はトランザクションに入らない。DB と混ざる保存も拒否しない (NetSuite / FileMaker と同じ)。書けた行は `UnrevertedRecords` で分かる
- **書き込みは送り直さない。** 応答を失った作成を送り直すと二重に作られうる。結果不明は `WriteResultUnknown` で知らせる (外部 ID での照合は TODO)
- **楽観ロックは最終更新日時 (秒) で、`IncrementVersion` は false。** 版は Salesforce が更新するので本体に増やさせない。同じ秒の中の別の更新は見つけられない (README に書いてある制限)
- **返す行・件数を黙って切り捨てない。** メモリで処理する読み方はどれも `MaxRows` を超えたらエラー
- **選択リストは API 値を列の値にし、Enum (値 = API 値・表示 = ラベル) に写す。** 複数選択リストは `a;b` の文字 (TextField)
- **Starter (ホストのテンプレート) には組み込まない。** 使うアプリが結線を足す

## 守ること

- 本体は core のリポで変える (このリポから直接編集しない)。足りない口はユーザーに相談
- ホスト (Starter) に置くべきもの (Controller・DI の要求) をライブラリに持ち込まない
- 実物の Salesforce 組織で確かめていないことを「確認済み」と書かない
- 公開リポジトリ。実在の組織の URL・ID・鍵・秘密・顧客の名前をコード・テスト・ドキュメントに書かない (例は `example.my.salesforce.com`)
- モックの既定に合わせたコードを書かない (切り替えの両側で同じ結果になること)
- 機能の範囲を決めるときは、先行のコネクター (FileMaker / NetSuite など) にある機能を最初から入れる (第 1 版でフローの実行・ファイルを外したが、先例のある機能を外すのは不可とされて追加した)
- 実物の組織のテストは、既存の行を読むだけにし、書くのは実行ごとに作る行 (`CLB-RUN-<GUID>`) だけにする (後始末もテストがする)
- 利用者向けの文書 (README・Docs) は日本語。会社名の表記は Codeer

## 実物での確認 (2026-12-07)

Developer Edition の組織 1 つ (API 68.0・連携ユーザーは Salesforce Integration ライセンス・ロケール ja_JP と en_US) で、T1〜T9 を確かめた。
**結果は `Docs/RealOrg-TestResults.md`** (1 条件 1 要求で記録した Salesforce の挙動と、コネクターの公開の口を実組織に当てた結果)。
番号の T1〜T7 は `Docs/05-Salesforce-Research-Answers.md` の検証の表の番号 (T8 フロー・Apex、T9 ファイルは後から足したもの)。

- 切り替えの既定は、実物と逆だった `NullsLastIgnoredOnParentField`・`ExponentNumbers`・`GroupByCaseSensitive` を実物に合わせた。コネクターはどちらの側でも正しい結果だった
- 実物と違ったモックの応答 (無い名前のアクション・412 のエラーコード・版の作成の Base64 の誤り・複数選択の重複・VersionData の Content-Type) は実物に合わせた
- 照合は連携ユーザーのロケールで変わる (ja_JP は `=` / `LIKE` が英字の全角・半角を区別せず、GROUP BY がかな・全角半角を 1 つにまとめる。en_US は区別する)。
  ja_JP では集計のグループの件数と条件で絞った件数が合わないことがある。コネクターでは直さず README に制限として書いた (メモリでの集計し直しは `MaxRows` を超える集計を壊し、ロケールごとの照合も再現できないため)
- 実物で確かめるときは、連携ユーザーにオブジェクトの権限と**項目の権限**が要る (無い項目は describe に出ない・無いオブジェクトは一覧に出ない。フローも連携ユーザーの項目の権限で動く)
- 切り替えて戻す操作 (`Docs/ChatGPT-Salesforce-Setup-2.md` の B-1 ロケール en_US・B-2 フローの実行権限なし・B-3 クライアント資格情報フロー無効) でも確かめた (結果は `Docs/RealOrg-TestResults.md` の T2・T8・T6)
- その後、SeleniumTest (`Live/LiveAccountTest` 5 件) と DesignerTest (`Live_UpdateMetadata_WritesLiveObjects`) の実物のテストを足して通した。
  ここで見つけた不具合 (一覧の行の更新に、作成でしか書けない親の参照 = 商談品目の `OpportunityId` が今の値のまま入ると必ず失敗) は、今の値と同じなら送らないように直した (`.Server` 0.1.1)
- 素の REST で 1 条件を 1 要求で送って挙動を記録する道具は、リポには入れていない (要るときは作り直す)

### まだ確かめていないこと

- `PreconditionUsesSystemModstamp` (LastModifiedDate と SystemModstamp が毎回同じ値だった)・同じ秒の中の別の更新・`UNABLE_TO_LOCK_ROW`
- `AggregateOverflowReturnsNotDone` / `SmallBatch` (2,000 行を超える組。Developer Edition のデータ容量では作れない)
- 取り消したトークンでの取り直し (画面からセッションを取り消しても照会は失敗しなかったが、取り直したのか取り消しが効かなかったのかは分けられていない。確かめる予定はない)
- 応答を失った作成 (外部 ID での照合は TODO)・大きいファイル (JSON の Base64 の上限)
- サンプル画面 (Example) のうち、取引先責任者・商談・納品を実組織につないだ確認 (取引先・フロー・集計の画面は SeleniumTest の実物のテストで確かめた)
- Salesforce のアカウントでのログインのうち、方式 2 (Salesforce の `User` をユーザーにする)・同じアプリにクライアント資格情報フローと両方を持たせられるか・form_post・ログアウトの後に Salesforce のログインが残ること (方式 1 は 2026-12-08 に確かめた)

## 実物と違いうる点

- 切り替えの既定は実物 (Developer Edition の 1 組織) に合わせたが、組織の設定・版・ロケールで違いうる。コネクターはどちらの側でも同じ結果になるよう作ってあるが、どちらの側にも無い第 3 の挙動はモックでは見つからない
- エラーコード: `ENTITY_IS_DELETED`・`NOT_FOUND` は実物で確かめた。`UNABLE_TO_LOCK_ROW`・`REQUEST_LIMIT_EXCEEDED` は資料から決めたもの。コネクターはこれらで分類を変えている
- 文字の照合: モックは大文字小文字を区別しない序数比較。実物は連携ユーザーのロケールの照合 (上のとおり)。メモリでの突き合わせ・並びもモックと同じ規則
- 日の区切り: `DAY_ONLY` / `HOUR_IN_DAY` は UTC (実物で確かめた)
- モックに無いもの: トランザクション・共有ルール・項目レベルセキュリティ・入力規則・トリガー・ワークフロー・ごみ箱と復元・要求数の上限・複数通貨。数式は 3 種類だけ
- 版の一覧・トークンの応答の付随する値、`nextRecordsUrl` の locator の形はモック独自
- アクション: モックは決まった 5 つの名前だけで、フローの中身 (権限・入力の型の確かめ) は無い。実物の失敗の `statusCode` はフローの中で起きたエラーのコード。実物のフローの出力の日付は日時の形 (`...T00:00:00.000+0000`)
- ファイル: モックの `ContentDocumentLink` の照会の制約は「最外か AND の中に LinkedEntityId / ContentDocumentId の = / IN がある」だけを見る (実物の文言は同じ)。
  モックにはファイルの共有 (見える範囲)・大きさの上限・版の履歴が無い。JSON の Base64 で送れる大きさの上限 (大きいファイルは multipart が要る) は確かめていない
