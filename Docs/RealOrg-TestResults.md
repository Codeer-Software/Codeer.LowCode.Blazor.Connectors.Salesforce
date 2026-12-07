# 実物の Salesforce での確認結果 (2026-12-07)

Developer Edition の組織 1 つ・API 68.0・連携ユーザー 1 人 (Salesforce Integration ライセンス・ロケール ja_JP・タイムゾーン Asia/Tokyo・クライアント資格情報フロー) で確かめた結果。
番号は `CLAUDE.md` の「未検証 (実物で確かめる項目)」の T1〜T9。確かめ方は 2 通り:

- **REST**: 1 つの条件を 1 要求で送って、応答を記録した (Salesforce の挙動の記録)
- **コネクター**: `SalesforceConnector` の公開の口 (メタ情報の更新・読み出し・集計・作成・更新・削除・ファイルの列・手続き) を実組織に当てた

既存の NUnit テスト (モック・SQLite) は 646 件すべて成功。

## まとめ

| 項目 | 結果 |
|---|---|
| モックの既定と違った切り替え | `NullsLastIgnoredOnParentField`・`ExponentNumbers`・`GroupByCaseSensitive` (下の各節)。コネクターはどちらの側でも同じ結果になる作りで、実物でも結果は正しかった。モックの既定は実物に合わせた |
| モックの既定と同じだった切り替え | `NegationMatchesNull`・`AntiJoinMatchesNullLeft`・`OmitNullParent`・`CountRecordsNull`・`EmptyAggregateReturnsNoRow`・`DateTimeSuffixZ`・`NotEqualMatchesMissingParent` |
| 決められなかった切り替え | `PreconditionUsesSystemModstamp` (LastModifiedDate と SystemModstamp が毎回同じ値で、見分けられなかった)・`AggregateOverflowReturnsNotDone` / `SmallBatch` (2,000 行を超える組は作っていない。Developer Edition のデータ容量 5 MB のため) |
| 制限として README に書いた点 | ja_JP の集計のグループ (ひらがな・カタカナ・半角カナ・全角英字がまとまる。下の T2) |
| モックが決めていた値で、実物が違ったもの | 無い名前のアクションは 404 ではなく 400 `MISSING_RECORD`。412 のコードは `ENTITY_FAILED_IFLASTMODIFIED_ON_UPDATE`。版の作成の Base64 の誤りは `REQUIRED_FIELD_MISSING`。複数選択の重複は残る。VersionData の Content-Type は `application/octetstream`。どれもコネクターは正しく扱えた。モックは実物に合わせた。フローの失敗の `statusCode` は中で起きたエラーのコード (モックの `flow/Fail` は公式の例の `FLOW_ELEMENT_ERROR` のまま) |

## T1 否定と空の値

- `F != 'x'`・`F NOT IN ('x','y')`・`(NOT F LIKE '%x%')` は、空の行も返す (`NegationMatchesNull` = true。モックの既定と同じ)
- `F = null` と `F = ''` は同じ結果 (どちらも空の行に合う)。`F LIKE '%%'` は空の行に合わない
- コネクターが書く形 (`(F != null AND F != 'x')` など) は、本体の約束どおり空の行を返さない (コネクター経由でも同じ)
- 長さ 0 の文字で作成・更新した値は、null として読める

## T2 照合・Id・型の誤り

**照合は連携ユーザーのロケールで変わる。** 下の表は ja_JP、その下に en_US の結果。

| 比べ方 | 大文字・小文字 | 英字の全角・半角 | ひらがな・カタカナ・半角カナ | 濁点 (合成済み・結合文字) |
|---|---|---|---|---|
| `=` / `LIKE` (通常のテキスト) | 区別しない | 区別しない | **区別する** | 区別する |
| `=` / `LIKE` (一意・大文字小文字を区別する項目) | 区別する | (未確認) | (未確認) | (未確認) |
| 一意の判定 (区別しない一意) | 区別しない | 区別しない (`ＤＵＰ` も重複) | (未確認) | (未確認) |
| GROUP BY | **区別する** | 区別しない | **区別しない** (`か`・`カ`・`ｶ` が 1 グループ) | 区別しない |
| ORDER BY | 照合順 (`a`・`A`・`Ａ`・`AB`・`ＡＢ`・`か`・`ｶ`・`カ`・`が` の順。絵文字が先頭) | | | |

