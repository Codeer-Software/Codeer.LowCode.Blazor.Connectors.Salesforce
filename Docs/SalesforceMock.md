# Salesforce のモック

Salesforce の組織が無くても、コネクターを組み込んだアプリとデザイナを動かして試すための、手元で動く Salesforce (REST API v68.0) の代わりです。
コネクターの結合テストも、このモックを TestServer で立てて流します。

- デザイナで、オブジェクトからモジュールを作る (オブジェクトの一覧・describe・項目の型・必須・数式・選択リスト・参照)
- 一覧・検索 (SOQL の比較・部分一致・空欄・AND / OR / NOT・半結合 / 反結合・親のドット記法)・並び・ページング・件数
- 集計 (GROUP BY・COUNT / SUM / AVG / MIN / MAX・HAVING・DAY_ONLY / HOUR_IN_DAY)
- 新規・更新・空にする・削除と、そのときのエラー (必須・一意・選択リスト・長さ・範囲・参照先・書けない項目・楽観ロック・行ロック)
- トークンの失効・API の要求数の上限・503・切断などの障害
- Salesforce のアカウントでのアプリのログイン (OpenID Connect のプロバイダの代わり)

データはモックのプロセスの中 (メモリ) だけにあります。止めると、最初のデータに戻ります。

> **モックで動いても、実物の Salesforce で動くとは限りません。** 下の「実物と同じとは限らない点」と「モックが決めたエラー」を読んでください。

## 起動

.NET 8 の SDK が要ります。リポジトリのフォルダで:

```
dotnet run --project Source/Salesforce.Mock
```

`http://localhost:5083` で待ち受けます。アプリのログインを試すときは https でも待ち受けます (下の「Salesforce のアカウントでログインする」)。設定を変えるとき:

```
dotnet run --project Source/Salesforce.Mock -- --urls http://localhost:5090 --data C:\work\my-mock-data.json --client-id demo --client-secret demo-secret
```

| 引数 | 内容 |
|---|---|
| `--urls` | 待ち受ける URL (`;` 区切りで複数)。既定 `http://localhost:5083`。`dotnet run` を起動の設定なしで (`--no-launch-profile`) 実行し、ASP.NET Core の開発用証明書があるときは `https://localhost:5084` でも待ち受けます |
| `--data` | オブジェクトの定義と初期データのファイル。既定はモックに付いている `mock-data.json` (架空のサンプル) |
| `--client-id` / `--client-secret` | クライアント資格情報。既定はデータのファイルの `clientId` / `clientSecret` (付属のものは `mock-client-id` / `mock-client-secret`) |
| `--batch-size` | 1 回の応答で返す行数 (既定 2000)。小さくするとページングを手で試せます |
| `--reversed true` | 実物の挙動が分からない点の切り替え (下の表) を全部既定と逆にします (`--batch-size` を付けなければ 1 回の応答は 5 行) |

終了は Ctrl+C です。

## データソースの設定

起動すると、コンソールにデータソースの設定が出ます。

```json
{
  "Name": "Salesforce",
  "DataSourceType": "Connector",
  "ConnectionString": "Provider=Salesforce;Url=http://localhost:5083;ClientId=mock-client-id;ClientSecret=mock-client-secret;ApiVersion=68.0"
}
```

これをアプリの `appsettings.json` とデザイナの設定の `DataSources` に足します。

- トークンの応答の `instance_url` は、要求の来たホスト (`http://localhost:5083` など) です
- 実物は https だけです。http はこのマシン自身のモックを試すためのものです

## Salesforce のアカウントでログインする (OpenID Connect)

モックは Salesforce の OpenID Connect のプロバイダの代わりもします。アプリの Salesforce のログイン (`SalesforceLogin`) の `Url` をモックの https の URL にすると、
ログイン画面の「Salesforce」のボタンからモックのログイン画面に移り、ユーザーを選んでログインできます。設定の書き方は [README](../README.md) の「Salesforce のアカウントでログインする」と同じです。

```
dotnet run --project Source/Salesforce.Mock -- --urls "http://localhost:5083;https://localhost:5084"
```

```json
{
  "SalesforceLogin": {
    "ClientId": "mock-client",
    "ClientSecret": "mock-secret",
    "Url": "https://localhost:5084"
  }
}
```

