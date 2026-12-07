# 実物の Salesforce を相手にしたテスト環境の作り方

新しい Developer Edition の組織から、実物の組織を相手にしたテスト (カテゴリ `SalesforceLive`) が通る環境を作る手順です。
前任者の組織・手元の資料が無くても、この文書とリポジトリの中身だけで作れるように書いています。
組織の準備の正本はこの文書と [SalesforceTestMetadata/](SalesforceTestMetadata/) です。[ChatGPT-Salesforce-Setup.md](ChatGPT-Salesforce-Setup.md)・[ChatGPT-Salesforce-Setup-2.md](ChatGPT-Salesforce-Setup-2.md)・[ClaudeCode-Salesforce-Test.md](ClaudeCode-Salesforce-Test.md) は、前任者が組織を準備したときの作業依頼 (経緯の資料) です。

## Claude Code への進め方

- 「3. 構築の手順」を上から順に進めます。各手順の「確かめ方」が通ってから次へ進みます
- 画面の操作は担当者が行います。画面の名前・場所が分からないときは、担当者に見えているもの (メニューの名前・ボタン・メッセージ) を聞いてから案内します。推測で設定を進めません
- コンシューマー鍵・秘密・パスワード・トークンは聞きません。会話に貼らせません。環境変数の値を表示するコマンド (`echo $env:...`・`Get-ChildItem env:`・`set` など) は実行しません
- 組織の URL・組織 ID・レコードの Id・利用者名を、リポジトリのファイル・コミット・テストの出力に入れません
- この文書に無い設定 (共有ルール・入力規則・トリガー・フローなど) を足しません (テストの結果が変わるため)。足す必要が出たら担当者と相談し、決めたことはこの文書に書き足します

## 1. この環境で何が動くようになるか

### 実物の組織につなぐテスト (この環境が要る)

カテゴリ `SalesforceLive` のテストです。環境変数 `SALESFORCE_RUN_LIVE=1` のときだけ動き、無ければ Ignore になります。`SALESFORCE_RUN_LIVE=1` なのに `ConnectionStrings__Salesforce` が無ければ「設定不足」で失敗します。

| プロジェクト | テスト | 件数 | すること |
|---|---|---|---|
| `Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest` | `Live/LiveAccountTest.cs` | 5 | `Example/Design` を一時フォルダに写し、写しのメタ情報を実物の組織から作り直して Example の Web アプリを起動し、ヘッドレス Chrome で操作する |
| `Codeer.LowCode.Blazor.Connectors.Salesforce.DesignerTest` | `SalesforceDesignerTest.Live_UpdateMetadata_WritesLiveObjects` | 1 | Example のデザイナを起動し、Tools > Salesforce のメタ情報を更新 を実物の組織に対して行う (データは書かない) |

SeleniumTest の 5 件 (この順に動きます):

1. `既存の取引先を検索し_詳細のファイルをダウンロードできる` — 取引先 `CLB Files Test` を検索して詳細を開き、ファイル 2 つ (`テスト資料.txt` 7 バイト・`noext` 3 バイト) をダウンロードして大きさを比べる
2. `一時の取引先を作成_更新し_ファイルを足してダウンロードし_外してから削除する` — `CLB-RUN-<GUID>` の取引先を作成・更新し、ファイル 2 つを足してダウンロード・外して、取引先を削除する
3. `フローで業種を選んだ取引先の件数が出る` — 画面からフロー `CountAccounts` を業種「製造」(API 値 `Manufacturing`) で実行し、コネクターで数えた件数と比べる
4. `集計の画面が実物の商談で表示される` — 「取引先別の商談金額」の集計の表が出る (エラーのトーストが出ない)
5. `一時の取引先とファイルが残っていない` — 名前に `CLB-RUN-` を含む取引先とファイル (ContentDocument) が 0 件

### 実物の組織が要らないテスト (モック)

次はこの環境が無くても動きます (HTTP の偽物と、テストのプロセスの中に立てるモック `Salesforce.Mock`)。実物の接続文字列が環境変数にあっても、モックのテストは実物につながりません。

| プロジェクト | 件数 (2026-12-07) |
|---|---|
| `Codeer.LowCode.Blazor.Connectors.Salesforce.Test` | 680 (実物につなぐテストはありません) |
| `SeleniumTest` のモックのシナリオ (`Scenario`) | 19 |
| `DesignerTest` のモックのテスト | 13 |

Salesforce のアカウントでのログインのテスト (`Test` の `SalesforceLoginProviderTest`・`MockLoginTest` と、`SeleniumTest` の `Scenario/SalesforceLoginTest.cs`) もモックだけを相手にします。実物の組織でのログインの自動のテストはありません (実物では手で確かめました。下の「自動のテストではない確認」)。
`SalesforceLoginTest` はモックを https で立てるので、ASP.NET Core の開発用証明書を信頼済みにしたマシンで動かします (`dotnet dev-certs https --trust`)。

### 自動のテストではない確認