- en_US (言語・タイムゾーンは同じ) では:
  - `=` / `LIKE`: 大文字・小文字は区別しない。**英字の全角・半角を区別する** (`a` に `Ａ` が合わない・`AB` に `ＡＢ` が合わない)。カナ・濁点は ja_JP と同じく区別する
  - GROUP BY: **大文字・小文字を区別しない** (`A` と `a` が 1 グループ)。英字の全角・半角、ひらがな・カタカナ・半角カナ、濁点の合成済み・結合文字は、どれも別のグループ。つまり `=` と同じ規則
  - ORDER BY: `a`・`A`・`AB`・`か`・`が`・`が`(結合文字)・`カ`・`Ａ`・`ＡＢ`・`ｶ`・絵文字 の順 (英字が先・全角英字と半角カナはかなの後・絵文字は最後)
  - 大文字小文字を区別する一意の項目の `=` は、ja_JP と同じく区別する
- `GroupByCaseSensitive` は ja_JP ではモックの既定 (false) と逆 (`a` と `A` が別のグループ)、en_US では既定と同じ (1 グループ)
- **ja_JP の集計のグループ**: Salesforce の GROUP BY は `か`・`カ`・`ｶ` を 1 つにまとめて返す (グループの値は `か` の 1 つ)。コネクターはまとめ直しはできるが、分け直しはできない。
  そのため、コネクター経由の集計でも `か` が 3 件の 1 グループになる。一方で、条件 `Text = 'か'` で絞ると 1 件しか合わない。英字の全角・半角 (`A` と `Ａ`) も同じことが起きる。
  条件で絞った件数とグループの件数が合わない。en_US ではこの食い違いは起きない (GROUP BY と `=` の規則が同じ)。
  対応: README に制限として書いた。行を読んでメモリで集計し直すと `MaxRows` を超える集計が失敗するようになり、ロケールごとの照合も再現できないため、コネクターでは直さない
- Id: 15 桁の値は、`Id =`・`IN`・参照の項目の条件のどれでも同じ行に合う。大文字・小文字を変えた 18 桁の値は、エラーにならずに 0 件。
  `GET sobjects/{表}/{Id}` に大文字・小文字を変えた Id を渡すと、400 `MALFORMED_ID`。文字の項目に入れた Id は、大文字・小文字を区別せずに合う
- 型の誤り (数の項目に文字・日付の項目に日時・日時の項目に日付・参照に Id でない文字・チェックボックスに文字) は、どれも 400 で断られる (`INVALID_FIELD`・`INVALID_QUERY_FILTER_OPERATOR`)
- 条件の数を指数表記 (`1e3`・`1E+3`) で書くと 400 `MALFORMED_QUERY`。ミリ秒付き・時差付きの日時の条件は通る
- **`ExponentNumbers` はモックの既定 (false) と逆**: 12345678901234.5 を書くと、`1.23456789012345E13` と指数表記で返る (有効桁は 15 桁)
- 日時のミリ秒は保存されない (`.123Z` で書くと `.000+0000` で読める)

## T3 複数選択リストとチェックボックス

- 保存すると、定義の順に並べ替えられる (`b;a` → `a;b`)。値の前後の空白は除かれる (`a; b` → `a;b`)。**重複は残る** (`a;a` はそのまま)。値セットに無い値は 400 `INVALID_OR_NULL_FOR_RESTRICTED_PICKLIST`
- `=` は順序と大文字・小文字を区別しない (`b;a`・`A;B` が `a;b` に合う)。`IN ('a','b')` は単一の値の行だけに合う。`LIKE` は 400 (`invalid operator on multipicklist field`)。`INCLUDES` は使える
- チェックボックス: 作成で省くと既定値 (この項目は true)。長さ 0 の文字は false。**null は作成でも更新でも 400** `INVALID_TYPE_ON_FIELD_IN_RECORD`。
  コネクターは作成で null を送らず、更新で null を false にして送るので問題ない (コネクター経由で確認済み)

## T4 親のドット記法・反結合・件数

カスタム項目の参照 (`CLBTest__c.Account__c` → 取引先) と、標準の参照 (取引先責任者の `AccountId` → 取引先) の両方で確かめ、同じ結果だった。