- **https が要ります。** ASP.NET Core の OpenID Connect は、プロバイダの設定 (discovery) を https でしか読みません。開発用証明書を信頼済みにしてから (`dotnet dev-certs https --trust`) モックを起動してください (コンソールにログインの Url とログインできるユーザーが出ます)
- `ClientId`・`ClientSecret` は空でなければ何でもかまいません (ログインではモックは確かめません。データソースの接続のクライアント資格情報とは別です)
- ログイン画面に出るのは、データのファイルの `User` の行のうち、メール (`Email`) があり、無効 (`IsActive` が false) でないユーザーです (付属のデータでは 山田 太郎・佐藤 花子・連携ユーザー)。キャンセルすると `access_denied` で戻ります
- 認可コード + PKCE (S256) だけを受け付けます。scope は `openid` が必須で、ほかに使えるのは `profile` と `email` だけです
- ID トークンは RS256 で署名します (鍵はモックを起動するたびに作り直す使い捨て。公開の鍵は `/id/keys`)。中身は `iss` (モックの URL)・`sub` (`<モックの URL>/id/<組織の Id>/<ユーザーの Id>`。組織の Id は `00DMOCK000000000001` 固定)・`aud`・`iat`・`exp`・`nonce`・`at_hash` です。`user_id` や名前・メールは入りません (テストからは `IdTokenIncludesUserId` で `user_id` を入れられます)
- UserInfo は `sub`・`user_id`・`organization_id`・`preferred_username`・`name`・`email`・`email_verified` を返します。モックの User にはユーザー名の項目が無いので、`preferred_username` はメールです。`email_verified` は `true` 固定です
- 認可コードは 1 回だけ・5 分で切れます。`redirect_uri`・クライアント ID は認可の要求と同じでないと通りません。ログインで出したアクセストークンは UserInfo にだけ使えます (REST API には使えません)

## テストから使う

モックは `MockSalesforce` クラスで、HTTP の口とは別に、テストが直接触るメンバーを持っています (テスト用の HTTP の口はありません)。
コネクターのライブラリは参照していません。コネクターとの約束は HTTP の形だけです。

```csharp
var mock = MockSalesforce.FromFile(Path.Combine(AppContext.BaseDirectory, "mock-data.json"));
// mock.Options = SalesforceMockOptions.Reversed();   // 逆の側でも流す

var builder = WebApplication.CreateBuilder();
builder.WebHost.UseTestServer();
var app = builder.Build();
app.MapMockSalesforce(mock);
await app.StartAsync();
var http = app.GetTestClient();   // BaseAddress は http://localhost/。instance_url もこれになる
```

`WebApplicationFactory<Program>` でも立てられます (`Program` は public partial)。そのときのデータは付属の `mock-data.json` です。

| メンバー | 内容 |
|---|---|
| `FromFile(path)` / `FromJson(json)` / `FromObject(obj)` | データのファイル (の中身) から作る。誤りは `InvalidDataException` |
| `MapMockSalesforce(app, mock)` | `/services` と `/services/{**path}`・`/.well-known/openid-configuration`・`/id/keys` に結び付ける (拡張メソッド) |
| `HandleAsync(MockRequest, CancellationToken)` | ASP.NET を通さずに 1 要求を処理する |
| `Options` | 下の切り替え (`SalesforceMockOptions`)。いつ書き換えてもよい |
| `ApiVersion` / `ClientId` / `ClientSecret` | 既定はデータのファイルの値 (`DefaultClientId` = `mock-client-id`・`DefaultClientSecret` = `mock-client-secret`) |
| `InstanceUrl` | トークンの応答の `instance_url`。null = 要求のホスト・`""` = 項目ごと省く |
| `Clock` | 今の時刻 (UTC) を返す関数。作成・更新の日時に使う |
| `RunAsUserId` / `Objects` / `GetObject(name)` | 実行ユーザーの Id・オブジェクトの定義 |
| `GetLoginUsers()` / `OrganizationId` | ログイン画面に出るユーザー (Id・名前・メール)・組織の Id (ログインの `sub` と `organization_id`・トークンの応答の `id`) |
| `IdTokenIncludesUserId` | ID トークンにも `user_id` を入れる (既定 false = UserInfo だけ) |
| `TokenIssuedCount` / `ActiveTokenCount` / `ExpireTokens()` | 出したトークンの数・有効なトークンの数・全部を失効させる (次の要求は 401 `INVALID_SESSION_ID`) |
| `AddRow(obj, values)` → Id / `AddRows(obj, rows)` | 行を足す。作成と同じ確かめをするが、システム項目 (CreatedDate など) も書ける。参照の列には `"@キー"` も書ける |
| `GetRows(obj)` / `GetRow(obj, id)` / `GetId(key)` | 行を読む (値は .NET の値・数式も含む)・`$key` の行の Id |
| `SetValues(obj, id, values)` | 値を直接書き換える (型だけ確かめる・更新日時は進めない)。同じ時刻の行・LastModifiedDate と SystemModstamp の食い違いを作る |
| `DeleteRow(obj, id)` / `ClearRows(obj)` | 行を消す |
| `LockRow(obj, id)` / `UnlockRow(obj, id)` | PATCH / DELETE を 400 `UNABLE_TO_LOCK_ROW` にする |
| `FailDescribe(obj, status = 403)` | composite/batch のそのオブジェクトの describe を失敗させる (null で戻す) |
| `Requests` / `Queries` / `ClearRequests()` | 受けた要求の記録 (メソッド・パスとクエリ・デコードした SOQL・ヘッダー・本文)・SOQL だけの一覧 |
| `FailNext(status, count, method, errorCode, message, retryAfterSeconds, pathContains)` | 次の要求をエラーにする。errorCode の既定は 401 `INVALID_SESSION_ID`・404 `NOT_FOUND`・503 `SERVER_UNAVAILABLE`・ほか `UNKNOWN_EXCEPTION` |
| `ExceedRequestLimitNext(count, method, pathContains)` | 403 `REQUEST_LIMIT_EXCEEDED` "TotalRequests Limit exceeded." |
| `FailNextRaw(status, body, contentType)` / `RedirectNext(location, status)` | JSON でない応答 (HTML のエラーページ)・リダイレクト |
| `DisconnectNext(...)` / `DelayNext(delay, ...)` | 応答せずに切る・遅らせる |
| `FailAfterWrite(status, count, method)` / `DisconnectAfterWrite(count, method)` | 書き込み (sobjects の POST / PATCH / DELETE とアクションの実行) を済ませてから、応答をエラーにする・切る (書いたかどうか分からない状況) |
| `ClearFaults()` | 仕込んだ障害を全部消す |

