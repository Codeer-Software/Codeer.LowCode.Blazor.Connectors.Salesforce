# ChatGPT への Salesforce テスト環境の設定依頼

> 前任者が組織を準備したときの依頼で、経緯の資料として残しています。今のテスト環境の作り方は [TestEnvironment.md](TestEnvironment.md) です。

Salesforce コネクター (Codeer.LowCode.Blazor のモジュールを Salesforce のオブジェクトにつなぐライブラリ) を、Developer Edition の組織で確かめるための準備をお願いします。
設定が終わったら、Claude Code が REST API (クライアント資格情報フロー) でつないで確認します。データの行は、下の「6.」に書いたもの以外は Claude Code が API で作るので、作らないでください。

## 前提 (設定済み)

- 外部クライアントアプリ `CLB Salesforce Connector Test` (OAuth の `api` スコープ・Client Credentials Flow・実行ユーザーの設定済み)
- 以下では、このアプリの Client Credentials Flow の実行ユーザーを「連携ユーザー」と呼びます

## 守ること

- コンシューマー鍵・シークレット・アクセストークン・パスワードを結果の報告に書かない
- API 名 (末尾 `__c` まで) は下に書いたとおりにする。作れなかった・違う名前になった場合は報告に書く
- 下に書いていない設定 (共有ルール・入力規則・トリガー・フローなど) は足さない (テストの結果が変わるため)
- 迷ったら作らずに報告する

## 1. 連携ユーザー

1. ロケールは `日本語 (日本)` (ja_JP)、言語は日本語、タイムゾーンは `(GMT+09:00) 日本標準時 (Asia/Tokyo)` にする。設定後の値を報告する
2. 権限セット `CLB_Connector_Test` を作り、連携ユーザーに割り当てる (「8.」で権限を足していく)
3. 現状、連携ユーザーは API でつながるが、取引先・取引先責任者・商談が見えていない (オブジェクトの一覧に出ない)。オブジェクトの権限が無いため。
   連携ユーザーのユーザーライセンスとプロファイルを確認して報告する。ライセンスが `Salesforce Integration` なら、権限セットライセンス `Salesforce API Integration` を割り当ててから、「8.」の権限セットを割り当てる
   (権限セットの作成時に、ライセンスを `Salesforce API Integration` にする)

## 2. 既存オブジェクトのカスタム項目 (サンプル画面の前提)

| オブジェクト | 表示ラベル | API 名 | 型 | 設定 |
|---|---|---|---|---|
| 取引先 (Account) | 取引先コード | `AccountCode__c` | テキスト (20) | ユニーク (大文字と小文字を区別する)・外部 ID |
| 商談 (Opportunity) | 税込金額 | `AmountWithTax__c` | 数式 (通貨・小数 0 桁) | 数式 `Amount * 1.1` |

## 3. カスタムオブジェクト `Delivery__c` (サンプル画面の前提)

表示ラベル `納品` / 複数形 `納品` / オブジェクト名 `Delivery`。レコード名は `納品名` (テキスト)。「活動を許可」「項目履歴管理」は不要。

| 表示ラベル | API 名 | 型 | 設定 |
|---|---|---|---|
| 納品番号 | `No__c` | 自動採番 | 表示形式 `D-{00000}`・開始番号 1 |
| 商談 | `Opportunity__c` | 参照関係 (商談) | 必須にしない・子リレーション名 `Deliveries` |
| 納品コード | `DeliveryCode__c` | テキスト (20) | ユニーク (大文字と小文字を区別しない)・外部 ID |
| 予定日 | `ScheduledDate__c` | 日付 | |
| 納品日時 | `DeliveredAt__c` | 日付/時間 | |
| 希望時刻 | `DeliveryTime__c` | 時間 | |
| 至急 | `IsUrgent__c` | チェックボックス | デフォルト オフ |
| 値引率 | `DiscountRate__c` | パーセント (3, 2) | 整数部 3 桁・小数部 2 桁 |
| 数量 | `Quantity__c` | 数値 (18, 0) | |
| オプション | `Options__c` | 選択リスト (複数選択) | 値 (API 参照名 / 表示ラベル): `Gift`/ギフト包装・`Express`/速達・`Fragile`/割れ物・`Weekend`/土日配達 |
| 状況 | `Status__c` | 選択リスト | 値: `Planned`/予定 (デフォルト)・`Shipped`/出荷済み・`Delivered`/納品済み・`Cancelled`/取消。「選択リストの値を値セットに定義されている値に制限」をオン |
| 備考 | `Notes__c` | ロングテキストエリア (32,768) | 表示行数 5 |

## 4. テスト用カスタムオブジェクト `CLBTest__c` (読み出し・条件・照合のテスト)

表示ラベル `CLB テスト` / オブジェクト名 `CLBTest`。レコード名は `名前` (テキスト)。

| 表示ラベル | API 名 | 型 | 設定 |
|---|---|---|---|
| テキスト | `Text__c` | テキスト (255) | 必須にしない |
| 一意テキスト | `UniqueText__c` | テキスト (100) | ユニーク (大文字と小文字を区別しない) |
| 一意テキスト (区別) | `UniqueTextCs__c` | テキスト (100) | ユニーク (大文字と小文字を区別する) |
| 複数選択 | `Multi__c` | 選択リスト (複数選択) | 値 `a`・`b`・`c` (API 参照名 = 表示ラベル) |
| チェック | `Check__c` | チェックボックス | **デフォルト オン** (作成で値を省いたときの既定値を見るため) |
| 数値 | `Num__c` | 数値 (16, 2) | |
| 日付 | `Date__c` | 日付 | |
| 日時 | `DateTime__c` | 日付/時間 | |
| 取引先 | `Account__c` | 参照関係 (取引先) | 必須にしない・子リレーション名 `CLBTests` |

