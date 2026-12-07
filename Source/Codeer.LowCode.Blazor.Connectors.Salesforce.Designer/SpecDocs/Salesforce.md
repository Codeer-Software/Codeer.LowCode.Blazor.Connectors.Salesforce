# Salesforce (Salesforce のオブジェクトをモジュールにする)

「Salesforce の取引先を一覧したい」「Salesforce の商談を画面から直したい」と言われたらこれ。
データソースが Salesforce のモジュールは、**DB のテーブルに結び付けたモジュールと同じ作り**で、読み書きの先が Salesforce の組織のオブジェクト (標準オブジェクト・カスタムオブジェクト) になる。
専用のフィールドは、レコードに付いたファイルを扱う「Salesforce のファイル」(下の「ファイル」) だけ。スクリプトに専用のものは無い。URL・JSON・SOQL を書くことも無い。

Salesforce のデータソースかどうかは、データソースの `ConnectionString` が `Provider=Salesforce;` で始まることで分かる (`DataSourceType` は `Connector` と書かれている)。
扱えるオブジェクトは、メタ情報に取り込んだものだけ。取り込むオブジェクトは接続文字列の `Objects` (API 名のカンマ区切り) で決まり、`Objects` が無ければ組織の業務用らしいオブジェクトが自動で選ばれる。
要るオブジェクトが無ければ、ユーザーに `Objects` に足してメタ情報を更新してもらう (連携用のユーザーに見えていないオブジェクト・項目は取り込めないので、そのときは Salesforce 側の権限の問題として伝える)。

オブジェクトと項目の定義 (テーブルの定義) は、プロジェクトのサーバー専用ファイル (`ServerFiles/salesforce.<データソース名>.metadata.json`) から読まれる (Salesforce には取りに行かない)。
ファイル名のデータソース名は、文字 (日本語などの文字も含む)・数字・`_`・`-`・`.` 以外の文字 (空白・`/`・`:` など) が `_` になっている。
Salesforce のオブジェクトが 1 つも出てこない・要るオブジェクトや項目が無いときは、このファイルが無いか古い。
ユーザーにデザイナのメニュー **Tools > Salesforce のメタ情報を更新** を実行してもらう (このファイルを手で書き換えない)。更新したらデザインをデプロイし直してもらう (アプリも同じファイルを読む)。

メタ情報のファイルの形: `{"ApiVersion": "68.0", "Objects": [{"Name", "Label", "Custom", "Createable", "Updateable", "Deletable", "Fields": [...], "Files"}]}` (`Files` が true のオブジェクトはファイルを付けられる)。
項目 (`Fields` の要素) は `Name` (API 名)・`Label`・`Type` (Salesforce の型)・`Length`・`Precision`・`Scale`・`Nillable`・`Createable`・`Updateable`・`Calculated`・`AutoNumber`・`DefaultedOnCreate`・
`Filterable`・`Sortable`・`Groupable`・`ReferenceTo` (参照先のオブジェクト)・`RelationshipName`・`PicklistValues` (`Value`・`Label`・`Active`)・`RestrictedPicklist`・`NameField`・`ExternalId`・`Unique` など。
false・0・null のキーは書かれていない (無いキーは false)。

## モジュールの作り方

DB のテーブルからモジュールを作るのと同じ手順 (テーブルの定義を読んで、列からフィールドを作る)。Salesforce のオブジェクトがテーブル、項目が列として見える。

| モジュールの設定 | 書く値 |
|---|---|
| `DataSourceName` | Salesforce のデータソース名 |
| `DbTable` | オブジェクトの API 名そのまま (`Account`・`Opportunity`・`Delivery__c`。大文字・小文字も変えない。表示ラベル (`取引先`) ではない) |
| フィールドの `DbColumn` | 項目の API 名そのまま (`Name`・`AccountId`・`Status__c`。名前空間の接頭辞・`__c` も付けたまま) |
| Id フィールド | `DbColumn: "Id"`。手入力にしない (既定のまま。Salesforce が付ける 18 桁の Id) |

Id はレイアウトに置かない (一覧にも出さない)。人が見る番号が要るなら、自動採番の項目 (`AutoNumber`) や名前の項目を TextField で出す。

列の型とフィールド (メタ情報のファイルの `Type`):