`method` / `pathContains` を付けると、合う要求にだけ効きます。行の操作の誤りは `InvalidOperationException` (`"エラーコード: 文言"`) です。

## 答える口

D = `/services/data/v68.0` (版はデータのファイルの `apiVersion`)。ほかの版は 404 `NOT_FOUND`。下に無いパスは 404、メソッドの違いは 405 `METHOD_NOT_ALLOWED` です。
トークン・版の一覧・ログインの口 (下の表の discovery・authorize・userinfo・keys。userinfo はログインのトークン) 以外は `Authorization: Bearer` が要ります (無い・失効は 401 `INVALID_SESSION_ID`・`WWW-Authenticate: Token`)。応答には `Sforce-Limit-Info` を付けます。

| 口 | 内容 |
|---|---|
| `POST /services/oauth2/token` | クライアント資格情報フロー (`grant_type=client_credentials`・form-urlencoded) と、ログインの認可コード (`grant_type=authorization_code`) |
| `GET /.well-known/openid-configuration` | ログインのプロバイダの設定 (discovery。`issuer` は要求を受けた URL) |
| `GET/POST /services/oauth2/authorize` | ログインの画面 (GET) と、選んだ結果 (POST)。`redirect_uri` に `code` と `state` を付けて戻す (`response_mode=form_post` なら自動で送るフォーム) |
| `GET /services/oauth2/userinfo` | ログインした人の情報 (ログインで出したアクセストークン) |
| `GET /id/keys` | ID トークンの署名を確かめる公開の鍵 |
| `GET /services/data/` | 版の一覧 (1 つ) |
| `GET D/sobjects/` | オブジェクトの一覧 (describeGlobal) |
| `POST D/composite/batch` | describe (`GET v68.0/sobjects/X/describe`) だけ・25 件まで・`haltOnError` |
| `GET D/query?q=` / `GET D/query/{locator}` | SOQL と続き (`nextRecordsUrl`) |
| `POST D/sobjects/X` | 作成 (201 `{"id","success":true,"errors":[]}`) |
| `PATCH D/sobjects/X/{Id}` | 更新 (204)。`If-Unmodified-Since` で楽観ロック (412) |
| `DELETE D/sobjects/X/{Id}` | 削除 (204) |
| `POST D/actions/custom/flow/{名前}` / `POST D/actions/custom/apex/{名前}` | フロー・呼び出し可能 Apex の実行 (下の「アクション」) |
| `POST D/sobjects/ContentVersion` | ファイルの版の作成 (下の「ファイル」) |
| `GET D/sobjects/ContentVersion/{Id}/VersionData` | ファイルの中身 (`application/octetstream`。実物と同じ綴り) |

