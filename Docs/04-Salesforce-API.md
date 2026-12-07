# Salesforce ｜ Platform REST API調査

2026-11-27 ｜ 標準およびカスタムsObject。REST、SOQL、必要に応じたUI APIを対象とする。実組織での検証は未実施。

## 認証・前提

API有効Editionと実行ユーザーのAPI権限を確認。Enterprise、Unlimited、Developer、Performanceでは利用可能。Professional等には制約あり。新規接続はExternal Client Appを使う。Spring ’26以降は従来のConnected Appの新規作成に制限がある。サーバー間接続はクライアント資格情報フロー＋専用実行ユーザー。利用者本人としてSalesforceの共有設定を適用する場合は別構成の委任OAuthが必要。[Edition](https://help.salesforce.com/s/articleView?id=000385436&language=ja&type=1)・[認証方針](https://developer.salesforce.com/docs/platform/api-rest/guide/intro-oauth-and-connected-apps.html)・[External Client App接続例](https://developer.salesforce.com/jpblogs/2026/02/jp-access-the-salesforce-api-from-externalclientapp)

## 主要API一覧

OAuthはMy Domainの `POST /services/oauth2/token`。応答のinstance_urlをAPIの基底に使う。以下のDは `/services/data/v{version}` で、例の形式はvXX.X。検証済み版を固定して導入する。[REST API Developer Guide](https://resources.docs.salesforce.com/latest/latest/en-us/sfdc/pdf/api_rest.pdf)

| 用途 | メソッド・パス | 入力・結果／設計での用途 |
|---|---|---|
| 利用可能版・使用量 | GET /services/data/、GET D/limits | API版と組織別の残量を確認。結果は権限に依存 |
| Describe Global | GET D/sobjects/ | 利用できるsObjectの名前、ラベル、利用可能操作を取得 |
| Describe | GET D/sobjects/{object}/describe | fields、型、長さ、精度、参照先、選択肢、childRelationships、参照・編集能力 |
| 条件検索 | GET D/query?q={encodedSOQL} | records、totalSize、done、nextRecordsUrl。後続URIをそのまま辿る |
| 削除済みを含む検索 | GET D/queryAll?q=... | 通常一覧と分離。対象オブジェクト・権限・保存期間に依存 |
| 単件参照・作成 | GET D/sobjects/{object}/{id}、POST D/sobjects/{object}/ | 作成はフィールドAPI名→値のJSON。結果のidを保存 |
| 更新・削除 | PATCH／DELETE D/sobjects/{object}/{id} | PATCHで変更列のみ送信。条件付き更新はIf-Unmodified-Sinceを使用可 |
| 外部IDでの取得・登録更新 | GET／PATCH D/sobjects/{object}/{externalIdField}/{value} | 一致0件のPATCHは作成、一致1件は更新。複数一致は業務エラーとして扱う |
| 差分候補 | GET D/sobjects/{object}/updated/?start=...&end=...、同deleted/ | 対応オブジェクトの追加・変更ID／削除IDを期間で取得。ID取得後に必要な列を読む |
| レコードタイプ別選択肢 | GET D/ui-api/object-info/{object}/picklist-values/{recordTypeId}/{field} | レコードタイプ・従属選択肢を使う場合。対応可否を別途検証 |
| 大量データ・複合リクエスト | Bulk API 2.0、Composite API | 全件移行・一括操作の別機能。初版の対話画面は通常RESTに揃える |

[Describe](https://developer.salesforce.com/docs/platform/api-rest/guide/resources-sobject-describe.html)・[Query](https://developer.salesforce.com/docs/platform/api-rest/guide/resources-query.html)・[条件付き更新](https://developer.salesforce.com/docs/platform/api-rest/guide/resources-sobject-retrieve-patch.html)・[External ID](https://developer.salesforce.com/docs/platform/api-rest/guide/resources-sobject-upsert.html)・[更新分の取得](https://developer.salesforce.com/docs/platform/api-rest/guide/resources-getupdated.html)

## 具体例と制限

`SELECT Id,Name,AccountId,StageName,Amount,LastModifiedDate FROM Opportunity WHERE AccountId='…' ORDER BY Id` をURLエンコードしてqueryに渡す。レコード作成例は `POST D/sobjects/Account/` に `{"Name":"CLB検証用"}`。実組織の必須項目・入力規則・自動化で追加項目が必要になる。

SOQLで書ける親子関係はSalesforceに定義された関係に基づく。クライアント任意のSQL JOINを転送できない。組織・ユーザーのオブジェクト権限、項目権限、共有ルールが表示と更新に影響する。Describe上の項目能力がtrueでも業務入力規則に抵触する場合がある。使用量・API版・連続呼び出し回数を監視する。組織の割当超過はHTTP 403と `REQUEST_LIMIT_EXCEEDED` の組み合わせも判定する。[REST開発者ガイド](https://resources.docs.salesforce.com/latest/latest/en-us/sfdc/pdf/api_rest.pdf)