- 親の無い行は `"Account__r": null` で返る (`OmitNullParent` = false。モックの既定と同じ)
- 親の無い行は `Account__r.Name = null` に合う。`!= 'T4-A'`・`NOT IN ('T4-A')` にも合い、`!= null` には合わない (`NotEqualMatchesMissingParent` = false。モックの既定と同じ)
- **`NullsLastIgnoredOnParentField` はモックの既定 (true) と逆**: 親の項目の並びでも `NULLS FIRST` / `NULLS LAST` が効く。コネクター経由の降順の並び (親の無い行が最後) も正しかった
- 反結合: 右辺に空が混ざっていても、混ざっていなくても結果は同じ (空は無視される)。外の列が空の行は `NOT IN (副照会)` に合う (`AntiJoinMatchesNullLeft` = true。モックの既定と同じ)
- `SELECT COUNT()` は、半結合・反結合を含んでも数えられる
- OR の下の副照会は 400 (`only allowed at the top level`)、入れ子の副照会は 400 (`Nesting of semi join sub-selects is not supported`)
- `(NOT Id IN (副照会))` はエラーにならずに 0 件を返す (コネクターはこの形を書かず `NOT IN` を書くので、影響なし)
- 親の項目で GROUP BY すると、結果の列名は `Name` になる (別名を付けないとき)。コネクターは別名を付けるので影響なし

## T5 件数・集計

- `LIMIT 2` の照会の `totalSize` は、返した行数 (2)。`SELECT COUNT()` の `records` は `[]` (`CountRecordsNull` = false)。`SELECT COUNT() ... LIMIT 2` の `totalSize` は 2 (LIMIT で頭打ちになる)
- GROUP BY なしで合う行が無い集計は 1 行 (件数 0・ほかは null) (`EmptyAggregateReturnsNoRow` = false)。GROUP BY ありなら 0 行。全部空の列の SUM / AVG / MIN は null
- `DAY_ONLY` / `HOUR_IN_DAY` は UTC で区切る (UTC 14:30・15:30・23:30 は同じ日・14 時・15 時・23 時)。`convertTimezone()` を挟むと、連携ユーザーのタイムゾーン (Asia/Tokyo) で区切る
- 2,000 行を超える組の応答は、確かめていない

## T6 認証とメタ情報

- 設定の版 68.0 は版の一覧にある (一覧は 31.0 から)。トークンの応答のキーは `access_token`・`signature`・`scope`・`instance_url`・`id`・`token_type`・`issued_at`。`instance_url` は My Domain (`*.my.salesforce.com`)
- 誤った ClientId は 400 `invalid_client_id`、誤った秘密は 400 `invalid_client`
- 無効なトークンでの照会は 401 `INVALID_SESSION_ID`
- Client Credentials Flow を無効にすると、トークンの要求は 400 `invalid_grant` (`client credentials flow not enabled`)。コネクターは「アクセストークンが発行されなかった (invalid_grant: client credentials flow not enabled)。Url・ClientId・ClientSecret と、アプリでクライアント資格情報フローが有効かを確かめて」のエラーで止まる
- オブジェクトの一覧と describe のまとめ読み (25 件ずつ) は通った。何も指定しないときに選ばれるオブジェクトは 39 個 (権限セットを割り当てる前の数)
- 連携ユーザーにオブジェクトの権限が無いと、オブジェクトがそもそも一覧に出ない (コネクターは「Objects に書いたオブジェクトが無い」のエラーで止まる)。項目の権限が無い項目は describe に出ない (メタ情報に入らない)
- Client Credentials Flow の実行ユーザーは空にできない (保存が `INVALID_FIELD`「OAuth クライアント認証情報フローの有効な実行ユーザーを入力してください。」で拒否される)。そのため「実行ユーザー未設定」は起こらない
- 同じ接続で 15 秒おきに照会している間に、画面から連携ユーザーの OAuth セッションを 1 回取り消した。照会は 1 度も失敗せずに続いたが、取り直したのか、取り消しが使用中のトークンに効かなかったのかは分けられていない

## T7 書き込み