URI が 16,384 バイトを超えると 414 (HTML)、URI とヘッダーの合計が超えると 431 です。

## アクション (フロー・呼び出し可能 Apex)

決まった名前の動作だけを持ちます (データのファイルには書きません)。データは変えません。

| 名前 | 動作 |
|---|---|
| `flow/Echo` | 入力の項目をそのまま `outputValues` に返す |
| `flow/Stamp` | 入力の項目を `outputValues` に返す。文字の値には末尾に ` (done)` を付ける (入力と違う値が返るので、入出力の変数の書き戻しを確かめられる) |
| `flow/CountAccounts` | 取引先の数を `outputValues.Count` に返す。入力 `Industry` に値があれば、業種がそれと同じ行だけ (大文字小文字を区別しない) |
| `flow/Fail` | 失敗 (400・`isSuccess` false・`errors[0]` は `FLOW_ELEMENT_ERROR` "An error occurred at element MyDecision (Decision).")。実物の `statusCode` はフローの中で起きたエラーのコード (確かめた例: `REQUIRED_FIELD_MISSING`・`INVALID_FIELD`・権限が無いときの `UNKNOWN_EXCEPTION`) |
| `apex/Greeting` | 入力 `name` から `"Hello, {name}"` を `outputValues.output` (Apex の戻り値) に返す |

- 本文は `{"inputs":[{...}]}` で、要素は 1 つ (コネクターは 1 回に 1 つだけ送る)。ほかの形は 400 `MALFORMED_QUERY`、JSON でなければ 400 `JSON_PARSER_ERROR`、application/json でなければ 415
- 成功は 200 で結果の配列 (要素 1 つ: `actionName`・`errors` (null)・`invocationId`・`isSuccess`・`outcome`・`outputValues`・`sortOrder`・`version`)。フローの `outputValues` には `Flow__InterviewGuid` と `Flow__InterviewStatus` (`Finished`) も入ります
- 上に無い名前は 400 の結果 (`isSuccess` false・`errors[0]` は `MISSING_RECORD` "Action name not found: 名前"・`outputValues` null。実物と同じ)。POST 以外は 405
- `sortOrder` はフローが -1・Apex が 0 (実物と同じ)

## ファイル (Salesforce Files)

ファイルそのもの (`ContentDocument`・069)・版 (`ContentVersion`・068)・レコードとの関連付け (`ContentDocumentLink`・06A) を、データのファイルのオブジェクトとして持ちます (照会・describe はほかのオブジェクトと同じ)。中身のバイト列だけモックが別に持ちます。

- `POST D/sobjects/ContentVersion`: 本文は `Title`・`PathOnClient`・`VersionData` (Base64)・`FirstPublishLocationId` だけ (ほかの項目は「コネクターが出さない形」の 400)。
  `ContentDocument` と `ContentVersion` を作り、`FirstPublishLocationId` のレコードとの関連付け (`ShareType` V) と、実行ユーザーとの関連付け (`ShareType` I) を作ります。応答は 201 `{"id": 版の Id, "success": true, "errors": []}`。
  `Title` を省くと `PathOnClient` から拡張子を除いたもの。拡張子 (`FileExtension`) は `PathOnClient` の最後の `.` より後ろを小文字にしたもの
- ファイルを付けられるのは、`ContentDocumentLink` の `LinkedEntityId` の `referenceTo` にあるオブジェクトだけ (付属のデータでは Account・Contact・Opportunity・Delivery__c・User)
- `ContentDocumentLink` の照会は、WHERE の最外か AND の中に `LinkedEntityId` か `ContentDocumentId` の `=` / `IN` が要ります (無ければ 400 `MALFORMED_QUERY`。副照会でも同じ)
- 関連付けを外すのは `DELETE D/sobjects/ContentDocumentLink/{Id}` (ほかのオブジェクトの削除と同じ口。204)。ファイルそのものと版は残ります
- `ContentDocument` は作成できず、`ContentVersion` は削除できません (版の作成は上の専用の口だけ)

テストからは `mock.AddFile(recordId, fileName, content, title?)` (戻り値は `MockFileIds` = ファイル・版・関連付けの Id)・`mock.LinkFile(documentId, recordId)` (もうあるファイルを別のレコードにも付ける)・`mock.GetFileContent(versionId)` を使います。

## SOQL

自前のパーサと評価器です。コネクターが出す形だけを受け付け、実物が断る形は実物と同じく 400 にします。

受け付ける形:

