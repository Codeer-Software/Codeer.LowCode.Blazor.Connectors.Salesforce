# TODO

番号の「問 N」は `Docs/05-Research-Request.md` の質問の番号で、回答は `Docs/05-Salesforce-Research-Answers.md` の同じ番号の節にある (公式資料・公開された応答による。実組織での測定は無い)。

## 1. 実物の Salesforce で確かめる

2026-12-07 に Developer Edition の組織 1 つで T1〜T9 を確かめた (結果は `Docs/RealOrg-TestResults.md`、モックの既定と応答は実物に合わせ済み)。
サンプル画面のうち取引先 (検索・詳細・作成 / 更新 / 削除・ファイル)・フローの実行・集計は、SeleniumTest の実物のテスト (`Live/LiveAccountTest`) で実組織につないで確かめた。
残り (どれもコネクターは両方の挙動で正しくなる作りなので、確かめるのは「頼っていないこと」の確認):

- 楽観ロックの比べる列 (`PreconditionUsesSystemModstamp`。LastModifiedDate と SystemModstamp が毎回同じ値で見分けられなかった)・同じ秒の中の別の更新
- `UNABLE_TO_LOCK_ROW` (行ロック)
- 2,000 行を超える GROUP BY (`AggregateOverflowReturnsNotDone` / `SmallBatch`)。Developer Edition のデータ容量では作れないので、容量のある組織が要る
- サンプル画面の取引先責任者・商談 (商談品目の一覧)・納品を実組織につないだ確認 (実物の商談品目は価格表エントリが要る = `Docs/Example.md` の「実物の Salesforce につなぐ」)
- 応答を失った作成 (外部 ID での照合は下の「外部 ID での upsert」)・大きいファイル (JSON の Base64 の上限)
- Salesforce のアカウントでのログイン (`SalesforceLoginProvider`。問 36) の残り: 方式 1 は 2026-12-08 に実組織で確かめた (`Docs/RealOrg-TestResults.md`。`user_id` は 18 桁・コードはクエリ)。
  残りは方式 2 (Salesforce の `User` をユーザーにする)・クライアント資格情報フローと同じアプリに両方を持たせられるか・form_post・ログアウトの後に Salesforce のログインが残ること。
  組織の側の準備 (ログイン用の外部クライアントアプリ) の依頼は `Docs/ChatGPT-Salesforce-Setup-3.md`

取り消したトークンでの取り直しは、実物では区別できなかったが確かめない (401 での取り直しは偽の HTTP のテストで確かめている)。

## 2. 既知で直していない点

見つけたが、まだ直していないもの (どれもファイルのフィールド・列 `Files` の周辺)。

- 写す元に実の Id がある新しいレコードへ、ファイルの一覧の値を `SetData` したときの扱い (今は新しいレコードに読んだ一覧を入れると空として扱う = `SalesforceFilesField.SetCurrent`)
- 新しいレコードに、外す (`Remove`) を含む変更の値で作成すると InvalidRequest になる (作成は Add だけを受け付ける)
- 件数の集計で列 `Files` を指定しても断らない (`Count` は列を見ないので、今の動作のまま)

## 3. 未実装

第 1 版では作らないもの。作るときの要求の形は回答の節に実例がある。

### ファイル (Salesforce Files) の残り (問 37)

一覧・追加・ダウンロード・関連付けを外す、は実装済み (`CLAUDE.md` の「ファイル (Salesforce Files)」)。未実装のもの:

- 大きいファイルの追加: 今は JSON の本文の Base64 (回答では 37.5 MB まで) で送る。それより大きいファイルは multipart が要る
- ファイルそのものの削除 (`DELETE sobjects/ContentDocument/{Id}`): 今は関連付け (`ContentDocumentLink`) を外すだけで、ファイルは Salesforce に残る
- 版の履歴: 今は最新の版 (`LatestPublishedVersionId`) だけを見せる。新しい版の追加 (`ContentDocumentId` を付けた `ContentVersion` の作成)・古い版のダウンロードはしない

### レコードタイプ別・連動の選択リスト (問 39)

