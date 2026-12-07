# Codeer.LowCode.Blazor.Connectors.Salesforce

[Codeer.LowCode.Blazor](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual) のモジュールを、Salesforce のオブジェクト (標準オブジェクト・カスタムオブジェクト) に結び付けるコネクターです。

Salesforce をデータソースの 1 つとして登録すると、DB のテーブルと同じ手順で Salesforce のオブジェクトからモジュールを作れます。
一覧・検索・詳細・保存・集計といったいつもの操作が、そのまま Salesforce の読み書きになります。

- 読み出し・検索・集計は SOQL (REST API の `query`)、作成・更新・削除は REST API の sObject の操作
- 認証は OAuth 2.0 のクライアント資格情報フロー (連携用の実行ユーザー 1 人の権限で読み書きします)
- オブジェクトと項目の定義 (メタ情報) はデザイナで取り込み、デザインと一緒にアプリへ配ります (アプリの実行中に定義を取りに行きません)
- Salesforce 側へのコードの配備 (Apex・パッケージ) は不要

> この版は実物の Salesforce 組織での動作確認がまだ済んでいません (手元のモックでだけ確かめています)。Developer Edition や Sandbox で動作を確かめてから使ってください。

## パッケージ

| パッケージ | 入れる先 |
|---|---|
| `Codeer.LowCode.Blazor.Connectors.Salesforce.Server` | アプリ (サーバー) |
| `Codeer.LowCode.Blazor.Connectors.Salesforce.Designer` | デザイナ |

クライアント (Blazor) に入れるものはありません。

## Salesforce 側の準備

1. **連携用の実行ユーザー**を用意します。読み書きさせたいオブジェクト・項目の権限 (プロファイル・権限セット) と、API の利用の権限を持たせます。
   アプリの利用者が誰であっても、Salesforce にはこのユーザーとして読み書きします。利用者ごとの権限は CLB のモジュールの権限で決めます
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
- 1 回の照会の URL が長すぎる (値の多い条件など) ときは、照会を分けます
- 使えないもの: QueryField のモジュール・ExecuteSqlField (SQL もストアドプロシージャも)・退避つきの削除・ファイル (Salesforce Files)・レコードタイプごとの選択リストの候補・外部 ID での upsert・フロー / Apex の実行・
  利用者本人の Salesforce の権限での読み書き。予定は [Docs/TODO.md](Docs/TODO.md) にあります

## モックとサンプル

Salesforce の組織が無くても、手元で動くモック (`dotnet run --project Source/Salesforce.Mock`) にアプリとデザイナをつないで試せます。使い方と、実物と違う点は [Docs/SalesforceMock.md](Docs/SalesforceMock.md) にあります。

コネクターを組み込んだ Web アプリとデザインのサンプルが `Source/Example` にあります。モックにつないで動かす手順は [Docs/Example.md](Docs/Example.md) にあります。

## ライセンス

MIT