- `SELECT 項目, ... FROM オブジェクト [WHERE ...] [GROUP BY ...] [HAVING ...] [ORDER BY 項目 [ASC|DESC] [NULLS FIRST|LAST], ...] [LIMIT n] [OFFSET n]`
- `SELECT COUNT() FROM ...` (COUNT() は単独)
- 親のドット記法 (5 段・1 照会 55 関係まで)。多態の参照 (`What`) は `Id` / `Name` / `Type` だけ
- 比較 `= != < <= > >=`・`LIKE` (`\%` `\_` `\\` のエスケープ)・`IN (値, ...)`・`NOT IN (値, ...)`・前置の `NOT`・`AND` / `OR` (混ぜるときは括弧が必須)
- 半結合 `Id IN (SELECT 参照 FROM ...)` / 反結合 `NOT IN (SELECT ...)` (2 つまで・OR / NOT の下は不可・入れ子不可・同じオブジェクト不可・Task / Event などは不可)
- 集計 `COUNT(Id)`・`COUNT_DISTINCT`・`SUM` / `AVG` (数値)・`MIN` / `MAX`・`DAY_ONLY` / `HOUR_IN_DAY` (datetime)・別名
- 値: 文字 `'...'` (4,000 文字まで)・数・`true` / `false`・`null`・日付 `2026-01-05`・日時 `2026-01-05T00:00:00Z` (`+09:00` も可・小数秒は不可)・時刻 `09:00:00.000Z`

型の合わない値 (引用符の無い文字・`TODAY` などの日付リテラルを含む)・知らない項目・filterable / sortable / groupable / aggregatable でない項目への使い方・OFFSET 2,000 超・選択リストへの `<` などは、実物と同じエラーコードで 400 です。

コネクターが出さない約束の形は、実物では動くものでも 400 `MALFORMED_QUERY` (文言 "Salesforce.Mock does not accept this form (the connector must not send it): ...") にします。
`INCLUDES` / `EXCLUDES`・`TYPEOF`・子の副照会・オブジェクトの別名・`WITH` / `USING SCOPE` / `FOR`・`ROLLUP` / `CUBE`・上に無い関数・`<>`・`:` のバインドと `LAST_N_DAYS:n` などの日付リテラル・指数表記の数・後置の `NOT LIKE`・住所 (複合項目) の列・`COUNT(Name)` (自分の Id 以外の COUNT)・`Sforce-Query-Options` ヘッダー・composite/batch の describe 以外。

## 切り替え (SalesforceMockOptions)

実物の挙動が資料から決まらない点 (調査回答で「不明」) です。コネクターはどちらでも同じ結果になる要求を出す約束なので、結合テストは既定と `SalesforceMockOptions.Reversed()` の 2 通りで流します。

| 切り替え | 既定 | 内容と既定の理由 |
|---|---|---|
| `NegationMatchesNull` | true | `!=`・`NOT IN (値)`・`NOT ... LIKE`・`NOT (...)` が値 null の行を返すか (true = 2 値・false = SQL の 3 値)。SOQL の資料は null を値として扱う説明が多いので 2 値を既定に |
| `AntiJoinMatchesNullLeft` | true | `NOT IN (副照会)` が左辺 null の行を返すか。上と同じ考え |
| `OmitNullParent` | false | 親の無い行で `"Account": null` を出すか、キーごと省くか。公開例は null を出す |
| `CountRecordsNull` | false | `SELECT COUNT()` の `records` を `[]` にするか null にするか |
| `EmptyAggregateReturnsNoRow` | false | GROUP BY の無い集計で対象が 0 行のとき 1 行 (COUNT 0・ほか null) か 0 行か。SQL と同じ 1 行を既定に |
| `DateTimeSuffixZ` | false | datetime を `...000+0000` で返すか `...000Z` で返すか。公開のレコード例は `+0000` |
| `SmallBatch` | 2000 | 1 回の応答の行数 (Reversed は 5)。実物の既定のバッチ |
| `NullsLastIgnoredOnParentField` | false | 親のドット記法の列の並びで、親の無い行が NULLS LAST でも先頭に来るか。資料に「明示した NULLS LAST も効かない」例があるが、実物 (Developer Edition) では NULLS FIRST / LAST が効いた |
| `AggregateOverflowReturnsNotDone` | false | GROUP BY の結果がバッチを超えたとき、最初から 400 `EXCEEDED_ID_LIMIT` か、最初の分を `done: false` で返して続きで 400 か |
| `PreconditionUsesSystemModstamp` | false | `If-Unmodified-Since` と比べる列が LastModifiedDate か SystemModstamp か。資料は「最終変更日時」 |
| `ExponentNumbers` | true | double / currency / percent の 1,000 万以上の値を `1.39E8` のような指数表記で返すか。実物は 12345678901234.5 を `1.23456789012345E13` で返した |
| `NotEqualMatchesMissingParent` | false | 親の無い行 (ドット記法のどこかの段の参照が空) で、親の項目の `!= null` と `!= 値` が合うか。false なら親の項目は null の値として扱う (`!= null` は合わない・`!= 値` は `NegationMatchesNull` のとおり) |
| `GroupByCaseSensitive` | true | GROUP BY が、大文字小文字を区別しない文字の項目の大文字小文字だけ違う値 (`Prospect` と `prospect`) を別のグループにするか。実物は連携ユーザーのロケールで変わり、ja_JP では別のグループ・en_US では 1 つのグループだった。ja_JP を既定に |

