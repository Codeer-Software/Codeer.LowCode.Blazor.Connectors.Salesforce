# Claude Code への Salesforce コネクターのテスト指示

## 2026-12-07 の実組織引き継ぎ

既存テストは 646 件合格。以下は Developer Edition に反映済み。次は連携ユーザーで Account の読み出しを確認し、T1〜T9 を実行する。テスト結果は実測して記録する。

| 設定依頼の節 | 組織側で確認した内容 |
|---|---|
| 1 | 専用ユーザーは Salesforce Integration、プロファイルは Minimum Access - API Only Integrations。Salesforce API Integration ライセンスと権限セット CLB_Connector_Test を割り当て済み。日本語、日本、Asia/Tokyo。 |
| 2〜5 | 標準オブジェクトの追加項目、Delivery__c、CLBTest__c、CLBWriteTest__c と入力規則をデプロイ済み。Delivery__c は指示書の表にある 12 項目。 |
| 6 | 管理者が画面から取引先 CLB Files Testに テスト資料.txt（7 B）と noext（3 B）を添付し、2 件の表示を確認。 |
| 7 | 4 フローすべて有効バージョンあり。Greeting と CLBNoAccess をデプロイ済み。 |
| 8 | 指定 API 名の権限セットを割り当て済み。表示ラベルは CLB Connector Test Permissions。Greeting のみを Apex アクセスに指定。商談商品に独立した CRUD 設定欄はなく、実効アクセスはテストで確認する。 |
| 9 | 標準価格表に有効な CLB テスト商品を登録。価格表エントリ 01ubm00000AaDozAAF は単価 1,000、有効。 |
| 10 | Developer Edition、複数通貨は無効、USD。デプロイ 0Afbm00000rMOpxCAG 成功（42 件）。 |

このリポジトリで Salesforce コネクターの既存テストを全件実行し、結果を報告してください。リポジトリのルートから開始し、`CLAUDE.md` のビルド・テスト手順も確認してください。

## 既存の NUnit テスト

PowerShell で次を実行してください。単体テストと、Salesforce モックおよび SQLite を使う結合テストが対象です。Salesforce の認証情報は不要です。

```powershell
$env:MSBUILDDISABLENODEREUSE = '1'
dotnet test .\Source\Codeer.LowCode.Blazor.Connectors.Salesforce.Test -m:1 --logger "trx;LogFileName=salesforce.trx"
```

成功・失敗・スキップの件数、失敗したテスト名と原因、TRX の保存先を報告してください。失敗時は、テストの失敗と依存関係や実行環境の問題を区別してください。

## Developer Edition への接続確認

外部クライアントアプリ `CLB Salesforce Connector Test` の作成、OAuth の `api` スコープ、Client Credentials Flow、実行ユーザーのポリシー保存まで完了しています。実組織への API 接続は未確認です。

実組織での確認も行う場合は、利用者が Claude Code を起動する PowerShell で次のスクリプトを実行し、Salesforce の画面に表示されたコンシューマー鍵とシークレットを入力します。Claude Code には同じ PowerShell から起動して環境変数を継承させてください。

```powershell
.\Docs\Set-SalesforceTestConnection.ps1
```

`ConnectionStrings__Salesforce` が設定されていれば、コネクター経由で認証と標準オブジェクト `Account` の取得を読み取り操作で確認してください。資格情報、接続文字列、アクセストークンは出力しないでください。未設定なら、既存テストは全件実行し、実組織への接続確認は保留と報告してください。

サンプル画面も実組織で確認する場合は、[サンプル手順](Example.md#実物の-salesforce-につなぐ)のカスタム項目、`Delivery__c`、フロー、価格表の前提を確認してください。モックでの成功と実組織で確認できた範囲をそれぞれ報告してください。