[RealOrg-TestResults.md](RealOrg-TestResults.md) の T1〜T9 は、前任者が素の REST とコネクターの公開の口で手で確かめたものです。そのための道具はリポジトリにありません。
`CLBTest__c`・`CLBWriteTest__c` のデータ・フロー `CLB_Stamp` / `CLB_DateOut` / `CLB_Fail`・Apex `Greeting` / `CLBNoAccess`・価格表は、この確認とサンプル画面のためのものです
(自動のテストが使うのは、`CLBTest__c`・`CLBWriteTest__c` の定義 (DesignerTest) とフロー `CountAccounts` (SeleniumTest) だけです)。同じ状態を作るため、手順ではまとめて入れます。

同じファイルの「Salesforce のアカウントでのログイン」(2026-12-08) は、Example をデータはモックのまま・ログインだけ実物につないで起動し、ブラウザーで手でログインして確かめたものです。
ログイン専用の外部クライアントアプリケーション (認可コードフロー・PKCE 必須・Web サーバーフローの秘密必須・クライアント資格情報フローはオフ・コールバック `https://localhost:7137/signin-salesforce`) を使いました。この手順の構築と起動の道具は、この文書とリポジトリにはありません。

## 2. 要るもの

### 組織

- **Salesforce の Developer Edition の組織を新しく 1 つ。** 業務のデータがある組織 (本番・業務の Sandbox) は使いません。前任者の組織は使えない前提です
- 入手の仕方: Salesforce Developers の公式サイトで「Developer Edition」のサインアップの案内を探してください (このリポジトリでは URL を確かめていないので書きません)
- 担当者が、その組織のシステム管理者でログインできること

### 手元のマシン

[Handover.md](Handover.md) の「準備」と同じです。

- Visual Studio 2026 (18)・.NET 8 SDK・.NET 10 SDK
- CLB のライセンスの登録 (SeleniumTest・DesignerTest は起動時のライセンス確認を通る前提)
- Chrome (SeleniumTest。chromedriver は Selenium Manager が取ります)
- Salesforce CLI (`sf`)。メタデータのデプロイに使います。入っていなければ、担当者に Salesforce の公式の案内 (「Salesforce CLI」のインストール) で入れてもらいます

### 担当者が先に決めること

| 決めること | 例・注意 |
|---|---|
| `sf` CLI に付ける組織の別名 | `clb-sf-test` など。会話ではこの別名で呼びます |
| 連携ユーザーのユーザー名 | Salesforce 全体で一意の形式。リポジトリには書きません |
| 接続情報の置き方 | その PowerShell のセッションだけ (勧める) か、ユーザーの環境変数か (「4.」) |
| 任意の準備をするか | 価格表と商品 (サンプル画面の商談品目)。自動のテストには要りません |

## 3. 構築の手順

### 手順 1. Salesforce CLI で組織にログインする

**担当者に聞くこと**

- Developer Edition の組織を作り終えて、システム管理者で画面にログインできるか
- `sf --version` が動くか (入っていなければ入れてもらう)
- 組織の別名を何にするか

**担当者が画面でやること**

- 担当者の端末で `sf org login web --alias <別名>` を実行し、開いたブラウザーで組織のシステム管理者としてログインする (認証は担当者が行います。Claude Code はログインの操作をしません)

**Claude Code がやること**

- `sf org display --target-org <別名>` でつながっていることを確かめる。出力には組織 ID・URL・利用者名・アクセストークンが出ることがあるので、会話には「つながった」かどうかだけを伝え、値をファイルに書き写しません
  (コマンドの細かいオプションは `sf <コマンド> --help` で確かめてから使います)

**確かめ方**

- `sf data query --target-org <別名> --query "SELECT COUNT() FROM Account"` が件数を返す

### 手順 2. メタデータをデプロイする

リポジトリには、テストの前提をまとめたメタデータ (Metadata API の形式。`package.xml` つき) があります。`sf` CLI のプロジェクト (`sfdx-project.json`) はありません。

| ファイル | 中身 |
|---|---|
| `Docs/SalesforceTestMetadata/package.xml` | 一覧 (API の版 65.0) |
| `objects/Account.object` / `objects/Opportunity.object` | 標準オブジェクトに足す項目 |
| `objects/Delivery__c.object` / `CLBTest__c.object` / `CLBWriteTest__c.object` | カスタムオブジェクトと項目・入力規則 |
| `flows/*.flow` | 自動起動フロー 4 つ (`CountAccounts`・`CLB_Stamp`・`CLB_DateOut`・`CLB_Fail`) |
| `classes/*.cls` | 呼び出し可能 Apex 2 つ (`Greeting`・`CLBNoAccess`) |
| `permissionsets/CLB_Connector_Test.permissionset` | 権限セット (表示ラベル `CLB Connector Test Permissions`) |

中身の一覧は下の「3-A. テストが前提にする定義」の表です。

**担当者に聞くこと**

- この組織が新しく作った Developer Edition で、業務のデータが無いこと (もう一度確かめる)

**Claude Code がやること**

