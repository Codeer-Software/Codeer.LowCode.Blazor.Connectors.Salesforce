# Codeer.LowCode.Blazor.Connectors.Salesforce - Project Guide

## プロジェクト概要

Codeer.LowCode.Blazor (CLB) のモジュールを Salesforce のオブジェクト (標準オブジェクト・カスタムオブジェクト) に結び付けるコネクター。
NuGet パッケージ `Codeer.LowCode.Blazor.Connectors.Salesforce.Server` / `Codeer.LowCode.Blazor.Connectors.Salesforce.Designer` / `Codeer.LowCode.Blazor.Connectors.Salesforce` (クライアント用。ファイルのフィールド) (MIT) として配布する。

- **ターゲット**: .NET 8.0 / C# (Nullable 有効, ImplicitUsings 有効)。Example の Web アプリだけ net10
- **本体リポジトリ**: `C:\tfs\codeer\Codeer.LowCode.Blazor` (参照用、直接編集しない)。本体は NuGet パッケージで参照する
- **作りの手本**: `C:\GitHub\Codeer.LowCode.Blazor.Connectors.FileMaker` / `C:\GitHub\Codeer.LowCode.Blazor.Connectors.NetSuite` (同じ構成の先行コネクター。プロジェクトの分け方・csproj・テストのハーネス・Example・Designer の結線はここに揃える)
- **利用者向けドキュメント**: `README.md` / モックは `Docs/SalesforceMock.md` / サンプルは `Docs/Example.md`
- **TODO**: `Docs/TODO.md` (これから対応する予定のもの)
- **調査資料**: `Docs/04-Salesforce-API.md` (API の資料) / `Docs/Bk/04-Salesforce-Design.md` (実装前の設計メモ。実装とは違う) / `Docs/05-Research-Request.md` (追加調査の依頼) /
  `Docs/05-Salesforce-Research-Answers.md` (05 への回答。公式資料・公開された応答による。実組織での測定は 0 件) / `Docs/05-Salesforce-Public-Examples.json` (回答が引いた公開の応答例)

## リポジトリ構成