## データのファイル (mock-data.json)

`//` のコメントが書けます。知らないキーは誤りにします。

```jsonc
{
  "apiVersion": "68.0",
  "clientId": "mock-client-id",
  "clientSecret": "mock-client-secret",
  "runAsUser": "integration",               // 実行ユーザーの $key (CreatedById・LastModifiedById・OwnerId の既定)
  "baseTime": "2026-01-05T00:00:00Z",       // 初期データの作成日時の起点 (1 行ごとに 1 分進む)
  "objects": {
    "Account": {
      "label": "取引先", "keyPrefix": "001",
      "fields": {
        "Name": {"type": "string", "label": "取引先名", "nameField": true, "nillable": false},
        "ParentId": {"type": "reference", "referenceTo": ["Account"], "relationshipName": "Parent"}
      }
    }
  },
  "records": {
    "Account": [
      {"$key": "acme", "Name": "サンプル商事"},
      {"$key": "logi", "Name": "ロジスティクス", "ParentId": "@acme"}
    ]
  }
}
```

- オブジェクトのキー: `label` `labelPlural` `keyPrefix` `custom` `createable` `updateable` `deletable` `queryable` `layoutable` `searchable` `customSetting` `deprecatedAndHidden` `associateEntityType` `associateParentEntity` `systemFields` `fields`
- 項目のキー: `type` `label` `length` `precision` `scale` `digits` `nillable` `createable` `updateable` `defaultedOnCreate` `filterable` `sortable` `groupable` `aggregatable` `referenceTo` `relationshipName` `picklistValues` `restrictedPicklist` `nameField` `externalId` `unique` `caseSensitive` `compoundFieldName` `extraTypeInfo` `htmlFormatted` `defaultValue` `formula` `autoNumber`
- 型: `id` `reference` `string` `picklist` `multipicklist` `textarea` `phone` `url` `email` `combobox` `encryptedstring` `boolean` `int` `long` `double` `currency` `percent` `date` `datetime` `time` `address`
- `formula` は `multiply` (列 × 係数)・`product` (列 × 列)・`concat` (列を区切りでつなぐ) の 3 種類だけ。`autoNumber` は `D-{00000}` の形
- Id・CreatedDate・CreatedById・LastModifiedDate・LastModifiedById・SystemModstamp は自動で足します (CreatedById / LastModifiedById は User があるときだけ)
- 行の `$key` は名前、`"@キー"` は参照の値。行の Id は keyPrefix + 連番 + 検査の 3 文字 (18 桁)
- 最上位の `files` は初期のファイル: `[{"record": "付けるレコードの $key", "name": "ファイル名", "text": "中身の文字 (UTF-8)"}]`。`text` の代わりに `base64`、タイトルを決めるなら `title`。
  書くには `objects` に ContentDocument・ContentVersion・ContentDocumentLink が要ります