| Salesforce の型 | フィールド |
|---|---|
| `string` / `textarea` / `phone` / `url` / `email` / `combobox` / `encryptedstring` | TextField (長いテキストエリアは `IsMultiline: true`) |
| `picklist` (選択リスト) | SelectField + Enum (下の「選択リスト」) |
| `multipicklist` (複数選択リスト) | TextField。値は API 値を `;` でつないだ文字 (`Gift;Express`)。複数選択の専用のフィールドは無い。検索は等しい・等しくない・空欄だけ (In は使えない) |
| `boolean` (チェックボックス) | BooleanField |
| `int` / `long` / `double` / `currency` / `percent` | NumberField (`percent` は 12.5 = 12.5%) |
| `date` | DateField |
| `time` | TimeField |
| `datetime` | DateTimeField。**`SaveAsUtc: true`** (Salesforce の日時は UTC の時点) |
| `reference` (参照) | LinkField (下の「ほかのオブジェクトを指す項目」) |
| `id` | Id フィールドだけ |
| 列 `Files` (メタ情報のオブジェクトの `Files` が true のときだけある。`Fields` には無い) | Salesforce のファイルのフィールド (下の「ファイル」) |

- `base64` (添付の中身)・`address` / `location` (複合項目) はメタ情報に入らない (列にならない)。住所は構成する項目 (`BillingCity` など) を TextField で結ぶ
- 使う項目だけをフィールドにする。フィールドにしていない項目は読みも書きもしない
- 一覧には表示件数 (ページング) を付ける。件数を絞らない読み出しは上限 (接続文字列の `MaxRows`、既定 10000 行) を超えるとエラーになる

### 作成・更新できない項目

数式 (`Calculated`)・自動採番 (`AutoNumber`)・作成日時などのシステム項目は、`Createable` / `Updateable` が false。

- 普通のフィールド (NumberField・TextField など) を結び、**詳細・一覧のレイアウトで `IsViewOnly: true`** にする (表示だけ)
- `IsRequired` にしない。新規では送られない (Salesforce が値を入れる)。更新で値を変えて保存するとエラーになる
- 数式の結果は保存のあとで読み直すと出る (保存の前の画面では空・前の値のまま)
- 作成はできるが更新できない項目 (主従関係の親を指す項目など。`Createable` が true で `Updateable` が false) は、新規のときだけ入力させる。既存の行で値を変えるとエラーになる

### 必須

Salesforce で必須の項目 (`Nillable` が false で `DefaultedOnCreate` が false の項目) も、列としては空を許す形で見える。必須かどうかは保存のときに Salesforce が確かめ、足りなければ保存がエラーになる。
画面で先に止めたいときは、フィールドを `IsRequired: true` にする。入力規則・重複ルール・フロー・トリガーは Salesforce 側で動き、止まれば保存がエラーになる。

### 選択リスト

選択リストの値は、メタ情報のファイルの項目の `PicklistValues` (`Value` = API 値、`Label` = 表示ラベル、`Active`) に、Salesforce の設定の順で入っている。

- 選択リスト 1 つにつき、Enum の定義 `Enums/<名前>.enum.json` を作る。`Members` は `PicklistValues` のうち `Active` が true のものを順に、`Name` = 識別子、`Value` = API 値、`DisplayText` = 表示ラベル。
  API 値がそのまま識別子に使えるなら (`Prospect`) `Value` は書かない。空白・記号を含むなら (`Closed Won`・`Customer - Direct`) `Name` を識別子 (`ClosedWon`) にして `Value` に API 値をそのまま書く
- Enum の名前はモジュールのフィールド名と重ねない (デザインチェックの警告になる。`Industry` の項目なら `AccountIndustry` など)
- 項目のフィールドを SelectField にして、`EnumName` に Enum の名前を書く。保存されるのは API 値、画面に出るのは表示ラベル
- 値の中身は Salesforce から読み直さない (Enum の定義が正)。Salesforce で値を変えたら、メタ情報を更新して Enum の定義を直す
- `RestrictedPicklist` が true の項目は、Enum に無い値を書くと保存がエラーになる。制限なしの選択リストは、ほかのシステムが入れた Enum に無い値が行に入っていることがある
- レコードタイプごとの候補・連動選択リストの条件は再現しない (全部の有効な値が候補になる)

### ほかのオブジェクトを指す項目 (参照)

- 相手のオブジェクトのモジュールを作り、LinkField で結ぶ (`DbColumn` = 参照の項目 (`AccountId`・`Opportunity__c`)、`SearchCondition.ModuleName` = 相手のモジュール、`ValueVariable: "Id.Value"`、`DisplayTextVariable: "Name.Value"` など見せる項目)。
  一覧・詳細で相手の項目 (取引先名など) が出る (一覧に出すときは `LinkFieldNames` に `Account.Name` の形で書く)。候補から選ばせるなら SelectField でもよい