`GET ui-api/object-info/{オブジェクト}/picklist-values/{レコードタイプ Id}/{項目}` (`controllerValues`・`values[].validFor`)。
今は describe の値の全部を Enum にするので、レコードタイプで絞った候補・連動の条件は再現しない。クライアント資格情報フローで呼べるかは未確認 (回答は推定)。

### 外部 ID での upsert・作成の結果の照合 (問 35)

`PATCH sobjects/{オブジェクト}/{外部 ID の項目}/{値}` (一致 0 件で作成 201・1 件で更新 200・複数一致は 300)。照合は `GET` の同じ URL。
作成の応答が失われたとき (今は `WriteResultUnknown` にして送り直さない)、一意の外部 ID の項目に操作の鍵を入れておけば照合できる。管理者が外部 ID の項目を選んだときだけ使う形にする。

### 書き込みのヘッダー (問 34)

`Sforce-Auto-Assign` (取引先・ケース・リードの割り当てルール。省略は TRUE)・`Sforce-Duplicate-Rule-Header` (`allowSave` など。既定 false) を接続の設定で選べるようにするか。
トリガー・フロー・入力規則を止めるヘッダーは無い。

### フローの出力の日時を DateTimeField で受ける

今はフロー・Apex の出力を Salesforce が返した JSON の値のまま返すので、日時は文字 (TextField で受ける)。DateTimeField に結ぶと、本体がサーバーのタイムゾーンの時刻として読んでずれる。
実物の出力の形は確かめた: 日時は `2026-12-07T07:07:01.720+0000` (ミリ秒付き・`+0000`)、**日付も `2026-12-07T00:00:00.000+0000` と日時の形**で返る。
日付の出力を日時と見分けられないので、日時として返すなら、出力の変数の型 (フローの定義) を知るか、受ける側のフィールドの型で直すかを決める。

### 長い条件を本文で送る (問 25)

今は 1 回の照会の URL を 10,000 バイトに収まるよう分けて読み、収まらない条件はメモリで評価する (`MaxRows` まで)。
`POST composite` の JSON に照会の相対 URL を入れる形 (子要求の制約は残る) か、Bulk API 2.0 (`POST jobs/query`・`{"operation":"query","query":"...","contentType":"CSV"}`。非同期) で URL の上限を避けられる。

### 削除済み (ごみ箱) の行 (問 16 の周辺)

`GET queryAll?q=...` で削除済みの行 (`IsDeleted`) も読める。本体の論理削除・削除の取り消しの口に載せるかを決める (今は読み出しに出ず、復元もしない)。

### 複数通貨の組織 (問 5・問 17)

複数通貨を有効にした組織では、通貨の項目の値は各レコードの `CurrencyIsoCode` の通貨で、条件のリテラルは `USD5000` の形、集計は組織の通貨に換算される。
今は通貨の項目を数として扱うだけで、通貨の違いを見ない。`CurrencyIsoCode` を項目として出し、集計の意味をどう説明するかを決める。

### 日付の期間の集計の日の区切り (問 20)

今は日時の項目を UTC の日と時 (`DAY_ONLY`・`HOUR_IN_DAY`) で読み、本体が渡す時差 (60 分の倍数のとき) を当ててメモリで丸める。
`DAY_ONLY(convertTimezone(...))` は連携用のユーザーのタイムゾーンで区切るので使っていない。60 分の倍数でない時差は行を読んでメモリで集計する。

### 住所・位置情報・base64 の項目 (問 29)

`address` / `location` (複合項目) と `base64` は列にしていない。住所は構成する項目 (`BillingCity` など) で読み書きできる。複合項目をまとめて 1 つのフィールドにするかは決めていない。

### そのほか

- QueryField のモジュール (SOQL を書くモジュール)
- Apex REST (`/services/apexrest/...`) の呼び出し (問 38)。本文とステータスがクラスごとに違うので対象外にしている (フローと呼び出し可能 Apex は ExecuteSqlField のストアドプロシージャで実行できる)
- 参照先が複数のオブジェクトの項目 (`WhatId` など) を、相手の種類ごとに画面で扱うこと (今は結合をドット記法で書かず、相手を読んで値で突き合わせるだけ。種類 (`What.Type`) は見ない)
- 利用者本人の Salesforce の権限での読み書き (委任の OAuth)
