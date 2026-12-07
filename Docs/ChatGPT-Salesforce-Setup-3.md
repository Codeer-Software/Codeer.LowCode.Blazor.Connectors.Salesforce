# ChatGPT への Salesforce テスト環境の設定依頼 (3 回目: Salesforce のアカウントでのログイン)

Salesforce コネクターに「Salesforce のアカウントでアプリにログインする」機能 (OpenID Connect の認可コードフロー) を足しました。
手元のモックでは確かめましたが、実物の組織ではまだです。テスト用の Developer Edition の組織に、ログイン用の外部クライアントアプリを 1 つ作ってください。
設定が終わったら、利用者が手元の PC でサンプルのアプリを起動し、ブラウザーで Salesforce にログインして確かめます。

## 守ること

- 対象はテスト用の Developer Edition の組織だけ。業務のデータがある組織では作業しない
- コンシューマー鍵・コンシューマーの秘密・トークン・パスワードを、報告やログに残さない。**コンシューマー鍵と秘密を表示する画面は開かない** (利用者が自分で開いて控えます)
- 既存の外部クライアントアプリ `CLB Salesforce Connector Test` (データの読み書き用・Client Credentials Flow) は変更しない。今回は別のアプリを新しく作る
- 下に書いていない設定 (ユーザー・権限セット・共有・フロー・セッションの設定など) は変えない
- 画面の名前が下の書き方と違うときは、いちばん近い項目を選び、実際の名前を報告に書く。迷ったら作らずに報告する

## 1. 外部クライアントアプリを作る

設定 → 外部クライアントアプリケーションマネージャ (External Client App Manager) で、新しい外部クライアントアプリを作ります。

| 項目 | 値 |
|---|---|
| 名前 | `CLB Salesforce Login Test` |
| API 名 | `CLB_Salesforce_Login_Test` |
| 連絡先メール | この組織のシステム管理者のメール |
| 配布の状態 | ローカル (この組織の中だけで使う) |

OAuth の設定 (Enable OAuth) を有効にして、次のとおりにします。

| 項目 | 値 |
|---|---|
| コールバック URL | `https://localhost:7137/signin-salesforce` (1 行だけ。末尾に `/` を付けない・全部小文字) |
| OAuth スコープ | `openid` (一意のユーザー識別子へのアクセス)・`profile` (プロファイル)・`email` (メール) の 3 つ。`api`・`refresh_token`・`full` は付けない |
| 認可コードフロー (Web サーバーフロー) | 使える状態にする (有効・無効の選択があれば有効) |
| PKCE を必須にする (Require Proof Key for Code Exchange) | オン |
| Web サーバーフローで秘密を必須にする (Require Secret for Web Server Flow) | オン |
| Client Credentials Flow | オフ |
| デバイスフロー・JWT ベアラーフロー・トークン交換など、そのほかのフロー | オフ |
| ID トークンの設定 (標準の要求を含める・カスタム属性を含める など) | 既定のまま (変えない) |

## 2. アプリのポリシー

作ったアプリのポリシー (Policies) を次のとおりにします。

| 項目 | 値 |
|---|---|
| 許可されているユーザー (Permitted Users) | すべてのユーザーが自己承認できる (All users can self-authorize) |
| IP 制限の緩和 (IP Relaxation) | 既定のまま |
| 更新トークンのポリシー | 既定のまま |

「管理者が承認したユーザーは事前承認済み」しか選べないときは、それを選び、このアプリにシステム管理者のプロファイルを割り当てて、そのことを報告に書いてください。

## 3. 公開されている設定を読む

ブラウザーの新しいタブで、次の URL を開きます (ログインは要りません。秘密は含まれません)。

```
<この組織の My Domain の URL>/.well-known/openid-configuration
```

My Domain の URL は、設定 → 私のドメイン (My Domain) の「現在の [私のドメイン] の URL」です (`https://<名前>.develop.my.salesforce.com` のような形)。
表示された JSON から、次の値をそのまま写して報告してください。

- `issuer`
- `authorization_endpoint`
- `token_endpoint`
- `userinfo_endpoint`
- `jwks_uri`
- `end_session_endpoint` (無ければ「無い」)
- `response_modes_supported` (無ければ「無い」)
- `scopes_supported`
- `code_challenge_methods_supported` (無ければ「無い」)

## 4. ログインに使うユーザーを確かめる

利用者がログインに使うのは、この組織のシステム管理者のユーザーです。設定 → ユーザーでそのユーザーを開き、次を報告してください (パスワードは見ない・変えない)。

- ユーザー名 (Username) とメール
- 有効 (Active) かどうか
- ユーザーの詳細の画面の URL に含まれるユーザーの Id (`005` で始まる文字。15 桁か 18 桁かもそのまま)

## 5. 報告

次をまとめて報告してください。鍵・秘密・パスワードは書かないでください。

1. 「1.」「2.」の各項目について、設定できたか。画面の実際の項目名が違ったものは、その名前
2. 設定できなかった項目・選択肢が無かった項目と、そのとき見えていた選択肢
3. 「3.」で写した値
4. 「4.」の内容
5. My Domain の URL
6. 利用者がコンシューマー鍵と秘密を控えるときに開く画面までの道順 (メニューの名前を順に。画面そのものは開かない)

設定が反映されるまで 10 分ほどかかることがあります。作り終えた時刻も書いてください。

## 設定のあと (利用者と Claude Code がすること)

ChatGPT の作業ではありません。覚え書きです。

1. 利用者が「5.」の 6 の道順でコンシューマー鍵と秘密を開き、手元の PC の環境変数に入れる (リポジトリのファイルには書かない)
   - `SalesforceLogin__ClientId`・`SalesforceLogin__ClientSecret`・`SalesforceLogin__Url` (My Domain の URL)
2. Example を `https://localhost:7137` で起動し、ログイン画面の「Salesforce」のボタンから、利用者が自分でログインする
3. 確かめること (TODO.md の「1. 実物の Salesforce で確かめる」のログインの行):
   - ログインが通るか (認可コードがクエリで返るか・PKCE・ID トークンの検証)
   - UserInfo の `user_id` の桁数と、`sub` の末尾が `/` + `user_id` か
   - 方式 1 (ユーザーの表の外部ログイン名の列に「4.」の Id) と方式 2 (`User` の Id) の両方で、本人に結び付くか
   - アプリのログアウトの後に Salesforce のログインが残ること
4. 結果を `Docs/RealOrg-TestResults.md` と README・TODO.md に反映する