1. `sf project deploy start --help` で、Metadata API の形式のフォルダを渡すオプション (`--metadata-dir`) と、試しに流すオプション (`--dry-run`) があることを確かめる
2. 試しに流す: `sf project deploy start --metadata-dir Docs/SalesforceTestMetadata --target-org <別名> --dry-run`
3. 通ったら本番に流す: `sf project deploy start --metadata-dir Docs/SalesforceTestMetadata --target-org <別名>`
4. 失敗したら、エラーの文言を担当者と見て対処を決める。リポジトリのメタデータは書き換えない (書き換えるなら、担当者と決めてからこの文書にも書く)。
   Apex のクラスがテストの網羅率などの理由で断られたら、その 2 つを外して流し、クラスは担当者に開発者コンソールで作ってもらう (中身は `classes/*.cls` と同じ。前任者の最初の手順もこの作り方でした)。
   プロジェクトの外で実行できないと言われたら、リポジトリにプロジェクトのファイルを足さずに、担当者と相談する

**担当者が画面でやること**

- 4 つのフローが「有効」になっているかを設定のフローの一覧で見る。無効なら有効にする (メタデータは `status` = Active ですが、組織の設定によっては無効でデプロイされることがあります。前任者の組織では 4 つとも有効でした)

**確かめ方**

- デプロイの結果が成功 (前任者の組織では 42 件)
- `sf data query --target-org <別名> --query "SELECT COUNT() FROM CLBTest__c"`・`Delivery__c`・`CLBWriteTest__c` が 0 件を返す (エラーにならない = オブジェクトがある)
- 担当者がフロー 4 つが有効であることを画面で確かめた

### 手順 3. 連携ユーザーを作る

コネクターは、外部クライアントアプリケーションのクライアント資格情報フローで、連携用の実行ユーザー 1 人としてつなぎます。前任者の組織の連携ユーザーは次のとおりでした。

| 項目 | 値 |
|---|---|
| ユーザーライセンス | `Salesforce Integration` |
| プロファイル | `Minimum Access - API Only Integrations` |
| 権限セットライセンス | `Salesforce API Integration` |
| 権限セット | `CLB_Connector_Test` (手順 4) |
| ロケール | 日本語 (日本) (ja_JP) |
| 言語 | 日本語 |
| タイムゾーン | (GMT+09:00) 日本標準時 (Asia/Tokyo) |

**担当者に聞くこと**

- 連携ユーザーのユーザー名 (会話の中だけで使い、ファイルには書きません)
- ユーザーの作成の画面で、ライセンス `Salesforce Integration` とプロファイル `Minimum Access - API Only Integrations` が選べるか (選べなければ、見えている選択肢を聞いて相談する)

**担当者が画面でやること**

1. 設定のユーザーの画面で、上の表のライセンス・プロファイル・ロケール・言語・タイムゾーンでユーザーを作る
2. そのユーザーに権限セットライセンス `Salesforce API Integration` を割り当てる

**Claude Code がやること**

- 画面の操作を案内し、担当者が見ている画面の名前・選択肢を聞きながら進める (この手順のコマンドはありません)

**確かめ方**

- 担当者が、ユーザーの詳細でライセンス・プロファイル・ロケール・言語・タイムゾーンが上の表のとおりで、権限セットライセンスが割り当たっていることを画面で確かめた

### 手順 4. 権限セットを連携ユーザーに割り当てる

**担当者が画面でやること**

- 手順 2 でデプロイした権限セット `CLB_Connector_Test` (表示ラベル `CLB Connector Test Permissions`) を、連携ユーザーに割り当てる

**つまずいたとき**

- 前任者の最初の手順では、権限セットを作るときにライセンスを `Salesforce API Integration` にしていました。リポジトリのメタデータの権限セットにはライセンスの指定がありません。割り当てで断られたら、担当者に画面のメッセージを聞いて相談します

**確かめ方**

- 担当者が、連携ユーザーの「権限セットの割り当て」に `CLB Connector Test Permissions` があることを画面で確かめた
- (連携ユーザーから見えるかは手順 8 で確かめます)

### 手順 5. 外部クライアントアプリケーションを作る

**担当者に聞くこと**

- 外部クライアントアプリケーション (External Client App) の作成の画面が見えるか (見えなければ、見えているメニューを聞く。README では既存の接続アプリケーションでも可としています)

**担当者が画面でやること**

前任者の組織では、名前 `CLB Salesforce Connector Test` で次を設定しました ([README.md](../README.md) の「Salesforce 側の準備」と同じ)。

1. OAuth を有効にする
2. OAuth のスコープに API の利用 (`api`) を含める
3. クライアント資格情報フロー (Client Credentials Flow) を有効にする
4. ポリシーで、クライアント資格情報フローの実行ユーザー (Run As) に手順 3 の連携ユーザーを指定する (実行ユーザーは空にできません)
5. My Domain の URL (`https://<...>.my.salesforce.com` の形) を控える

画面の名前・手順は Salesforce の版で変わります。分からなければ Salesforce のヘルプの「外部クライアントアプリケーション」「OAuth 2.0 クライアントログイン情報フロー」を担当者に見てもらいます。

**Claude Code がやること**

- 上の 1〜5 を、担当者が見ている画面に合わせて案内する
- コンシューマー鍵・秘密の画面のスクリーンショットや値を会話に貼らないよう、先に伝える (値は手順 7 で担当者が自分で入力します)

**確かめ方**

