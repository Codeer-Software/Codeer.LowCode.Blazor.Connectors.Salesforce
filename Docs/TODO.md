# TODO

番号の「問 N」は `Docs/05-Research-Request.md` の質問の番号で、回答は `Docs/05-Salesforce-Research-Answers.md` の同じ番号の節にある (公式資料・公開された応答による。実組織での測定は無い)。

## 1. 実物の Salesforce で確かめる

まだ 1 つも確かめていない (テストの相手は HTTP の偽物とモックだけ)。確かめる項目と手順は `CLAUDE.md` の「未検証 (実物で確かめる項目)」。
確かめた結果でモック (`Source/Salesforce.Mock`) とコネクターを直し、`Docs/SalesforceMock.md` の「実物と同じとは限らない点」を更新する。

## 2. 未実装

第 1 版では作らないもの。作るときの要求の形は回答の節に実例がある。

### Salesforce のアカウントでログインする (問 36)

Salesforce を OpenID Connect の IdP にして、CLB の利用者本人がログインする。
discovery は `https://<My Domain>/.well-known/openid-configuration`、ブラウザーを通る認可コードフロー。利用者の鍵は `(iss, sub)` (メール・ユーザー名は表示と照合用)。
ホスト (Starter の外部ログイン) の結線で足りるか、クライアント資格情報フローのアプリと同じアプリで足りるかを先に決める。ログイン後のデータの読み書きは連携用のユーザーのまま。

### ファイル (Salesforce Files) (問 37)

レコードにファイルを付ける・一覧・ダウンロード・外す。`POST sobjects/ContentVersion` (`Title`・`PathOnClient`・`VersionData` (Base64)・`FirstPublishLocationId`) で作成と関連付け、
一覧は `SELECT Id, ContentDocumentId, ContentDocument.Title, ContentDocument.LatestPublishedVersionId FROM ContentDocumentLink WHERE LinkedEntityId = '<Id>'`、
ダウンロードは `GET sobjects/ContentVersion/{Id}/VersionData`、外すのは `DELETE sobjects/ContentDocumentLink/{Id}`。大きいファイルは multipart (JSON の Base64 は 37.5 MB まで)。
FileMaker のオブジェクトフィールドと同じく、専用のフィールドとホストのダウンロードの口になる見込み。

### フロー・Apex の実行 (問 38)

本体の名前で呼ぶ処理の口 (`IDataSourceProcedureConnector`) に載せる。自動起動フローは `POST actions/custom/flow/{API 名}` (`{"inputs":[{...}]}`、結果は要素ごとの `isSuccess`・`outputValues`・`errors`)、
呼び出し可能 Apex は `POST actions/custom/apex/{クラス名}`。Apex REST (`/services/apexrest/...`) は本文とステータスがクラスごとに違うので対象にするかを決める。送り直さない (書き込みと同じ)。

### レコードタイプ別・連動の選択リスト (問 39)

`GET ui-api/object-info/{オブジェクト}/picklist-values/{レコードタイプ Id}/{項目}` (`controllerValues`・`values[].validFor`)。
今は describe の値の全部を Enum にするので、レコードタイプで絞った候補・連動の条件は再現しない。クライアント資格情報フローで呼べるかは未確認 (回答は推定)。

### 外部 ID での upsert・作成の結果の照合 (問 35)

`PATCH sobjects/{オブジェクト}/{外部 ID の項目}/{値}` (一致 0 件で作成 201・1 件で更新 200・複数一致は 300)。照合は `GET` の同じ URL。
作成の応答が失われたとき (今は `WriteResultUnknown` にして送り直さない)、一意の外部 ID の項目に操作の鍵を入れておけば照合できる。管理者が外部 ID の項目を選んだときだけ使う形にする。

### 書き込みのヘッダー (問 34)

`Sforce-Auto-Assign` (取引先・ケース・リードの割り当てルール。省略は TRUE)・`Sforce-Duplicate-Rule-Header` (`allowSave` など。既定 false) を接続の設定で選べるようにするか。
トリガー・フロー・入力規則を止めるヘッダーは無い。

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
- 参照先が複数のオブジェクトの項目 (`WhatId` など) を、相手の種類ごとに画面で扱うこと (今は結合をドット記法で書かず、相手を読んで値で突き合わせるだけ。種類 (`What.Type`) は見ない)
- 利用者本人の Salesforce の権限での読み書き (委任の OAuth)