## 5. 書き込みのエラーを起こすカスタムオブジェクト `CLBWriteTest__c`

表示ラベル `CLB 書き込みテスト` / オブジェクト名 `CLBWriteTest`。レコード名は `名前` (テキスト)。

| 表示ラベル | API 名 | 型 | 設定 |
|---|---|---|---|
| 必須 | `Required__c` | テキスト (50) | 「値を必須にする」をオン |
| 外部キー | `ExtKey__c` | テキスト (50) | ユニーク (大文字と小文字を区別しない)・外部 ID |
| 短い | `Short__c` | テキスト (5) | |
| 制限つき選択 | `RestrictedPick__c` | 選択リスト | 値 `X`・`Y`。値セットに制限をオン |
| 数値 | `Num__c` | 数値 (16, 2) | |
| 数式 | `Formula__c` | 数式 (数値・小数 2 桁) | 数式 `Num__c * 2` |

入力規則を 1 つだけ作る: 名前 `NumMustNotBeNegative`・条件式 `Num__c < 0`・エラーメッセージ `Num must not be negative`・表示場所は項目 `Num__c`。

## 6. 画面から作るデータ (ファイルのテスト)

API では作れない「画面から付けたファイル・連携ユーザー以外が付けたファイル」を用意します。管理者 (あなたが操作しているユーザー) で行ってください。

1. 取引先を 1 件作る: 取引先名 `CLB Files Test`
2. その取引先の「ファイル」関連リストから、次の 2 つをアップロードする
   - `テスト資料.txt` (中身は `hello` の 1 行)
   - `noext` (拡張子なし。中身は `abc`)
3. 作った取引先の Id (18 桁) を報告する (テストの対象を特定するため)

## 7. フローと Apex

### 自動起動フロー (Autolaunched Flow・トリガーなし)。すべて有効化する

| API 名 | 内容 |
|---|---|
| `CountAccounts` | 入力変数 `Industry` (テキスト・入力で使用可能)、出力変数 `Count` (数値・小数 0・出力で使用可能)。`Industry` が空なら全取引先、空でなければ業種 (`Industry`) が等しい取引先をレコードの取得で全件取り、件数を `Count` に入れる |
| `CLB_Stamp` | 変数 `Message` (テキスト・入力と出力の両方で使用可能)。割り当てで `Message` の末尾に ` (done)` を付ける |
| `CLB_DateOut` | 出力変数 `OutDateTime` (日付/時間) = `{!$Flow.CurrentDateTime}`、`OutDate` (日付) = `{!$Flow.CurrentDate}`。入力なし |
| `CLB_Fail` | レコードの作成で `CLBWriteTest__c` を `Name` = `fail` だけで作る (必須の `Required__c` が無いので失敗する)。障害パスは付けない |

### Apex クラス (開発者コンソールで作成)

```apex
public with sharing class Greeting {
    public class Request {
        @InvocableVariable(required=true)
        public String name;
    }

    @InvocableMethod(label='Greeting')
    public static List<String> run(List<Request> requests) {
        List<String> results = new List<String>();
        for (Request r : requests) {
            results.add('Hello, ' + r.name);
        }
        return results;
    }
}
```

```apex
public with sharing class CLBNoAccess {
    @InvocableMethod(label='CLB No Access')
    public static List<String> run(List<String> values) {
        return values;
    }
}
```

`CLBNoAccess` は連携ユーザーにアクセスを与えない (「Apex クラスへのアクセスが無い」場合の応答を見るため)。

## 8. 権限セット `CLB_Connector_Test`

| 種類 | 内容 |
|---|---|
| オブジェクト | 取引先・取引先責任者・商談・商談品目・商品・価格表・`Delivery__c`・`CLBTest__c`・`CLBWriteTest__c` の参照・作成・編集・削除 |
| 項目 | 上の「2.」〜「5.」のカスタム項目すべての参照と編集 (数式・自動採番は参照だけ) |
| Apex クラス | `Greeting` だけ (`CLBNoAccess` は与えない) |
| システム権限 | 「フローを実行」(Run Flows) |

## 9. 価格表 (商談品目のテスト)

1. 標準価格表 (Standard Price Book) を有効にする
2. 商品 `CLB テスト商品` (有効) を作り、標準価格表に単価 1,000 で登録する

## 10. 報告してほしいこと

番号ごとに「済 / できなかった (理由)」を書いてください。加えて次の値:

- 連携ユーザーのロケール・言語・タイムゾーン・ユーザーライセンス・プロファイル
- 「6.」の取引先の Id
- API 名が指示と違ってしまったもの (あれば)
- 組織のエディション (Developer Edition か)・複数通貨が有効かどうか

## 後で頼むかもしれない操作 (今はしない)

Claude Code のテストの途中で、次の操作をお願いすることがあります。依頼があったときだけ行い、終わったら元に戻してください。

- 連携ユーザーのロケールを `英語 (米国)` (en_US) に変えて戻す (照合の違いを見る)
- 権限セットから「フローを実行」を外して戻す (フローの権限が無い場合の応答を見る)
- 外部クライアントアプリの Client Credentials Flow を無効にして戻す・実行ユーザーを外して戻す (認証の失敗の応答を見る)
- 連携ユーザーのアクセストークンを取り消す (失効したトークンでの応答を見る)