- 担当者が、スコープ `api`・クライアント資格情報フローの有効・実行ユーザー = 連携ユーザー を画面で確かめた (トークンが取れるかは手順 8)

### 手順 6. 画面からデータを作る

API では作れない「画面から付けたファイル・連携ユーザー以外が付けたファイル」を、管理者が画面で用意します。それ以外のデータは作りません (テストが自分で作って消します)。

| データ | 内容 |
|---|---|
| 取引先 | 取引先名 `CLB Files Test` を 1 件。名前に `CLB Files Test` を含む取引先はこれ 1 件だけにする (テストは部分一致で検索して 1 件を期待します) |
| ファイル 1 | `テスト資料.txt`。7 バイト (`hello` と改行 CRLF) |
| ファイル 2 | `noext` (拡張子なし)。3 バイト (`abc`、改行なし) |
| 商談 | 集計の画面 (テスト 4) が商談を集計します。商談が 0 件の組織で表が出るかはコードからは決まらないので、0 件なら担当者と相談して取引先付きの商談を 1 件作る |

**Claude Code がやること**

1. ファイル 2 つを、リポジトリの外の一時フォルダに作る (大きさがちょうどになるよう、バイトで書く)。

   ```powershell
   $dir = Join-Path $env:TEMP 'clb-salesforce-seed'
   New-Item -ItemType Directory -Force $dir | Out-Null
   [IO.File]::WriteAllBytes((Join-Path $dir 'テスト資料.txt'), [Text.Encoding]::ASCII.GetBytes("hello`r`n"))
   [IO.File]::WriteAllBytes((Join-Path $dir 'noext'), [Text.Encoding]::ASCII.GetBytes('abc'))
   Get-ChildItem $dir | Select-Object Name, Length
   ```

2. 作ったフォルダの場所を担当者に伝える
3. 商談の件数を確かめる: `sf data query --target-org <別名> --query "SELECT COUNT() FROM Opportunity"`

**担当者が画面でやること**

1. 管理者で取引先 `CLB Files Test` を作る
2. その取引先の「ファイル」関連リストから、上の 2 つをアップロードする

**確かめ方**

- `sf data query --target-org <別名> --query "SELECT COUNT() FROM Account WHERE Name LIKE '%CLB Files Test%'"` が 1
- 担当者が、取引先の「ファイル」関連リストに 2 つあり、大きさが 7 バイトと 3 バイトであることを画面で確かめた
- 商談が 1 件以上ある (または、0 件のままにすると担当者と決めた)

### 手順 7. 接続情報を入れる

「4. 接続情報の置き方」のとおりです。**秘密は担当者が自分で入力し、Claude Code は値を聞きません。**

**担当者がやること**

1. Claude Code をいったん終了する
2. PowerShell をリポジトリのルートで開き、`.\Docs\Set-SalesforceTestConnection.ps1` を実行して、My Domain の URL・コンシューマー鍵・コンシューマーの秘密を入力する
   (スクリプトは入力を待つので、Claude Code からは実行できません。秘密は伏せ字で入力されます)
3. 同じ PowerShell から Claude Code を起動する (Claude Code とそのコマンドが環境変数を引き継ぎます)

**Claude Code がやること**

- 値を出さずに、入っているかだけを確かめる: `[string]::IsNullOrWhiteSpace($env:ConnectionStrings__Salesforce)` が `False`

**確かめ方**

- 上のコマンドが `False`

### 手順 8. 連携ユーザーでつながることを確かめる

テストの前に、連携ユーザーでトークンが取れて、テストが使うオブジェクト・項目・フローが見えることを確かめます。リポジトリにこの確認の道具は無いので、Claude Code がリポジトリの外の一時フォルダにスクリプトを作って実行します (リポジトリには入れません)。

**Claude Code がやること**

次の形のスクリプトを一時フォルダに作り、手順 7 の PowerShell から起動した Claude Code の中で実行します。出すのは成否・件数・項目名だけで、URL・鍵・秘密・トークン・Id は出しません。

```powershell
$ErrorActionPreference = 'Stop'
$b = New-Object System.Data.Common.DbConnectionStringBuilder
$b.ConnectionString = $env:ConnectionStrings__Salesforce
$url = ([string]$b['Url']).Trim().TrimEnd('/')
$form = @{ grant_type = 'client_credentials'; client_id = ([string]$b['ClientId']).Trim(); client_secret = ([string]$b['ClientSecret']).Trim() }
try {
    $token = Invoke-RestMethod -Method Post -Uri "$url/services/oauth2/token" -Body $form -ContentType 'application/x-www-form-urlencoded'
} catch {
    # エラーのコードと説明だけを出す (URL・鍵・秘密は出さない)
    $e = $_.ErrorDetails.Message | ConvertFrom-Json -ErrorAction SilentlyContinue
    "トークンが取れない: $($e.error) $($e.error_description)"
    exit 1
}
'トークン: 取れた'
$h = @{ Authorization = "Bearer $($token.access_token)" }
$api = "$($token.instance_url)/services/data/v68.0"
function Get-Count([string]$soql) { (Invoke-RestMethod -Uri "$api/query?q=$([uri]::EscapeDataString($soql))" -Headers $h).totalSize }
"取引先 CLB Files Test: $(Get-Count "SELECT COUNT() FROM Account WHERE Name = 'CLB Files Test'") 件"
"商談: $(Get-Count 'SELECT COUNT() FROM Opportunity') 件"
foreach ($o in 'Account', 'Contact', 'Opportunity', 'OpportunityLineItem', 'Delivery__c', 'CLBTest__c', 'CLBWriteTest__c', 'ContentDocument') {
    $d = Invoke-RestMethod -Uri "$api/sobjects/$o/describe" -Headers $h
    "$o : " + (($d.fields | ForEach-Object name) -join ',')
}
$r = Invoke-RestMethod -Method Post -Uri "$api/actions/custom/flow/CountAccounts" -Headers $h -ContentType 'application/json' -Body '{"inputs":[{"Industry":"Manufacturing"}]}'
"フロー CountAccounts: isSuccess=$($r[0].isSuccess) Count=$($r[0].outputValues.Count)"
```