- 作成 201 + `id`、更新・削除 204
- 必須 400 `REQUIRED_FIELD_MISSING` (更新で null にしても同じ)・一意 400 `DUPLICATE_VALUE`・長さ 400 `STRING_TOO_LONG`・制限つき選択リスト 400 `INVALID_OR_NULL_FOR_RESTRICTED_PICKLIST`・入力規則 400 `FIELD_CUSTOM_VALIDATION_EXCEPTION`・数式への書き込み 400 `INVALID_FIELD_FOR_INSERT_UPDATE`・無い項目 400 `INVALID_FIELD`・型の誤り 400 `JSON_PARSER_ERROR`
- ごみ箱の行への更新・削除は 404 `ENTITY_IS_DELETED` (モックが決めていたコードと同じ)。ごみ箱の行の GET は 404 `NOT_FOUND`。別のオブジェクトの Id への更新は 404 `NOT_FOUND`。形の正しくない Id は 400 `MALFORMED_ID`
- `If-Unmodified-Since`: 読んだ後に更新された行は 412 `ENTITY_FAILED_IFLASTMODIFIED_ON_UPDATE`。ヘッダーの時刻 = 最終更新日時なら通る (秒で比べる)
- **削除に `If-Unmodified-Since` を付けると 500 `UNKNOWN_EXCEPTION`** (コネクターは削除にこのヘッダーを付けないので影響なし)
- 比べる列 (LastModifiedDate / SystemModstamp)・同じ秒の中の別の更新・`UNABLE_TO_LOCK_ROW`・応答を失った作成は、確かめていない
- コネクター経由: Delivery__c の全部の型 (日付・日時・時間・チェックボックス・パーセント・数・複数選択・ロングテキスト・自動採番・選択リストの既定値) の作成と読み直しが正しかった。
  楽観ロックつきの更新は、読んだ版なら更新・古い版なら false。削除済みの行の削除は例外にならず、更新は false

## T8 フロー・呼び出し可能 Apex

- 応答は `[{"actionName","errors","isSuccess","outputValues",...}]` の配列。成功は 200
- `outputValues` には、出力の変数のほかに `Flow__InterviewGuid`・`Flow__InterviewStatus` が入る
- フローの失敗は 400 + `isSuccess` false。`errors[0].statusCode` は中で起きたエラーのコード (`REQUIRED_FIELD_MISSING` など)。障害が起きると、`INVALID_FIELD` と「このフローで未対応の障害が発生しました」という文言になることがある
- 無い名前 (フロー・Apex とも) は **404 ではなく 400**、`statusCode` は `MISSING_RECORD` (`Action name not found: ...`)
- 入力の誤り: 無い変数は 400 `INVALID_INPUT`、配列を渡すと 400 `INVALID_INPUT`、Apex の必須の入力が無いと 400 `REQUIRED_FIELD_MISSING`
- アクセスの無い Apex クラスは、結果の配列ではなくエラーの封筒 `[{"message","errorCode":"INSUFFICIENT_ACCESS"}]` が 400 で返る
- Apex の戻り値は `outputValues.output`
- 「フローを実行」の権限が無いと、フローは 400 + `isSuccess` false・`statusCode` `UNKNOWN_EXCEPTION` (「実行ユーザーにフローの実行に必要なアクセス権がありません」)。呼び出し可能 Apex はこの権限が無くても実行できる。結果の配列の形なので、コネクターはほかのフローの失敗と同じく扱える
- **出力の日時の形**: 日時は `2026-12-07T07:07:01.720+0000` (ミリ秒付き・`+0000`)。**日付も `2026-12-07T00:00:00.000+0000` と日時の形**で返る (`TODO.md` の「フローの出力の日時を DateTimeField で受ける」の材料)
- 業種で絞るフロー (`CountAccounts`) は、項目の権限を付けたあとは正しく数えた。権限が無かったときは、フローが `INVALID_FIELD` で失敗した (フローは連携ユーザーの項目の権限で動く)
- コネクター経由: 成功・失敗・無い名前・アクセスの無い Apex を、どれも正しく扱えた (出力の文字・数・Apex の戻り値)

## T9 ファイル (Salesforce Files)

- `ContentDocumentLink` の describe の `LinkedEntityId.referenceTo` は 16 個 (取引先・取引先責任者・商談・商品・カスタムオブジェクトなど)
- `LinkedEntityId = 'Id'`・`IN (Id, ...)` (201 個も可)・15 桁の Id で照会でき、親のドット記法 (`ContentDocument.Title` など) も読める。
  条件なし・ほかの項目だけの条件は 400 `MALFORMED_QUERY` (`Implementation restriction: ContentDocumentLink requires a filter by a single Id on ContentDocumentId or LinkedEntityId using the equals operator or multiple Id's using the IN operator.`)
