# Codeer.LowCode.Blazor.Connectors.Salesforce - Project Guide

## プロジェクト概要

Codeer.LowCode.Blazor (CLB) のモジュールを Salesforce のオブジェクト (標準オブジェクト・カスタムオブジェクト) に結び付けるコネクター。
NuGet パッケージ `Codeer.LowCode.Blazor.Connectors.Salesforce.Server` / `Codeer.LowCode.Blazor.Connectors.Salesforce.Designer` (MIT) として配布する。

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
│   ├── SalesforceConnector.cs           # 本体の IDataSourceConnector の実装 (公開の入口)。表の定義・読み出し・集計・作成・更新・削除
│   ├── SalesforceConnection.cs          # 接続 1 つ: トークン・送信 (再試行・エラーの分類)・メタ情報の読み出し (versions / sobjects / describe)・照会・行の作成 / 更新 / 削除
│   ├── SalesforceConnectionSettings.cs  # ConnectionString "Provider=Salesforce;..." の読み取り
│   ├── SalesforceTableDefinition.cs     # describe → 表と列の定義 (型の対応・読み取り専用・filterable / sortable などの性質)
│   ├── SalesforceMetadataFile.cs        # 定義を保存したファイル (デザインのサーバー専用ファイル。デザイナ = FromProject / アプリ = FromDeployedDesign・UpdateAsync で更新)
│   ├── SoqlBuilder.cs                   # 本体の部品 (ConnectorSelectQuery / ConnectorAggregateQuery / 条件) → 読み出し・集計の計画
│   ├── Soql.cs                          # 計画と条件の構文木 (FilterNode)・WHERE / ORDER BY の書き出し・リテラル・値の読み取り
│   ├── SoqlExecutor.cs                  # 計画の実行 (値を集める条件の読み替え・照会の分割・メモリでの並び / 結合 / 集計・OFFSET 2,000 より先のページ)
│   └── SalesforceException.cs           # SalesforceErrorKind (NotSupported / Authentication / NotFound / InvalidRequest / ServiceUnavailable / WriteResultUnknown / LimitExceeded / Unknown)
├── Codeer.LowCode.Blazor.Connectors.Salesforce.Designer/ # デザイナ用 (WPF)。SpecDocs の登録・メタ情報の更新メニュー・デザイナ用のコネクター
│   ├── SalesforceDesignerInitializer.cs # Initialize(env) = SpecDocs の登録 / Setup(env) = Tools のメニュー (メタ情報の更新) とデザインチェックの案内 / CreateConnectors (DbAccessor の Connectors に渡すコネクター。定義はプロジェクトのサーバー専用ファイルから読む)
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
    │                                # appsettings (Main = SQLite / Salesforce)・ExceptionHandlerUtils の SalesforceException の文言 (本番だけ。種類ごとの日本語)
    │                                # Salesforce の接続文字列は appsettings に書かない (環境変数 ConnectionStrings__Salesforce)
    ├── Design/                      # デザインのプロジェクト。Account / Contact / Opportunity (楽観ロック・商談品目と納品の一覧) / OpportunityLineItem / Delivery (Delivery__c) (Salesforce)・
    │                                # SalesByAccount (集計 = ModuleAggregator のクロス集計)・AppUser (SQLite)・Enums (選択リストを写したもの)・ServerFiles/salesforce.Salesforce.metadata.json (モックの定義)
    └── Data/main.sql                # ログインするユーザーの表と admin / admin
```

パッケージは 2 つ: サーバーは `.Server`、デザイナは `.Designer` (`.Server` に依存)。クライアント (Blazor) に入れるものは無い。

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

コネクターが使う REST API (トークン・版の一覧・sobjects・composite/batch の describe・query と続き・sObject の作成 / 更新 / 削除) を、メモリ上のデータと自前の SOQL の評価器で動かす。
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
下の T1〜T7 は `Docs/05-Salesforce-Research-Answers.md` の検証の表の番号。Developer Edition (または Sandbox) に連携用のユーザーと外部クライアントアプリケーションを作り、1 つの条件を 1 要求で送って結果を記録する。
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

## 実物と違いうる点

- 上の切り替えの既定 (資料から推定した側)。コネクターはどちらの側でも同じ結果になるよう作ってあるが、どちらの側にも無い第 3 の挙動 (エラーで断る・別の形の応答) だった場合はモックでは見つからない
- エラーコード: `ENTITY_IS_DELETED` (ごみ箱の行) と `UNABLE_TO_LOCK_ROW` は資料に実例が無く、モックが決めたもの。コネクターはこの 2 つと `NOT_FOUND`・`REQUEST_LIMIT_EXCEEDED` で分類を変えている
- 文字の照合: モックは大文字小文字を区別しない序数比較。実物は実行ユーザーのロケールの照合 (全角半角・かなの扱いが違いうる)。メモリでの突き合わせ・並びもモックと同じ規則
- 日の区切り: `DAY_ONLY` / `HOUR_IN_DAY` を UTC として扱っている
- 楽観ロック: 秒での比較・`If-Unmodified-Since` と比べる列
- モックに無いもの: トランザクション・共有ルール・項目レベルセキュリティ・入力規則・トリガー・ワークフロー・ごみ箱と復元・要求数の上限・複数通貨。数式は 3 種類だけ
- 版の一覧・トークンの応答の付随する値、`nextRecordsUrl` の locator の形はモック独自