`CountAccounts` は取引先を数えるだけで、何も書きません。

**確かめ方**

- 「トークン: 取れた」が出る
- 取引先 `CLB Files Test` が 1 件 (連携ユーザーから見える)
- 8 つのオブジェクトの describe が通り、「3-A.」の表の項目が出る (取引先は `Industry`・`Phone`・`AccountCode__c` など、`Delivery__c` は 12 個のカスタム項目)
- フロー `CountAccounts` が `isSuccess=True`

失敗したときの読み方は「6. つまずく所」の表です。

### 手順 9. 実物のテストを流す

「5. テストの流し方と期待する結果」のとおりです。DesignerTest の 1 件 (データを書かない) を先に、SeleniumTest の 5 件を後に流します。

**担当者に聞くこと**

- DesignerTest はデザイナの画面が立ち上がるので、実行中にマウス・キーボードに触らないでもらえるか

**確かめ方**

- DesignerTest 1 件・SeleniumTest 5 件が成功

### 手順 10. (任意) 価格表と商品

自動のテストには要りません。サンプル画面の商談品目を実物で試すとき (TODO の 1 の残り) に用意します。

**担当者が画面でやること**

1. 標準価格表 (Standard Price Book) を有効にする
2. 商品 `CLB テスト商品` (有効) を作り、標準価格表に単価 1,000 で登録する (価格表エントリも有効)

**確かめ方**

- `sf data query --target-org <別名> --query "SELECT COUNT() FROM PricebookEntry WHERE Product2.Name = 'CLB テスト商品' AND IsActive = true"` が 1 以上

### 3-A. テストが前提にする定義

`Docs/SalesforceTestMetadata/` の中身です。数式・自動採番は読み取り専用です。

#### 標準オブジェクトに足す項目

| オブジェクト | 表示ラベル | API 名 | 型 | 設定 |
|---|---|---|---|---|
| 取引先 (Account) | 取引先コード | `AccountCode__c` | テキスト (20) | ユニーク (大文字と小文字を区別する)・外部 ID |
| 商談 (Opportunity) | 税込金額 | `AmountWithTax__c` | 数式 (通貨・18, 0) | `Amount * 1.1` |

#### `Delivery__c` (納品。サンプル画面の前提・SeleniumTest のメタ情報の更新で読む)

表示ラベル・複数形 `納品`、レコード名 `納品名` (テキスト)、共有 ReadWrite。

| 表示ラベル | API 名 | 型 | 設定 |
|---|---|---|---|
| 納品番号 | `No__c` | 自動採番 | 表示形式 `D-{00000}`・開始番号 1 |
| 商談 | `Opportunity__c` | 参照関係 (商談) | 必須にしない・削除時 SetNull・子リレーション名 `Deliveries` |
| 納品コード | `DeliveryCode__c` | テキスト (20) | ユニーク (大文字と小文字を区別しない)・外部 ID |
| 予定日 | `ScheduledDate__c` | 日付 | |
| 納品日時 | `DeliveredAt__c` | 日付/時間 | |
| 希望時刻 | `DeliveryTime__c` | 時間 | |
| 至急 | `IsUrgent__c` | チェックボックス | 既定 オフ |
| 値引率 | `DiscountRate__c` | パーセント (5, 2) | |
| 数量 | `Quantity__c` | 数値 (18, 0) | |
| オプション | `Options__c` | 複数選択リスト | `Gift`/ギフト包装・`Express`/速達・`Fragile`/割れ物・`Weekend`/土日配達。値セットに制限 |
| 状況 | `Status__c` | 選択リスト | `Planned`/予定 (既定)・`Shipped`/出荷済み・`Delivered`/納品済み・`Cancelled`/取消。値セットに制限 |
| 備考 | `Notes__c` | ロングテキストエリア (32,768) | 表示行数 5 |

#### `CLBTest__c` (読み出し・条件・照合の確認。DesignerTest が型を確かめる)

表示ラベル `CLB テスト`、レコード名 `名前` (テキスト)、共有 ReadWrite。