- 参照先が複数のオブジェクトの項目 (ToDo の `WhatId` など。`ReferenceTo` が 2 つ以上) は LinkField で結ばない。TextField で Id を出すだけにする
- 所有者 (`OwnerId`) などユーザーを指す項目は、`User` のモジュールを作れば LinkField で結べる (`User` をメタ情報に取り込んでおく)。新規で空のままなら、Salesforce が連携用のユーザーを入れる
- 結べるのは同じ Salesforce のデータソースのモジュール同士だけ。Salesforce のモジュールと DB のモジュールを LinkField の結合で結ばない
- LinkField・ListField で結べる項目の組は、同じ種類どうし (文字と文字・数値と数値・日付と日付・日時と日時・Id / 参照どうし)、Id / 参照と文字、数値と文字。
  それ以外の組 (日付と文字・日付と日時など) と、チェックボックス・時刻・複数選択リストの項目で結ぶ設計はエラーになる

### 親子 (子の一覧を親の詳細の中で編集する)

DB の親子と同じ作り。子のオブジェクトに親を指す参照の項目があれば、親のモジュールに子の一覧 (ListField) を置ける (取引先 → 取引先責任者・商談 → 商談品目)。

| 設定 | 書く値 |
|---|---|
| 子のモジュール | 子のオブジェクト (`DbTable`)。親を指す参照の項目は LinkField (親のモジュールへ) にする |
| 親の ListField の `SearchCondition` | `ModuleName` = 子のモジュール、`LimitCount` は付けない、`Condition` に `FieldVariableMatchCondition` (`SearchTargetVariable` = 子の LinkField の `Value`、`Variable: "Id.Value"`) |
| 親の ListField | 子を画面で足す・直す・消すなら `CanCreate` / `CanUpdate` / `CanDelete` を true。見るだけで子の詳細へ移るなら `CanNavigateToDetail: true` |

- 新規の親と子を同じ保存で作れる (親を作ったあと、親の Id が子の参照の項目に入る)
- 子の行は 1 件ずつ Salesforce に書かれる。途中で失敗したとき、そこまでに書いた行は残る (下の「保存」)
- 主従関係の子 (親を消すと子も消える) で親の参照が更新できない項目は、子の行を別の親に付け替えられない

### ファイル (レコードに付いたファイル)

メタ情報のファイルでオブジェクトの `Files` が true なら、そのオブジェクトのテーブルに列 `Files` がある (Salesforce の項目ではない。レコードに付いたファイル = Salesforce Files の一覧)。
この列には **Salesforce のファイルのフィールド** だけを結ぶ (TextField などを結ばない)。`Files` が無いオブジェクトには置かない (デザインチェックで列が無いエラーになる)。

```json
{
  "DbColumn": "Files",
  "DisplayName": "ファイル",
  "Name": "Files",
  "TypeFullName": "Codeer.LowCode.Blazor.Connectors.Salesforce.SalesforceFilesFieldDesign"
}
```

- `MaxFileSizeMB`: 1 ファイルの大きさの上限 (MB。既定 10。1 以上)。大きなファイルには向かない。
  1 回の保存で足すファイルは全部が 1 つの要求に入るので、合計で約 20 MB までが目安 (同じモジュールに ExecuteSqlField か JsonField があると、値が要求に 2 回入るので約 10 MB。それ以上はアプリ側で保存の要求の大きさの上限を上げる必要がある。Salesforce 側の上限は 1 ファイル 37.5 MB)。`MaxFileSizeMB` をこれより大きくしない
