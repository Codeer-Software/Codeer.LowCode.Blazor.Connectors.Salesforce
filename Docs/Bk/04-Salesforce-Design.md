# Salesforce ｜ CLB仕様・設計

> 実装前の検討資料。実装とは違う所がある。今の仕様はリポ直下の `README.md` と `CLAUDE.md`。

**ライブラリ名** `Codeer.LowCode.Blazor.Connectors.Salesforce`。[API調査](../04-Salesforce-API.md)・共通設計 (このリポには無い)。初版は標準・カスタムオブジェクトのDesigner自動取り込み、SOQL照会、単件作成・更新。削除・外部ID upsertは選択式。

## デモと接続単位

取引先を選ぶと商談と受注明細が表示され、基幹DBの納品状況と照合できる。組織独自の `DeliveryCode__c` を追加して項目更新を行い、CLBのフィールド候補に出るところまで示す。

`SalesforceConnectionSettings` はMyDomain、ApiVersion、ClientId、秘密の参照、接続対象オブジェクトの許可リスト、書込の許可範囲。Sandboxと本番を別構成にする。トークン取得後のinstance_urlと組織識別子を検証する。共有の実行ユーザーを使うとき、CLB利用者の行・項目権限はServerで別に制御する。ページURLに対して別ホストへBearerを転送しない。

## メタ情報と型

1. SObjects一覧からqueryableかつ接続設定で選択した対象を絞る。各オブジェクトのdescribeを個別取得する。API版・組織・実行権限の違うキャッシュを共有しない。
2. object API nameとfield API nameを通信識別子、labelを表示名とする。カスタム接尾辞や名前空間プレフィックスを保持する。API名変更は自動改名せず再対応付けする。
3. 初版の表はAccount、Opportunityおよび利用者が選んだカスタムオブジェクト。Idは文字列。15桁IDを大文字小文字無視で比較しない。フィールドごとにcreateableとupdateableを別に持つ。必須判定にはnillable、defaultedOnCreate、計算・自動採番を合わせる。実際の入力規則はAPIエラーを表示する。
4. string／textarea→文字列、boolean→真偽、currency／percent／double→桁・精度付き数値、date→日付、datetime→オフセット付き日時。referenceは参照先ID、複数種参照は種別も保持し初版は参照のみ。複合住所、Base64、暗号化項目は明示対応したものだけ公開する。picklistは値とラベル、multipicklistは区切りと空値を扱う。レコードタイプ別候補や従属条件を解決できない列は初版で編集を抑止する。

## クエリ・更新仕様

`SalesforceDbAccessor` はCLBの列投影、主キー、型付きの等値・範囲、AND、検証済み列の並べ替えをSOQLへ変換する。識別子はdescribeで確認し、filterable・sortable属性を検査。値は型別にSOQLリテラルへ変換後、リクエスト全体をURLエンコードする。文字列の引用符・バックスラッシュはSOQL規則でエスケープする。親子参照はdescribeで解決したrelationshipNameだけを利用し、任意JOINはエラーとする。ページ移動はnextRecordsUrl。OFFSETの加算で全件走査しない。

新規作成はcreateable列に限定し、生成されたIdを返す。更新はupdateable列と取得時の変更時刻を使って条件付きPATCHし、古い行は再読込する。upsertは一意性が確認できる外部ID列を管理者が選んだ場合のみ有効。再送で業務自動化が重複起動し得るため、通信結果が不明な更新はまず外部ID・Idで照合する。複数エラーが返れば対象項目と業務メッセージを保持する。

## 検証項目

| 試験 | 合格条件 |
|---|---|
| Developer Editionまたは顧客SandboxにExternal Client Appと実行ユーザーを用意 | 指定組織へ接続し、読取専用・書込可の権限差が再現できる |
| カスタム項目・参照・レコードタイプ・読取専用数式 | 取り込み後に型、候補、表示名、編集可否が組織設定と一致する |
| 複数ページ、氏名中の引用符・日本語、同日更新 | 抽出漏れと二重表示がなく、条件式を壊さない |
| 入力規則、期限切れtoken、使用量超過、古い変更時刻 | 回復できるエラーと利用者の修正が必要なエラーを区別 |
| 同一外部IDの再送、POST応答消失 | 同一レコードを照合でき、意図しない追加や再送がない |

本番化前に接続先のEdition・API版・対象オブジェクト・権限セット・入力規則を記録する。営業デモではSalesforceのライセンス条件を接続ユーザー数から推定しない。