| 表示ラベル | API 名 | 型 | 設定 |
|---|---|---|---|
| テキスト | `Text__c` | テキスト (255) | |
| 一意テキスト | `UniqueText__c` | テキスト (100) | ユニーク (大文字と小文字を区別しない) |
| 一意テキスト (区別) | `UniqueTextCs__c` | テキスト (100) | ユニーク (大文字と小文字を区別する) |
| 複数選択 | `Multi__c` | 複数選択リスト | `a`・`b`・`c`。値セットに制限 |
| チェック | `Check__c` | チェックボックス | **既定 オン** (作成で省いたときの既定値を見るため) |
| 数値 | `Num__c` | 数値 (18, 2) | |
| 日付 | `Date__c` | 日付 | |
| 日時 | `DateTime__c` | 日付/時間 | |
| 取引先 | `Account__c` | 参照関係 (取引先) | 必須にしない・削除時 SetNull・子リレーション名 `CLBTests` |

DesignerTest は、メタ情報のファイルで `Text__c` = string・`Num__c` = double・`Date__c` = date・`DateTime__c` = datetime・`Check__c` = boolean・`Multi__c` = multipicklist・`Account__c` = reference になることを確かめます。

#### `CLBWriteTest__c` (書き込みのエラーの確認・フロー `CLB_Fail` が使う)

表示ラベル `CLB 書き込みテスト`、レコード名 `名前` (テキスト)、共有 ReadWrite。

| 表示ラベル | API 名 | 型 | 設定 |
|---|---|---|---|
| 数値 | `Num__c` | 数値 (18, 2) | |
| 必須 | `Required__c` | テキスト (50) | 値を必須にする |
| 外部キー | `ExtKey__c` | テキスト (50) | ユニーク (大文字と小文字を区別しない)・外部 ID |
| 短い | `Short__c` | テキスト (5) | |
| 制限つき選択 | `RestrictedPick__c` | 選択リスト | `X`・`Y`。値セットに制限 |
| 数式 | `Formula__c` | 数式 (数値・18, 2) | `Num__c * 2` |

入力規則は 1 つだけ: 名前 `NumMustNotBeNegative`・条件 `Num__c < 0`・メッセージ `Num must not be negative`・表示場所 `Num__c`。

#### フロー (自動起動・トリガーなし・有効)

| API 名 | 入力 | 出力 | 動き | 使うもの |
|---|---|---|---|---|
| `CountAccounts` | `Industry` (テキスト) | `Count` (数値・小数 0) | `Industry` が空なら全取引先、空でなければ業種が等しい取引先を取得して件数を `Count` に入れる | SeleniumTest のテスト 3・サンプル画面「取引先の件数 (フロー)」 |
| `CLB_Stamp` | `Message` (テキスト・入出力) | `Message` | 末尾に ` (done)` を付ける | 手の確認 (T8) |
| `CLB_DateOut` | なし | `OutDateTime` (日付/時間)・`OutDate` (日付) | 今の日時・日付を入れる | 手の確認 (T8) |
| `CLB_Fail` | なし | なし | `CLBWriteTest__c` を `Name` = `fail` だけで作る (必須の `Required__c` が無いので必ず失敗する)。障害パスなし | 手の確認 (T8) |

#### 呼び出し可能 Apex

| クラス | 入力 | 戻り値 | 連携ユーザーのアクセス |
|---|---|---|---|
| `Greeting` | `name` (必須) | `Hello, <name>` | あり (権限セットで与える) |
| `CLBNoAccess` | 文字の値 | 受けた値そのまま | **なし** (アクセスの無い Apex の応答を見るため。与えない) |

#### 権限セット `CLB_Connector_Test`

| 種類 | 内容 |
|---|---|
| オブジェクト | 取引先・取引先責任者・商談・商品 (Product2)・価格表 (Pricebook2)・`Delivery__c`・`CLBTest__c`・`CLBWriteTest__c` の参照・作成・編集・削除 (すべての参照・すべての変更は無し)。商談品目に独立したオブジェクトの権限の欄はありません |
| 項目 | 上のカスタム項目すべて (数式・自動採番は参照だけ) と、取引先・取引先責任者・商談・商談品目・商品の標準項目 (編集できない項目は参照だけ)。全部で 99 項目 |
| Apex クラス | `Greeting` だけ |
| システム権限 | フローを実行 (`RunFlow`) |

#### テストと Example のデザインが読む項目

メタ情報は、連携ユーザーに項目の権限がある項目だけを取り込みます。Example のモジュールが使う項目は次のとおりです (`SystemModstamp`・`Id`・`Name` などは除く)。

| オブジェクト | 項目 |
|---|---|
| Account | `AccountCode__c`・`AnnualRevenue`・`Description`・`Industry`・`NumberOfEmployees`・`Phone`・`Type`・`Files` (疑似の列) |
| Contact | `AccountId`・`Birthdate`・`DoNotCall`・`Email`・`FirstName`・`LastName`・`Phone`・`Title` |
| Opportunity | `AccountId`・`Amount`・`AmountWithTax__c`・`CloseDate`・`Description`・`IsPrivate`・`Probability`・`StageName` |
| OpportunityLineItem | `OpportunityId`・`Quantity`・`ServiceDate`・`TotalPrice`・`UnitPrice` |
| Delivery__c | 上の 12 項目すべて |