付属のデータ (架空): User・Account (親子 3 段・名前に `'` / `%` / `_` / `\` を含む行・大文字小文字だけ違う行)・Contact (取引先の無い行)・Opportunity (取引先の無い行・同じ完了日・1 億 3,900 万)・OpportunityLineItem (主従で親と一緒に消える)・Task (多態の参照 What)・Delivery__c (カスタムオブジェクト。自動採番・複数選択・時刻・同じ日時の行・親の無い行)。
ファイル (ContentDocument・ContentVersion・ContentDocumentLink。layoutable でないので、`Objects` を省いたメタ情報には入りません) と、取引先「サンプル商事」に付いた 2 つのファイルもあります。
一覧の絞り込みを試すための AccountFeed・AccountHistory・AppSetting__c (カスタム設定)・ShippingHistory__c・LegacyItem (非推奨)・Organization (layoutable でない)・ProcessInfo (queryable でない) もあります。

## 実物と同じとは限らない点

- データはメモリだけ。トランザクション・共有ルール・項目レベルセキュリティ・入力規則・トリガー・ワークフローはありません
- 文字の比較は大文字小文字を区別しない序数比較です。Id と caseSensitive の項目は区別します。全角半角・かなの違いは区別します。
  実物は連携ユーザーのロケールの照合で、ja_JP では `=` / `LIKE` が英字の全角・半角を区別せず、GROUP BY がひらがな・カタカナ・半角カナ・英字の全角半角を 1 つのグループにまとめます (モックにはありません)。
  確かめた結果は [RealOrg-TestResults.md](RealOrg-TestResults.md) の T2
- 並びの null は既定で先頭 (ASC)・末尾 (DESC)。同じ値の行は作った順
- 複数選択は、保存時に定義の順に並べ替え、値の前後の空白を除きます。重複は残します (実物と同じ)。比べるときは重複を除いて比べます (実物で `a;a` と `a` が等しいかは確かめていません)
- 削除: nillable な参照は空にし、必須の参照 (主従) の子は一緒に消します。実物の「参照の削除を制限」などの設定はありません。ごみ箱・復元・`ENTITY_IS_DELETED` の期限もありません
- 数式は 3 種類だけで、計算はその都度 (scale で丸め)。AVG は decimal で計算します
- 自動の時刻は秒で切り捨て、`If-Unmodified-Since` は秒で比べます
- User は作成・更新・削除できません (付属のデータの定義)
- describe は composite/batch からだけ。`GET D/sobjects/X/describe` を直接呼ぶと 405 です
- 版の一覧・トークンの応答の `id` / `signature` などは形だけ合わせた値です
- 要求数の上限は数えていません (`ExceedRequestLimitNext` で起こすだけ)。`Sforce-Limit-Info` は固定値です
- 応答の `nextRecordsUrl` の locator は `01gMOCK` で始まるモック独自の形です。期限はありません
- ファイル: 共有 (誰に見えるか)・大きさの上限・版の履歴はありません。`ContentDocumentLink` の照会の制約は、上に書いた形だけを見ます (実物の制約の正確な形は確かめていません)。
  ファイルを足しても親のレコードの最終更新日時は動きません
- アクションは決まった 5 つの名前だけです。フローの実行の権限・Apex クラスへのアクセス・入力の変数の型の確かめはありません。
  実物の、アクセスの無い Apex クラスは結果の配列ではなくエラーの封筒 (400 `INSUFFICIENT_ACCESS`)、「フローを実行」の権限が無いときは結果 (400 `UNKNOWN_EXCEPTION`) です。
  実物のフローの出力の日付は `2026-12-07T00:00:00.000+0000` と日時の形で返ります (モックは入力をそのまま返すだけ)
- ログイン (OpenID Connect): 公開されている資料の形 (discovery・UserInfo の項目) に合わせたものです。実物の組織では確かめていません。
  パスワード・多要素認証・同意の画面・外部クライアントアプリケーションの設定 (コールバック URL・許可するユーザー・PKCE の要否) の確かめはなく、クライアント ID と秘密の中身も見ません。
  ID トークンに入るクレーム・UserInfo の `preferred_username`・`email_verified` の値・ログアウト (end_session) は実物と同じとは限りません

## モックが決めたエラー

資料に実例が無く、エラーコードや文言をモックが決めたものです。コネクターはエラーコード・文言の細部に頼らない作りにしてください。
「(実物)」を付けた行は、実物 (Developer Edition) で同じエラーコードを確かめたものです (文言は実物では連携ユーザーの言語になります)。

| 場面 | 状態 | errorCode / 文言 |
|---|---|---|
| 作成・更新の boolean に null (実物) | 400 | `INVALID_TYPE_ON_FIELD_IN_RECORD` "ラベル: value not of required type: null" |
| 本文の JSON の型の違い・同じキー 2 回 (型の違いは実物) | 400 | `JSON_PARSER_ERROR` |
| 本文が application/json でない | 415 | `UNSUPPORTED_MEDIA_TYPE` |
| 書き込みのできないオブジェクト | 400 | `INVALID_TYPE_FOR_OPERATION` |
| 本文に Id | 400 | `INVALID_FIELD` "The Id field should not be specified in the sobject data." |
| 知らない項目 (書き込み) (実物) | 400 | `INVALID_FIELD` "No such column 'X' on sobject of type Y" |
| 書けない項目 (実物) | 400 | `INVALID_FIELD_FOR_INSERT_UPDATE` (fields に全部) |
| 参照先の型違い / 参照先が無い | 400 | `FIELD_INTEGRITY_EXCEPTION` / `INVALID_CROSS_REFERENCE_KEY` |
| 消した行への PATCH / DELETE (実物) | 404 | `ENTITY_IS_DELETED` "entity is deleted" |
| 行ロック | 400 | `UNABLE_TO_LOCK_ROW` "unable to obtain exclusive access to this record or 1 records: Id" |
| `If-Unmodified-Since` の形の誤り | 400 | `INVALID_HEADER_TYPE` |
| `If-Unmodified-Since` より後に変更済み (実物) | 412 | `ENTITY_FAILED_IFLASTMODIFIED_ON_UPDATE` "entity failed If-Unmodified-Since test on update" |
| composite/batch が空・26 件以上 | 400 | `INVALID_BATCH_REQUEST` |
| haltOnError で止めた後の要求 | 412 (各結果) | `BATCH_PROCESSING_HALTED` "Batch processing halted per request" |
| describe の失敗 (`FailDescribe`) | 403 / 404 / ほか | `INSUFFICIENT_ACCESS_OR_READONLY` / `NOT_FOUND` / `UNKNOWN_EXCEPTION` |
| 続きの locator が不正 | 400 | `INVALID_QUERY_LOCATOR` |
| q が空 | 400 | `MALFORMED_QUERY` "A query string has to be specified" |
| 半結合の制約 (OR / NOT の下・入れ子・3 つ以上・同じオブジェクト・左辺 / 副照会の列) | 400 | `MALFORMED_QUERY` (文言はモック独自の英文) |
| SELECT の別名を HAVING / ORDER BY に | 400 | `MALFORMED_QUERY` |
| Id の値の誤り (SOQL) (実物) | 400 | `INVALID_QUERY_FILTER_OPERATOR` "invalid ID field: x" |
| コネクターが出さない形 | 400 | `MALFORMED_QUERY` "Salesforce.Mock does not accept this form (the connector must not send it): ..." |
| `ContentDocumentLink` の照会に LinkedEntityId / ContentDocumentId の = / IN が無い (実物) | 400 | `MALFORMED_QUERY` "Implementation restriction: ContentDocumentLink requires a filter by a single Id on ContentDocumentId or LinkedEntityId using the equals operator or multiple Id's using the IN operator." |
| 版の作成: `PathOnClient` / `VersionData` が無い・中身が 0 バイト・`VersionData` が Base64 でない (Base64 でないのは実物) | 400 | `REQUIRED_FIELD_MISSING` "Required fields are missing: [VersionData]" |
| 版の作成: 値が文字でない | 400 | `JSON_PARSER_ERROR` |
| 版の作成: `FirstPublishLocationId` が Id の形でない / 無いレコード / ファイルを付けられないオブジェクト | 400 | `MALFORMED_ID` / `INVALID_CROSS_REFERENCE_KEY` / `FIELD_INTEGRITY_EXCEPTION` |
| 無い版の `VersionData` | 404 | `NOT_FOUND` |
| トークン: form-urlencoded でない | 400 | `invalid_request` |
| トークン: grant_type の違い / client_id の違い / secret の違い (client_id と secret は実物) | 400 | `unsupported_grant_type` / `invalid_client_id` "client identifier invalid" / `invalid_client` "invalid client credentials" |
| ログインのトークン: クライアントが空 / コードが無い・使用済み・期限切れ / 別のクライアントのコード / `redirect_uri` の違い / `code_verifier` の誤り | 400 | `invalid_client` / `invalid_grant` / `invalid_grant` / `redirect_uri_mismatch` / `invalid_grant` |
| ログインの認可: `response_type` が code でない / scope に `openid` が無い・知らない scope / PKCE (S256) が無い | `redirect_uri` へ戻す | `unsupported_response_type` / `invalid_scope` / `invalid_request` |
| UserInfo: トークンが無い・切れた・ログインのトークンでない | 401 | `invalid_token` "Bad_OAuth_Token" (`WWW-Authenticate: Bearer error="invalid_token"`) |
| 414 / 431 | 414 / 431 | HTML のエラーページ |
| `FailNext` の既定 | 指定 | 401 `INVALID_SESSION_ID`・404 `NOT_FOUND`・503 `SERVER_UNAVAILABLE`・ほか `UNKNOWN_EXCEPTION` ("Injected fault (HTTP n).") |
| メソッドの違い | 405 | `METHOD_NOT_ALLOWED` (`Allow` ヘッダー付き) |