- 詳細のレイアウトに置く。ファイルの一覧 (名前・大きさ)・ダウンロード・追加・外す、ができる。足した・外したファイルは、レコードの保存で Salesforce に送られる (レコードのほかの項目の保存の後)
- 外すのはレコードとの関連付けだけ (ファイルそのものは Salesforce に残る)。外すファイルがもうそのレコードに付いていないとき (ほかの人が先に外した) は、エラーにならず飛ばされる
- ファイルの保存が途中で失敗すると保存はエラーになるが、レコードの項目とそこまでのファイルは保存されている (新規のレコードも作られている。そのまま保存し直すと二重になる)
- 表示だけにするなら、レイアウトで `IsViewOnly: true` (一覧とダウンロードだけになる)
- 一覧のレイアウトにも置ける (行ごとのファイルの名前が出る)。使わない一覧には置かない (行のファイルを読む照会が増える)
- **検索・並び・集計・LinkField / ListField の結び付けには使えない** (エラーになる)。検索のレイアウトに置かない。一覧の列にするなら `CanUserSort: false`
- レコードのコピーではファイルは写らない。レコードを削除してもファイルは Salesforce に残る
- ダウンロードは、アプリにダウンロードの口 (`api/salesforce/files/download`) が組み込まれているときだけ動く (組み込みはアプリの開発者の作業。デザインでは決められない)

### 楽観ロック

- 最終更新日時の項目 `SystemModstamp` (無ければ `LastModifiedDate`) に、`Name: "OptimisticLocking"` の OptimisticLockingField を結ぶ。**`IncrementVersion` は false のまま** (既定。版は Salesforce が進める。true にしない)
- 読んだときの最終更新日時と、保存の直前の最終更新日時が違えば保存は失敗する (別の人が先に保存した)。保存の要求にも条件 (`If-Unmodified-Since`) を付ける
- **日時は秒までなので、読んだのと同じ秒の中の別の更新は見つけられない**
- 数値の版の項目 (カスタム項目) を版にすることもできる (そのときは `IncrementVersion: true`)。ただし、確かめてから書くまでの間に入った別の更新は見つけられない (最終更新日時の版のときだけ Salesforce が見つける)
- レイアウトには置かない (DB のモジュールと同じ)

論理削除 (`LogicalDelete`) は使わない。Salesforce の削除はごみ箱へ移す削除で、削除した行は読み出しに出てこない。

### ユーザーモジュールを Salesforce のユーザーにする

「Salesforce のアカウントでログインして、その Salesforce のユーザーをそのままアプリのユーザーにしたい」と言われたらこれ (ログインそのものはアプリの外部ログインの設定で、デザインには書かない)。
Salesforce の `User` のモジュールを作り、プロジェクトの `CurrentUserModuleDesignName` にする。メタ情報に `User` が要る。

| フィールド | 書く値 |
|---|---|
| Id (IdField) | `DbColumn: "Id"` |
| 表示名 (TextField) | `DbColumn: "Name"` |
| メール (TextField) | `DbColumn: "Email"` |
| ログインアカウントの契約 (LoginAccountContractFieldDesign) | `LoginName` = メールのフィールド、`ExternalLoginName` = Id のフィールド、`DisplayName` = 表示名のフィールド。パスワード・有効フラグ・セッションの印のフィールドは選ばない |

- Salesforce のログインで突き合わせるのはユーザーの Id (18 桁)。`ExternalLoginName` にメールやユーザー名のフィールドを選ばない
- `CanCreate` / `CanUpdate` / `CanDelete` は false (ユーザーの登録・無効化は Salesforce でする)
- Salesforce でユーザーを無効にしても、すでにログインしている人はアプリのログインの有効期間 (Cookie) が切れるまで使える。止まるのは次に Salesforce のログインを通るとき。
  早く止めたいならホストの Cookie の有効期間を短くする (デザインでは決められない)
- パスワードのログインはできない (管理者も含めて Salesforce でログインする)
- DbColumnSessionStamp (セッションの失効) は置かない (ログインの仕組みはコネクターのデータソースでは行の読み出しだけに対応し、契約で選ぶと例外になる)
- ユーザーの表を DB に置いたまま Salesforce でログインさせるだけなら、この形にしない (DB のユーザーモジュールに Salesforce のユーザーの Id を入れる TextField を足し、契約の `ExternalLoginName` に選ぶ。入れる Id は 18 桁。Salesforce の画面の URL に出る 15 桁の Id では一致しない)

## 検索・並び

使えるもの: 比較 (等しい・等しくない・大小)・部分一致 (文字の項目)・空欄・候補の中のどれか (In。複数選択リストを除く)・and / or / not・日付や数値の範囲・並び・ページング・件数。
LinkField の値 (相手の Id) での検索、LinkField 越しの項目の表示・検索・並びもできる。子の一覧の項目での検索 (すべて含む・存在する/しない・否定も) もできる。

集計 (件数・重複なしの件数・合計・平均・最小・最大。軸・日付の期間の軸 (`DateGroup`)・条件・集計後の絞り込み・並び・上位の件数) もできる。
行と列の 2 つの軸のクロス集計で上位の行だけを出すとき (行の合計・総計をその行の分だけで出す) も使える。