Example の選択リストの Enum (`AccountIndustry` など) はモックから写したものです。業種の `Manufacturing` (「製造」) はテスト 3 が使います。

#### 組織の設定 (前任者の組織)

| 項目 | 値 |
|---|---|
| エディション | Developer Edition |
| 複数通貨 | 無効 (通貨 USD)。有効にしない (コネクターは複数通貨を扱いません。TODO の「複数通貨の組織」) |
| API の版 | 接続文字列の既定 68.0 (組織の版の一覧にあること) |

## 4. 接続情報の置き方

接続情報はリポジトリに置きません。テストが読むのは環境変数だけです。

| 環境変数 | 値 |
|---|---|
| `ConnectionStrings__Salesforce` | `Provider=Salesforce;Url=<My Domain の URL>;ClientId=<コンシューマー鍵>;ClientSecret=<コンシューマーの秘密>` |
| `SALESFORCE_RUN_LIVE` | `1` (実物のテストを動かすときだけ。Claude Code がテストのコマンドの前に入れる) |

- `Url` は `https://<...>.my.salesforce.com` の形 (`https` 必須・パスと問い合わせは付けない)。`ApiVersion` は既定 68.0 なので書かなくてよい。`Objects` はテストが決め直すので書かない
- **勧める置き方**: [Set-SalesforceTestConnection.ps1](Set-SalesforceTestConnection.ps1) を担当者がその PowerShell で実行する (URL・鍵・秘密を聞いて、そのセッションだけに入れます)。PowerShell を閉じれば消えます
- **ユーザーの環境変数に置く場合**: 担当者が自分で設定します (Claude Code は値を扱いません)。テストを流す PowerShell では、
  `$env:ConnectionStrings__Salesforce = [Environment]::GetEnvironmentVariable('ConnectionStrings__Salesforce','User')` で読み込みます (値は表示されません)
- ファイルに書いて残すなら、リポジトリの外に置きます。リポジトリの中の `designer.settings.Development.json` などに書かない (Example を手で実物につなぐときは [Example.md](Example.md) の「実物の Salesforce につなぐ」のとおり、デザインをリポジトリの外に写して使います)
- テストは接続文字列・URL・鍵・秘密を出力に出しません (サーバーの出力・失敗のメッセージは伏せてから出します)

## 5. テストの流し方と期待する結果

ビルドの手順は [CLAUDE.md](../CLAUDE.md) の「ビルド・テスト」です。手順 7 の PowerShell から起動した Claude Code で、リポジトリのルートから次を流します。

### DesignerTest (1 件)

```powershell
cd Source
$env:MSBUILDDISABLENODEREUSE = '1'
& "<VS の MSBuild.exe>" Codeer.LowCode.Blazor.Connectors.Salesforce.DesignerTest/Codeer.LowCode.Blazor.Connectors.Salesforce.DesignerTest.csproj -restore -m:1 -v:m -p:UseSharedCompilation=false
$env:SALESFORCE_RUN_LIVE = '1'
dotnet test Codeer.LowCode.Blazor.Connectors.Salesforce.DesignerTest/bin/Debug/net8.0-windows/Codeer.LowCode.Blazor.Connectors.Salesforce.DesignerTest.dll --no-build --filter "TestCategory=SalesforceLive"
```

- 期待: 1 件成功。メタ情報のファイル (一時フォルダ) に Account / Contact / Opportunity / OpportunityLineItem / Delivery__c / CLBTest__c / CLBWriteTest__c の 7 つだけが入り、Account に `Files` があり、接続情報が入っていない
- デザイナの画面が立ち上がります。実行中はマウス・キーボードに触りません。データは書きません

### SeleniumTest (5 件)

```powershell
cd Source
$env:MSBUILDDISABLENODEREUSE = '1'
dotnet build Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest -m:1
$env:SALESFORCE_RUN_LIVE = '1'
dotnet test Codeer.LowCode.Blazor.Connectors.Salesforce.SeleniumTest --no-build --filter "TestCategory=SalesforceLive"
```

- 期待: 5 件成功。ビルドで Example の Web アプリ (net10) も作られ、テストがそれを起動します
- 失敗すると、スクリーンショット (出力の `TestResults`) と、伏せたサーバーの出力が残ります

### 組織に残るもの・片付け方

| 書くもの | 残るか |
|---|---|
| DesignerTest | 何も書きません |
| SeleniumTest の `CLB-RUN-<GUID>` の取引先 | テストの中で削除します。途中で失敗しても後始末でコネクターから消します |
| SeleniumTest の `CLB-RUN-<GUID>-a.txt`・`-b.bin` のファイル | 関連付けを外してもファイルは残るので、後始末でファイル (ContentDocument) ごと消します |
| 既存の行 (`CLB Files Test` とそのファイル・商談など) | 読むだけです |

- 実物のテストで書いてよいのは、実行ごとに作る `CLB-RUN-<GUID>` の行だけです (テストを足すときもこの規則を守り、後始末もテストにさせます)
- 残っていないかは、テスト 5 が確かめます。手で確かめるなら
  `sf data query --target-org <別名> --query "SELECT COUNT() FROM Account WHERE Name LIKE 'CLB-RUN-%'"` と、同じく `ContentDocument` の `Title LIKE 'CLB-RUN-%'` が 0 件。
  残っていたら、担当者と確かめてから消します (Id を出力に出すときは、ファイルに書き写しません)