- 画面から付けたファイルは、Title に拡張子が無い (`テスト資料.txt` → Title `テスト資料`・FileExtension `txt`)。拡張子の無いファイルは FileExtension が null。
  API で付けたファイルは、送った Title のまま。コネクターの表示名 (`テスト資料.txt`・`日本語の名前.csv`・`noext`) は正しかった
- `POST sobjects/ContentVersion` (JSON の Base64・`FirstPublishLocationId`) は 201 + `id`。Base64 でない値は 400 `REQUIRED_FIELD_MISSING` (VersionData)
- `GET .../VersionData` は 200。Content-Type は `application/octetstream` (ハイフンなし)
- `DELETE sobjects/ContentDocumentLink/{Id}` は 204。関連付けだけが消え、ファイル (所有者の関連付け) は残る
- 管理者が画面から付けたファイルも、連携ユーザーから見える (共有 `V`・`AllUsers`)
- ファイルを足しても、親の LastModifiedDate / SystemModstamp は動かない (楽観ロックに影響しない)

## 商談・商談品目 (サンプル画面の前提)

- 数式 `AmountWithTax__c` (金額 × 1.1) は読める
- 商談品目は `PricebookEntryId` が要る (無いと 400 `FIELD_INTEGRITY_EXCEPTION`)。商談の `Pricebook2Id` を標準価格表にしてから作れた
- `Product2Id` で作ると、販売価格がリスト価格と違えば 400 `FIELD_INTEGRITY_EXCEPTION`
- 品目を足すと、商談の金額は品目の合計に置き換わる

## Salesforce のアカウントでのログイン (2026-12-08)

同じ Developer Edition の組織で、`SalesforceLoginProvider` のログイン (方式 1 = ユーザーの表は DB) を確かめた。Example を、データソースはモックのまま、ログインだけ実物につないで起動し、ブラウザーで利用者がログインした。

- 外部クライアントアプリケーションはログイン専用に別に作った: 認可コードフロー・PKCE 必須・Web サーバーフローの秘密必須・Client Credentials Flow はオフ・コールバック URL `https://localhost:7137/signin-salesforce`
- アプリが要求するスコープは `openid profile email` のまま通った。登録の画面で選んだのは openid と、id・profile・email・address・phone をまとめた項目
- 初回は Salesforce が「アクセスを許可しますか?」の画面を出した。要求として出たのは「ID URL サービスにアクセス」「一意のユーザー識別子にアクセス」
- 認可コードはクエリで返った (`ResponseMode = Query` で通った。form_post は試していない)
- UserInfo の `user_id` は **18 桁**で、ID トークンの `sub` の末尾は `/` + `user_id` と一致した。ユーザーの表の外部ログイン名の列に 18 桁の Id を入れた行で本人に結び付いた。
  Salesforce の画面の URL に出るユーザーの Id は 15 桁で、そのままでは一致しない (列には 18 桁の Id を入れる)
- 公開の設定 (discovery): `issuer` は My Domain の URL、`code_challenge_methods_supported` は `S256`、`end_session_endpoint` はある、`response_modes_supported` は載っていない
- アプリのログアウトでは、アプリのログイン画面に戻った (Salesforce のログアウトはしない作り。その後に Salesforce のログインが残っているかは見ていない)

## まだ確かめていないこと

- 取り消したトークンでのコネクターの取り直し (T6。上のとおり区別できていない。401 のときの取り直しは HTTP の偽物のテスト (SalesforceConnectionTest) で確かめている)
- `PreconditionUsesSystemModstamp`・同じ秒の中の更新・`UNABLE_TO_LOCK_ROW`・2,000 行を超える GROUP BY (作るのが難しい・Developer Edition の容量)
- サンプル画面 (Example) を実組織につないだ確認
- Salesforce のアカウントでのログインのうち: 方式 2 (Salesforce の `User` をアプリのユーザーにする)・クライアント資格情報フローと同じアプリに両方を持たせられるか・form_post・ログアウトの後に Salesforce のログインが残ること