項目の性質で使えないもの (エラーになる):

- `Filterable` が false の項目 (長いテキストエリア・暗号化テキストなど) を検索の条件に使う・検索のレイアウトに置く
- `Sortable` が false の項目 (複数選択リスト・長いテキストエリアなど) で並べる (一覧の列にするなら `CanUserSort: false`)
- 選択リストの部分一致と大小の比較 (等しい・等しくない・In だけ)
- 複数選択リストの部分一致・大小の比較・**In** (等しい・等しくない・空欄の判定だけ。値は `Gift;Express` のように `;` でつないだ文字のまま比べる。「どれかを含む」検索はできない)
- 4,000 文字を超える文字の値での検索
- 列どうしの比較・JSON の列のノード・意味検索のようなフィールド独自の検索条件

件数の上限 (`MaxRows`、既定 10000) を超えるとエラーになるもの (コネクターが相手のオブジェクトを先に読む・行を読んで処理する):

- 子の一覧の項目での検索・LinkField 越しの項目での検索のうち、Salesforce の副照会や親へのドット記法で書けない形で、相手のオブジェクトに当たるレコード
- 2,000 件より先のページ (先頭から読み直す)
- 並びのうち、2 つ目以降の並びが LinkField 越しの項目・LinkField 越しの項目の並びが 2 つ以上・親へのドット記法で書けない LinkField 越しの項目での並び (条件に合う行を全部読んで並べる)。
  先頭の 1 つだけが LinkField 越しの項目の並びはこれに当たらない (一覧の既定の並びに LinkField 越しの項目を使うなら、先頭の 1 つだけにする)
- 集計のうち Salesforce の GROUP BY で書けないもの (チェックボックス・時刻の項目の最小・最大、大文字小文字を区別しない文字の項目 (選択リストも) の最小・最大、LinkField 越しの項目の合計・平均、リンク先が無い行がありうる LinkField 越しのチェックボックスの軸など) と、グループの数が多く 1 回の応答に収まらないもの・平均や重複なしの件数で、軸の値に大文字小文字だけ違うものがあるとき・大文字小文字を区別しない文字の項目 (選択リストも) の重複なしの件数 (大文字小文字だけ違う値は 1 つと数える)

文字の比較は Salesforce に従い、大文字・小文字を区別しない (Id・参照と、大文字小文字を区別する設定の一意の項目は区別する)。並びは空欄が昇順で先・降順で後
(LinkField 越しの項目の並びでは、リンク先が無い行もリンク先の項目が空の行も空欄)。
選択リストの並びは Salesforce の設定の順。Id・参照の項目の条件には 15 桁の Id も使える (18 桁の Id と同じ行に合う)。

**文字の項目に Id を入れて LinkField・ListField で結ぶときは 18 桁の Id を入れる。** 文字の項目は大文字・小文字を区別せずに比べるので、15 桁の Id (大文字・小文字だけ違う別のレコードがありうる) はどのレコードとも結ばない。
18 桁の Id は大文字・小文字が違っていても同じレコードに結ぶ。大文字・小文字を区別しない文字の項目と、区別する設定の文字の項目 (大文字と小文字を区別する一意のテキスト) を LinkField・ListField で結ぶとエラーになる。
数値の項目と文字の項目を結ぶときは、文字の側が数の表現そのもの (`1`・`1.5`) のときだけ結ぶ (`01`・`1.0` は結ばない。整数の項目には `1.5` も結ばない)。数値の項目どうしでも、整数の項目には小数の値は結ばない。

## 保存

- **Salesforce への保存はレコード 1 件ごとに確定する。** 同じ保存の中のほかの処理が失敗しても戻らない (ロールバックしない)。
  1 回の保存で Salesforce のレコードを複数書く画面 (親と子の一覧) や、Salesforce と DB を一緒に書く画面は、途中まで保存された状態が起こりうる。
  そろっていないと困る組み合わせは、画面 (保存の単位) を分ける
- 更新は変えたフィールドだけを送る。新規で空のフィールドは送らない (Salesforce の既定値が効く)
- チェックボックスを空にはできない (空で保存すると false)
- 保存の結果が分からないエラー (通信が切れた・Salesforce の障害) のときは、同じ保存をすぐにやり直さず、Salesforce で保存されたかを確かめてもらう (コネクターは書き込みを送り直さない)
- 削除はごみ箱へ移す。無い行・削除済みの行 (Salesforce が 404 を返す行) の削除は何もしない。無い行の更新は失敗する