- 消した行はごみ箱に入ります。Developer Edition はデータの容量が小さいので、気になれば担当者が画面でごみ箱を空にします

## 6. つまずく所

| 症状 | 原因 (リポジトリの記録から) | 対処 |
|---|---|---|
| トークンの要求が 400 `invalid_client_id` | ClientId の誤り | 担当者に手順 7 をやり直してもらう |
| トークンの要求が 400 `invalid_client` | 秘密の誤り | 同上 |
| トークンの要求が 400 `invalid_grant` (`client credentials flow not enabled`) | アプリでクライアント資格情報フローが無効 | 手順 5 の 3・4 を担当者に確かめてもらう |
| 「Objects に書いたオブジェクトが無い」で止まる | 連携ユーザーにそのオブジェクトの権限が無い (権限が無いオブジェクトは一覧に出ない) | 手順 4 の割り当てを確かめる |
| 項目がメタ情報に入らない・DesignerTest で項目が無い | 項目の権限 (項目レベルセキュリティ) が無い項目は describe に出ない | 権限セットの項目の権限を確かめる。前任者の組織でも、最初は標準項目の権限がほとんど無く、業種・取引先 Id・金額が見えなかった |
| フロー `CountAccounts` が `INVALID_FIELD` で失敗 | フローは連携ユーザーの項目の権限で動く (取引先の業種が読めない) | 取引先の `Industry` の項目の権限 |
| フローが `UNKNOWN_EXCEPTION` (「実行ユーザーにフローの実行に必要なアクセス権がありません」) | 権限セットに「フローを実行」が無い | 権限セットのシステム権限 |
| フローが 400 `MISSING_RECORD` (`Action name not found`) | その API 名のフローが無い・有効でない | 手順 2 のフローの有効化 |
| API でつながるが、取引先・取引先責任者・商談がオブジェクトの一覧に出ない | オブジェクトの権限が無い (前任者の組織の最初の状態。ライセンスが Salesforce Integration の連携ユーザーには、権限セットライセンス `Salesforce API Integration` を割り当ててから権限セットを割り当てた) | 手順 3 の 2・手順 4 |
| `CLB Files Test` が連携ユーザーから見えない | 管理者が作った行を読めない (権限セットに「すべての参照」は無い) | 担当者に組織の共有の設定を画面で確かめてもらう (前任者の組織では見えていた) |
| テスト 1 の件数・大きさが合わない | `CLB Files Test` を含む取引先が 2 件以上ある・ファイルの大きさが違う | 手順 6 の表のとおりに直す |
| サンプル画面の取引先責任者で項目が足りない | 権限セットのファイルに `Contact.DoNotCall` の項目の権限が入っていない (Live のテストは取引先責任者の画面を開きません) | サンプル画面を手で試すときだけ、担当者と相談して足す |
| サンプル画面の商談品目が追加できない | 実物の商談品目は価格表エントリ (`PricebookEntryId`) が要る。権限セットには価格表エントリの参照が入っていない (前任者は 2 回目の依頼で足すよう頼んだ) | 手順 10 と、担当者と相談して価格表エントリの参照を足す |

ほかに知っておくこと:

- **照合は連携ユーザーのロケールで変わります** (ja_JP と en_US で `=`・`LIKE`・GROUP BY の大文字小文字・全角半角・かなの扱いが違う。[RealOrg-TestResults.md](RealOrg-TestResults.md) の T2)。前任者の組織と同じ ja_JP にします
- **秘密の画面を他人や道具に見せない**: 前任者の準備では、外部の道具に画面の操作を任せたときに操作ログに秘密が残りました。コンシューマー鍵と秘密の画面は担当者だけが開き、スクリーンショットを会話に貼りません
- **トークンの取り消し**: 画面から連携ユーザーの OAuth セッションを取り消しても、前任者の確認では照会は失敗しませんでした (取り直したのか、取り消しが効かなかったのかは分けられていない)。環境づくりでは取り消しません
- **`sf` CLI は管理者としてつながります。**連携ユーザーから見えるかどうかは `sf` では確かめられないので、手順 8 のスクリプトで確かめます

## 7. 守ること

- **公開リポジトリです。** 実在の組織の URL・組織 ID・レコードの Id・コンシューマー鍵・秘密・トークン・利用者名・パスワードを、リポジトリのファイル・コミット・テストの出力・ログに入れません。例の URL は `example.my.salesforce.com` を使います
- **業務のデータがある組織を使いません。** テスト専用の Developer Edition だけを使います
- 秘密は担当者が自分で入力します。Claude Code は値を聞かず、表示せず、ファイルに書きません
- 実物のテストが書いてよいのは `CLB-RUN-<GUID>` の行だけです。既存の行は読むだけにします
- この文書に無い設定を組織に足しません。足したら、この文書と `Docs/SalesforceTestMetadata/` (メタデータ) をそろえます
- 実物で確かめていないことを「確認済み」と書きません