```
Source/
├── Codeer.LowCode.Blazor.Connectors.Salesforce.slnx
├── Codeer.LowCode.Blazor.Connectors.Salesforce.Server/   # サーバー側ライブラリ (WPF・ASP.NET に依存しない)
│   ├── SalesforceConnector.cs           # 本体の IDataSourceConnector / IDataSourceProcedureConnector の実装 (公開の入口)。表の定義・読み出し・集計・作成・更新・削除・フロー / Apex の実行 (CallProcedureAsync)。ファイルの列 (Files) の読み書きもここで差し込む
│   ├── SalesforceConnection.cs          # 接続 1 つ: トークン・送信 (再試行・エラーの分類)・メタ情報の読み出し (versions / sobjects / describe)・照会・行の作成 / 更新 / 削除・アクションの実行 (InvokeActionAsync)
│   ├── SalesforceConnectionSettings.cs  # ConnectionString "Provider=Salesforce;..." の読み取り
│   ├── SalesforceTableDefinition.cs     # describe → 表と列の定義 (型の対応・読み取り専用・filterable / sortable などの性質)
│   ├── SalesforceMetadataFile.cs        # 定義を保存したファイル (デザインのサーバー専用ファイル。デザイナ = FromProject / アプリ = FromDeployedDesign・UpdateAsync で更新)
│   ├── SoqlBuilder.cs                   # 本体の部品 (ConnectorSelectQuery / ConnectorAggregateQuery / 条件) → 読み出し・集計の計画
│   ├── Soql.cs                          # 計画と条件の構文木 (FilterNode)・WHERE / ORDER BY の書き出し・リテラル・値の読み取り
│   ├── SoqlExecutor.cs                  # 計画の実行 (値を集める条件の読み替え・照会の分割・メモリでの並び / 結合 / 集計・OFFSET 2,000 より先のページ)
│   ├── SalesforceFiles.cs               # ファイル (Salesforce Files): 列 Files の値の読み書き (関連付けの照会・追加・外す) と、ダウンロード (GetFileAsync = 公開の入口。権限つきで行を読んでから中身を取る) / SalesforceFile.cs = その戻り値
│   └── SalesforceException.cs           # SalesforceErrorKind (NotSupported / Authentication / NotFound / InvalidRequest / ServiceUnavailable / WriteResultUnknown / LimitExceeded / Unknown)
├── Codeer.LowCode.Blazor.Connectors.Salesforce/          # クライアント用 (Razor クラスライブラリ)。ファイルのフィールド (SalesforceFilesFieldDesign / Data / SalesforceFilesField / Component) と SalesforceFieldsInitializer
├── Codeer.LowCode.Blazor.Connectors.Salesforce.Designer/ # デザイナ用 (WPF)。SpecDocs の登録・メタ情報の更新メニュー・デザイナ用のコネクター
│   ├── SalesforceDesignerInitializer.cs # Initialize(env) = SpecDocs の登録とフィールドの読み込み / Setup(env) = Tools のメニュー (メタ情報の更新)・デザインチェックの案内・列 Files (型の名前 salesforce_files) → ファイルのフィールドの対応 (AddDbColumnTransformHandler) / CreateConnectors (DbAccessor の Connectors に渡すコネクター。定義はプロジェクトのサーバー専用ファイルから読む)
│   │                                    # 接続文字列が誤っているデータソースは CreateConnectors が飛ばし (開いても落ちない)、使っていればデザインチェックに「接続文字列に誤りがあります」を 1 件。
│   │                                    # メタ情報のファイルが無い (表が 1 つも読めない) データソースを使っていれば「メタ情報を更新してください」を 1 件。プロジェクトを開いていなければ CreateConnectors は空
│   └── SpecDocs/Salesforce.md           # AI が Salesforce のモジュールを設計するための仕様 (デザイン側のことだけを書く)
├── Salesforce.Mock/                                      # Salesforce の REST API のモック (ASP.NET Core・メモリ上のデータ・自前の SOQL の評価器)。パッケージにしない
├── Codeer.LowCode.Blazor.Connectors.Salesforce.Test/     # NUnit。HTTP の偽物 (Harness/FakeSalesforce) の単体テストと、モック + 本体の ModuleDataIO の結合テスト (Mock*Test)
│                                                         # 結合テストは同じ操作を SQLite (Harness/SqliteMirror) で行って結果を突き合わせる (Harness/DifferentialFixture)。モックの切り替えは既定と Reversed の 2 通り
└── Example/                                              # サンプル (パッケージにしない)。動かし方は Docs/Example.md
    ├── LowCodeApp.Designer/         # コネクターを組み込んだデザイナ (WPF・net8)。結線の見本 (App.xaml.cs / DbAccessorFactory.cs)
    ├── LowCodeApp.Server/ LowCodeApp.Client/ LowCodeApp.Client.Shared/   # Web アプリ (net10)。NetSuite / FileMaker の Example (Starter の Cookie ホストを書き出したもの) と同じ
    │                                # テンプレートとの違い: DataService.cs の DbAccessor の Connectors に SalesforceConnector を渡す結線 (定義は SalesforceMetadataFile.FromDeployedDesign)・.Server の ProjectReference・
    │                                # appsettings (Main = SQLite / Salesforce)・ExceptionHandlerUtils の SalesforceException の文言 (本番だけ。種類ごとの日本語)・
    │                                # ファイルのダウンロードの口 (Controllers/SalesforceFilesController.cs)・SalesforceFieldsInitializer.Initialize() (Server の Program.cs と Client.Shared の AppInfoService.cs)・Client.Shared の ProjectReference
    │                                # Salesforce の接続文字列は appsettings に書かない (環境変数 ConnectionStrings__Salesforce)
    ├── Design/                      # デザインのプロジェクト。Account (ファイルのフィールド) / Contact / Opportunity (楽観ロック・商談品目と納品の一覧) / OpportunityLineItem / Delivery (Delivery__c) (Salesforce)・
    │                                # SalesByAccount (集計 = ModuleAggregator のクロス集計)・AccountCountFlow (フローの実行 = ExecuteSqlField のストアドプロシージャ)・AppUser (SQLite)・Enums (選択リストを写したもの)・ServerFiles/salesforce.Salesforce.metadata.json (モックの定義)
    └── Data/main.sql                # ログインするユーザーの表と admin / admin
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
(`"C:/Program Files/Microsoft Visual Studio/2022/Professional/MSBuild/Current/Bin/MSBuild.exe" <csproj> -restore -m:1 -v:m -p:UseSharedCompilation=false`)。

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
- 更新: `PATCH sobjects/{表}/{Id}` (204)。updateable でない列に値があれば InvalidRequest。`LastModifiedDate` / `SystemModstamp` は送らない。チェックボックスの null は false で送る。404 / 412 は「書けなかった」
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
| `NullsLastIgnoredOnParentField` | 親の項目の並びで親の無い行が先頭に来るか (来る) | 親の無い行を別の照会にする |
| `AggregateOverflowReturnsNotDone` | GROUP BY が 1 回の応答を超えたとき最初の分を返すか (最初から 400) | どちらもメモリでの集計に切り替える |
| `PreconditionUsesSystemModstamp` | `If-Unmodified-Since` と比べる列 (`LastModifiedDate`) | 両方の遅いほうを送る |
| `ExponentNumbers` | 大きな数を指数表記で返すか (返さない) | JSON の字句から読む |
| `GroupByCaseSensitive` | GROUP BY が大文字小文字だけ違う値を別のグループにするか (1 つにまとめる) | 読んだグループを自分の規則でまとめ直す。平均・重複なしの件数は行から集計し直す |
| `NotEqualMatchesMissingParent` | 親の無い行で、親の項目の `!= null` / `!= 値` が合うか (合わない) | 「空でない」には空にできる参照の全部の段の `!= null` も書く |

## 決めてあること

- **`DataSourceType` は `Connector`。** Salesforce かどうかは接続文字列の `Provider=Salesforce` で見分ける
- **連携用の実行ユーザー 1 人 (クライアント資格情報フロー) でつなぐ。** 利用者ごとの認可は CLB (モジュールの権限) が担保する。利用者本人の権限での読み書きはしない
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
- 利用者向けの文書 (README・Docs) は日本語。会社名の表記は Codeer

## 未検証 (実物で確かめる項目)

**実物の Salesforce 組織では 1 つも確かめていない。** テストの相手は HTTP の偽物とモックだけ。
下の T1〜T7 は `Docs/05-Salesforce-Research-Answers.md` の検証の表の番号 (T8・T9 は後から足したもの)。Developer Edition (または Sandbox) に連携用のユーザーと外部クライアントアプリケーションを作り、1 つの条件を 1 要求で送って結果を記録する。
結果は `Docs/SalesforceMock.md` (実物と同じとは限らない点・切り替えの既定) とコネクターに反映する。

### T1 否定と空の値

- 頼っていること: `F = null` / `F != null` が空の行の判定になること。否定を `(F != null AND ...)` / `(F = null OR ...)` で書けば、`!=` / `NOT IN` / `NOT ... LIKE` が空の行を返すかによらず結果が決まること
- 確かめ方: 空にできる文字の項目に null・`x`・`xy`・`y`・`z` の 5 行。`F != 'x'`・`F NOT IN ('x','y')`・`(NOT F LIKE '%x%')`・`F = null`・`F = ''` を別々の要求で送り、返る Id の集合を記録する。
  加えてコネクターの書く形 (`(F != null AND F != 'x')` など) を送り、本体の約束 (空の行は否定にも合わない) どおりかを見る。空の文字で作成・更新した値が null として読めるかも見る
- 違ったら: `NegationMatchesNull` の既定を合わせる。`F = ''` が空の行に合わないなら空の判定の書き方を見直す

### T2 照合・Id・型の誤り

- 頼っていること: メモリでの突き合わせと GROUP BY のまとめ直しで、文字は大文字小文字を区別しない (Id と caseSensitive の項目は区別する)。Id・参照の列どうしと、Id・参照の列と条件の値は 18 桁にそろえて突き合わせる (15 桁の値は標準の方式で 18 桁に直す。
  条件に 15 桁の Id を書いても Salesforce が同じ行に合わせること)。文字の列に入れた Id は 18 桁のものだけを Id として扱う (文字の列の比較が大文字小文字を区別しないこと)。列の種類で書けない値は送らない
- 確かめ方: ja_JP と en_US の実行ユーザーで、A/a・全角半角・かなの違い・濁点の合成・絵文字を通常と一意のテキストで `=` と LIKE と GROUP BY に当てる。
  同じ行の 15 桁・18 桁・大文字小文字を変えた Id で `Id = ` と参照の項目の条件を送る。数の列に文字・日付の列に日時などの型の誤り、指数表記の数、ミリ秒つきの日時を 1 条件 1 要求で送る
- 違ったら: 照合の規則 (`SoqlExecutor` の突き合わせ・まとめ直し) とモックの比較・`GroupByCaseSensitive` の既定を合わせる。メモリでの並び (序数) と Salesforce の並び (ロケールの照合) が違う点は README に書く

### T3 複数選択リストとチェックボックスの書き込み

- 頼っていること: 複数選択リストを `a;b` の文字で読み書き・等しいで比べられること。作成で null のチェックボックスを送らない (既定値)・更新で null を false にすること
- 確かめ方: `a`・`b`・`a;b`・`a;b;c`・空の行と、逆順 `b;a` で書いた行を用意して読み、`=` の比較と LIKE / IN が断られるかを記録する。チェックボックスの作成 / 更新で、省略・null・空の文字・false を別々に送る
- 違ったら: 保存時の値の並び (モックは定義の順に並べ替える) と比較の扱いを合わせる

### T4 親のドット記法・反結合・件数

- 頼っていること: 親の無い行で関係のキーが省かれても `null` でも読めること。親の項目の並びを 2 つの照会に分ければ空の位置が決まること (空の側の `Account.X = null` が親の無い行にも合うこと = 調査回答の問 10 の公式例)。反結合 `Id NOT IN (SELECT 参照 FROM 子 WHERE 参照 != null)` が Id を外の列にする形で正しいこと。
  半結合を含む条件でも `SELECT COUNT()` が数えられること
- 確かめ方: 取引先 A・B と、親なし / A / B の取引先責任者 (可能なら親なしの商談)。`SELECT Id, Account.Name FROM Contact` の応答の形、`Account.Name = null` / `!= 'x'`、親の項目での `ASC NULLS FIRST` / `DESC NULLS LAST`、
  反結合 (右辺に空が混ざる場合と混ざらない場合を分ける)、外側を `COUNT()` にした半結合・反結合、OR の下・入れ子の副照会が断られることを個別に送る
- 違ったら: `OmitNullParent` / `NullsLastIgnoredOnParentField` / `AntiJoinMatchesNullLeft` の既定を合わせる

### T5 件数・集計

- 頼っていること: 件数は `COUNT()` の `totalSize` (LIMIT つきの照会の `totalSize` は返した行数)。行数は `COUNT(Id)`。GROUP BY なしの空の集計が 0 行でも 1 行でも同じ結果。
  GROUP BY の結果が 1 回の応答に収まらなければ (続きがある・断られる) メモリで集計し直せること。`DAY_ONLY` / `HOUR_IN_DAY` が UTC の日と時を返すこと
- 確かめ方: 同じ 3 行に `LIMIT 2` の照会・`COUNT()`・`COUNT(Id)` を送り `totalSize` を記録する。合う行の無い条件で GROUP BY なし / あり、全部空の列でも同じ照会を送る。
  2,001 通りの組を作れるなら 2,000 の境界 (またはバッチの行数を小さくして) の応答を記録する。UTC 15:00 の前後の日時で `DAY_ONLY` / `HOUR_IN_DAY` と `DAY_ONLY(convertTimezone(...))` を比べる
- 違ったら: `CountRecordsNull` / `EmptyAggregateReturnsNoRow` / `AggregateOverflowReturnsNotDone` / `SmallBatch` の既定と、期間の軸の読み方を合わせる

### T6 認証とメタ情報

- 頼っていること: 版の一覧に設定の版があること。sobjects の一覧の属性で省略時の選び方ができること。composite/batch で describe を 25 件ずつ読めること。
  トークンの失敗が Authentication になること。失効したトークンは 401 で、取り直して 1 回送り直せば通ること。`instance_url` が My Domain (または `*.salesforce.com`) であること
- 確かめ方: 連携用のユーザーで versions・sobjects・各 describe を読み、選び方の段ごとのオブジェクトの数を記録する。誤った ClientId・誤った秘密・フローが無効・Run As 未設定を別々に作り、トークンの応答 (状態・`error`) を記録する。
  トークンを失効させてから照会を送る
- 違ったら: 選び方の条件・エラーの文言と分類を直す

### T7 書き込み

- 頼っていること: 作成は 201 + `id`、更新・削除は 204。無い行 / ごみ箱の行への更新・削除が 404 (`NOT_FOUND` / `ENTITY_IS_DELETED`。404 でなければ「行が無い」とは扱わず、エラーにする)。行ロックが `UNABLE_TO_LOCK_ROW` で、実行されていないこと。
  `If-Unmodified-Since` に読んだ後の時刻より前を送れば、その後の更新を 412 で弾くこと。必須・一意・長さ・制限つき選択リスト・入力規則の誤りが 400 であること
- 確かめ方: 専用のカスタムオブジェクトに必須・一意の外部 ID・長さ・入力規則・制限つき選択リスト・数式を用意し、1 回に 1 つの誤りだけを起こしてエラーコードを記録する。
  無い Id とごみ箱の Id への更新・削除を別々に送る。2 つのセッションで、読んだのと違う秒・同じ秒の更新の後に `If-Unmodified-Since` つきの PATCH を送り、比べる列 (`LastModifiedDate` / `SystemModstamp`) を確かめる。
  応答を読み捨てた作成の後、外部 ID で読んで作られた数を確かめる
- 違ったら: `PreconditionUsesSystemModstamp` の既定・エラーの分類 (`SalesforceConnection` のエラーコードでの分岐)・モックが決めたエラー (`Docs/SalesforceMock.md`) を直す

### T8 フロー・呼び出し可能 Apex の実行

- 頼っていること: クライアント資格情報フローの連携用のユーザーで、自動起動フロー (`POST actions/custom/flow/{API 名}`) と呼び出し可能 Apex (`actions/custom/apex/{クラス名}`) を実行できること。
  応答が `[{"isSuccess", "outputValues", "errors":[{"statusCode","message"}]}]` の配列で、成功は 200・失敗は 400 + `isSuccess` false であること。無い名前が 404 であること。Apex の戻り値が `outputValues.output` に入ること。出力の日時の形は確かめていない (文字で返る前提。`Z` つきか `+0000` か・日付だけの値の形)
- 確かめ方: 入力と出力の変数を公開した自動起動フロー (正常に終わるものと、決定の要素で失敗するもの) と、`@InvocableMethod` の Apex クラスを用意する。連携用のユーザーに「フローを実行」の権限が無い場合・Apex クラスへのアクセスが無い場合・無い名前・入力の型の誤り (数の変数に文字) を別々に送り、ステータスと本文を記録する
- 違ったら: `SalesforceConnection.InvokeActionAsync` の応答の読み解き・エラーの分類と、モックのアクション (`MockSalesforce.Actions.cs`) を合わせる

### T9 ファイル (Salesforce Files)

- 頼っていること: 連携用のユーザーで `ContentDocumentLink` を describe でき、`LinkedEntityId.referenceTo` にファイルを付けられるオブジェクトが並ぶこと。
  `ContentDocumentLink` の照会が `LinkedEntityId IN (Id, ...)` と `LinkedEntityId = 'Id'` の条件で通り、親のドット記法 (`ContentDocument.Title` など) を読めること。
  クライアント資格情報フローのユーザーで `POST sobjects/ContentVersion` (JSON の Base64・`FirstPublishLocationId`) が 201 + `id` を返し、レコードとの関連付けができること。`GET sobjects/ContentVersion/{Id}/VersionData` で中身のバイト列を読めること。
  `DELETE sobjects/ContentDocumentLink/{Id}` が 204 で、関連付けだけが消えること
- 確かめ方: 取引先 1 件に画面から 1 つ・API から 1 つファイルを付け、describe (`referenceTo` の中身と数)・2 つの照会 (IN の Id を 1 個 / 複数 / 200 個超)・条件なしの照会が断られる文言・版の作成の応答・VersionData の応答 (Content-Type)・関連付けの削除の応答を記録する。
  拡張子つきの Title (`a.txt` の Title が `a` か `a.txt` か)・拡張子の無いファイル・日本語の名前・ほかのユーザーが付けたファイル (連携用のユーザーに見えるか)・ファイルを足した後の親の `SystemModstamp` / `LastModifiedDate` が動くかも見る
- 違ったら: `SalesforceConnection` の describe の読み方 (付けられるオブジェクトの決め方)・`SalesforceFiles` の照会と名前の作り方・モックの制約 (`SoqlEngine.CheckLinkFilter`) と `MockSalesforce.Files.cs` を合わせる。
  親の最終更新日時が動くなら、楽観ロックつきのモジュールでファイルを足した直後の保存が弾かれるので README に書く

## 実物と違いうる点

- 上の切り替えの既定 (資料から推定した側)。コネクターはどちらの側でも同じ結果になるよう作ってあるが、どちらの側にも無い第 3 の挙動 (エラーで断る・別の形の応答) だった場合はモックでは見つからない
- エラーコード: `ENTITY_IS_DELETED` (ごみ箱の行) と `UNABLE_TO_LOCK_ROW` は資料に実例が無く、モックが決めたもの。コネクターはこの 2 つと `NOT_FOUND`・`REQUEST_LIMIT_EXCEEDED` で分類を変えている
- 文字の照合: モックは大文字小文字を区別しない序数比較。実物は実行ユーザーのロケールの照合 (全角半角・かなの扱いが違いうる)。メモリでの突き合わせ・並びもモックと同じ規則
- 日の区切り: `DAY_ONLY` / `HOUR_IN_DAY` を UTC として扱っている
- 楽観ロック: 秒での比較・`If-Unmodified-Since` と比べる列
- モックに無いもの: トランザクション・共有ルール・項目レベルセキュリティ・入力規則・トリガー・ワークフロー・ごみ箱と復元・要求数の上限・複数通貨。数式は 3 種類だけ
- 版の一覧・トークンの応答の付随する値、`nextRecordsUrl` の locator の形はモック独自
- アクション (フロー・Apex) の応答の形・エラーの `statusCode`・無い名前の 404 は資料の例から決めたもの。モックのアクションは決まった 5 つの名前だけで、フローの中身 (権限・入力の型の確かめ) は無い
- ファイル: `ContentDocumentLink` の describe の `referenceTo`・照会の制約の正確な形 (モックは「最外か AND の中に LinkedEntityId / ContentDocumentId の = / IN がある」だけを見る)・IN に書ける Id の数・版の作成のエラーコードは資料から決めたもの。
  モックにはファイルの共有 (見える範囲)・大きさの上限・版の履歴が無い。JSON の Base64 で送れる大きさの上限 (大きいファイルは multipart が要る) は確かめていない