## フロー・Apex の実行 (ExecuteSqlField)

ExecuteSqlField の `CommandType` を `StoredProcedure` にすると、Salesforce の自動起動フロー・呼び出し可能 Apex を実行する。文 (`<モジュール名>.<フィールド名>.sql` のファイル) には処理の名前だけを書く:

- `flow/<フローの API 名>` (例 `flow/Escalate_to_Case`) / `apex/<Apex のクラス名>` (例 `apex/ns__CloseAction`)。前置きは小文字。名前は英数字と `_` だけ。ほかの形は保存がエラーになる
- 入力・入出力のパラメータがフローの入力の変数・Apex の引数になる (パラメータの名前 = 変数名。同じ名前の `DbColumn` のフィールドの値が入る)。`DbType` は見ない
- 出力・入出力のパラメータには、フローの出力の変数の同じ名前の値が戻る (無ければ空)。Apex の戻り値は「実行の結果」と方向が戻り値 (`ReturnValue`) のパラメータに戻る
- 出力の値は Salesforce が返した値のまま (文字・数・真偽)。**日時の出力は文字で返るので TextField で受ける** (DateTimeField に結ぶと、サーバーのタイムゾーンの時刻として読まれてずれる)
- 表を持たない実行用のモジュール (`DbTable` なし・`Timing: Standalone`・入力と結果のフィールドと SubmitButton) に置くと、ボタンで処理だけを動かせる
- 行の保存と一緒に動かす設定 (`Timing: Create` など) では、処理が失敗しても先に書いた行は残る (トランザクションに入らない)
- 処理は送り直さない。フロー・Apex の失敗は保存のエラーになる (利用者の画面に出る文言はアプリが決める。Salesforce のエラーの文言がそのまま出るとは限らない)
- 日時の引数は UTC で送られる。表を持たない実行用のモジュールの DateTimeField は **`SaveAsUtc: true`** にする (false だと、画面の時刻がそのまま UTC の時刻として送られてずれる)
- Apex REST (`/services/apexrest/...`) は呼べない

```json
{
  "ExecuteSqlSetting": {
    "CommandType": "StoredProcedure",
    "Parameters": [
      { "Name": "Industry", "DbType": "text" },
      { "Name": "Count", "DbType": "numeric", "DbParameterDirection": "Output" }
    ]
  },
  "Name": "RunFlow",
  "TypeFullName": "Codeer.LowCode.Blazor.Repository.Design.ExecuteSqlFieldDesign"
}
```

(文のファイル `<モジュール名>.RunFlow.sql` の中身は `flow/CountAccounts`。`Industry` / `Count` は同じ名前の `DbColumn` のフィールド)

## やってはいけないこと

- **Salesforce のデータソースで SQL を書かない** (QueryField のモジュール、`CommandType` が `Sql` の ExecuteSqlField)。SQL 文の ExecuteSqlField があるモジュールは保存がエラーになる (ストアドプロシージャはフロー・Apex の実行。上記)
- **退避つきの削除 (削除したレコードを別の表へ移す設定) を Salesforce のモジュールに付けない** (削除がエラーになる)
- **DateTimeField を `SaveAsUtc: false` のままにしない** (Salesforce の日時は UTC。画面の時刻がずれる)
- **楽観ロックの `IncrementVersion` を最終更新日時の項目で true にしない**
- **数式・自動採番・システム項目を入力できるレイアウトに置かない** (保存がエラーになる)
- **Id を手入力にしない・Id 以外の項目を Id フィールドに結ばない** (書き込みは Id でしかできない)
- **1 回の保存で Salesforce のレコードと DB のテーブルの両方がそろって保存される前提にしない** (上の「保存」)
- **Salesforce のモジュールと DB のモジュールを LinkField の結合で結ばない**

## 扱えないもの

- ファイルそのものの削除・ファイルの版の履歴・大きなファイル・以前の形式の添付 (Attachment)・住所と位置情報の複合項目・base64 の項目
- レコードタイプごとの選択リストの候補・連動選択リスト
- 外部 ID での登録・更新 (upsert)
- Apex REST の呼び出し
- 削除済み (ごみ箱) の行の読み出し・復元
- 参照先が複数のオブジェクトの項目の LinkField
- 上の「項目の性質で使えないもの」の検索・並び
