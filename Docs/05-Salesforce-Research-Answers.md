# Salesforce REST API 追加調査回答｜CLBコネクターとモック

2026-12-06 日本時間。対象は Salesforce Platform の標準・カスタム sObject、通常の同期 REST Query／Rows、組織の実行ユーザーを指定するクライアント資格情報フロー。Winter ’27 の正式版 **v68.0** を対象にした。接続時は `GET /services/data/` の返却バージョンで確認し、本番とモックに同じ版を固定する。[リリース][release]・[Versions][versions]

**証拠の読み方**　「公式資料」は製品仕様・Salesforce自身が公開した例。「推定」は資料から導いた挙動または実装の提案。「不明」は当該条件の答え・応答原文を確認できなかった箇所。認証済みDeveloper Edition（DE）への接続がなく、**今回の実測は0件**。公式サンプルのAPI版は元のままにした。資料にない要求は「確認用」または入力例として記載した。応答は出典があるものだけを実例とし、キーを省いた例は「抜粋」と明記した。付録 `05-Salesforce-Public-Examples.json` には機械で読める公開例、末尾には未確定項目を再現する対照試験を収録した。

## A　SOQLの条件

### 1　否定条件とnull

**結論［公式資料／不明］** 通常の文字項目がnullの行を、① `F != 'x'`、② `F NOT IN ('x','y')`、③ `(NOT F LIKE '%x%')` が返すかは、3ケースとも確定できなかった。半結合の副照会は問12で扱う。

**根拠**　比較表は各演算子と非null値の意味を説明するが、これら3式のnull真理値は示していない。レポートのフィルターやData 360 SQLの仕様の流用は避ける。CLBの意味が「未入力を含む」なら `(F = null OR F != 'x')`、「未入力を除く」なら `(F != null AND F != 'x')` と生成すれば、暗黙動作に依存しない。生のSOQLを解釈するモックについては末尾T1で3式を別々に判定する。[比較演算][cmp]・[null][null]

### 2　文字の等価・部分一致・集合と日本語

**結論［公式資料／不明］** 通常の文字列比較は大文字小文字を区別せず、実行ユーザーのロケールに従う。大文字小文字を区別する一意項目は例外。全半角・かな種別を常に同一視できるという保証は見つからない。

| 項目 | = ／ IN | LIKE |
|---|---|---|
| 通常テキスト | 文字列の比較規則 | 文字列のパターン。通常の大文字小文字規則 |
| メール | 文字列として扱う。ドメイン部分だけを自前で小文字化しない | 個々のメール項目での演算可否・照合はDEで確認 |
| 単一選択 | 選択肢のAPI値で照合。翻訳ラベルは別 | LIKEの仕様は文字列項目用。初版では選択リストへ生成しない |
| 大文字小文字を区別する一意テキスト | 区別する。単なるunique設定だけでは決まらない | 公式の比較規則は同じ節にあるが、この属性でのパターンと日本語の組合せは未実測 |

**根拠**　SOQL側から比較ロケールを指定できない。CLBの C# `OrdinalIgnoreCase` や一律のNFKC正規化ではトルコ語や日本語の同値関係を再現できない。T2ではASCII大小、全半角英数、全半角カナ、ひらがな／カタカナを別の対にする。[比較演算][cmp]・[項目定義][field]

### 3　主キー・参照IDの15桁／18桁

**結論［公式資料］** 通常のSalesforceレコードIDの入力は15桁（大小を区別）・18桁（大小を区別しないシステムで扱える形式）。標準RESTの通常sObjectレコードIDは18桁で返る。IDや参照値は文字列として保存する。

**根拠**　後ろ3文字は先頭15文字の大小を符号化する。15桁の値を小文字化すると別レコードを指し得る。比較・保存は正規の18桁に統一し、任意のケースに書き換えた値・不整合な末尾の受理はモックで保証しない。子に親がなければ参照はnull。外部オブジェクトのExternal IDやOIDCのsub等は「常に18桁」の対象外。通常SOQLの `Id = '…'` と `AccountId = '…'` の大小改変入力はT2で個別採取する。[IDの仕様][id]・[REST PATCHの外部オブジェクト例外][patch]

### 4　文字・ワイルドカードのエスケープ

**結論［公式資料］** 文字列は単引用符。SOQL用にエスケープし、その後にHTTPクエリ値をUTF-8でURLエンコードする。JSON本文やC#ソースのエスケープとは層が異なる。

| SOQLの入力 | 意味 |
|---|---|
| `\'`、`\"`、`\\` | 単引用符、二重引用符、バックスラッシュ |
| `\n`、`\r`、`\t`、`\f` | 改行、復帰、タブ、改ページ。英字の大文字表記も可 |
| `\b` ／ `\B` | 公式表の名称は *Bell*。JSONの backspace との同一視は避け、コードポイント厳密比較は実測対象 |
| `\uXXXX` | 4桁のUnicodeコード |
| LIKEの `\%`、`\_` | リテラルの % と _。無印の % は0文字以上、_ は1文字 |

**根拠**　確認用のSOQLは `Name LIKE '東京\_A\%%'`（先頭が「東京_A%」）。通常の日本語は直接送れる。絵文字もUTF-8文字列として送り、その項目が格納・往復できるか、LIKEの `_` が絵文字や結合文字を何文字と数えるかは不明。LIKEに外部入力を埋める際は、入力中のバックスラッシュも先に処理する。[公式エスケープ表][esc]・[QueryのURL][query]

### 5　型別リテラルと不一致のエラー

**結論［公式資料／不明］** 日付・日時・真偽・数値は引用符なし、文字は単引用符。下表の標準形に生成を限定できる。指定された型不一致3件の **v68.0 RESTのエラーコードとメッセージ全文は不明**。

| 型 | 生成する例／確認できた範囲 |
|---|---|
| date | `2026-01-02`。日時のタイムゾーンを付けない |
| datetime | `2026-01-02T03:04:05Z`、`2026-01-02T12:04:05+09:00`。負の時差も可。公式SOQL入力書式表は秒まで。小数秒の受理・丸め・無視は別々に未確定。URLの `+` は `%2B` |
| time | APIの時刻値は例 `12:34:56.789Z`。時刻だけの値にはタイムゾーン変換をしない。この裸のリテラルによる通常SOQLフィルターの受理は要実測 |
| boolean | `true`／`false` |
| 整数・小数・負数 | 例 `0`、`-12.5`。生成時は不変カルチャー、桁区切りなし。SOQL入力の指数表記は不明。応答の指数表記とは別（問29） |
| currency | 数値または複数通貨組織でのISOコード付き金額（例 `USD5000`）。コードと数値の間に空白・引用符を挟まない |

**根拠**　確認用は `Opportunity.CloseDate = 2026-01-02T00:00:00Z`、`Account.CreatedDate = 2026-01-02`、`Account.Name = Acme` を別々の `GET /query?q=…` で送る。最後は裸の識別子・数値・真偽でも解釈が異なり得る。RESTは不正なSOQLに `MALFORMED_QUERY` を説明しているが、3件すべてに同じコードと文言を割り当てる根拠はない。[日付書式][dates]・[WHEREの型][where]・[Time][time]・[通貨][curr]・[Query][query]

### 6　null、空文字、チェックボックス

**結論［公式資料］** `F = null` と `F != null` を使う。Platformの文字項目の検索では `''` とnullは同じレコードに一致する。booleanのWHEREでは **`B = null` はfalse、`B != null` はtrueに一致する**。

**根拠**　これは検索の規則で、checkboxへのJSON null書込みを許す意味ではない（問33）。通常の保存済みcheckboxは二値として読み、親が存在しない経路等で返るnullは別に扱う。[nullを使うWHERE][null]・[Platformの空文字規則][empty]

### 7　AND、OR、NOT

**結論［公式資料］** ANDとORを混ぜる場合は括弧が必要。SQLの暗黙のAND優先で解釈しない。NOTは条件式の前に置ける。

**根拠**　`NOT (A = 1 AND B = 2)` と `NOT A = 1` はそれぞれ条件の否定。混在は `(NOT A = 1) AND (B = 2 OR C = 3)` のように囲う。部分一致の否定は `(NOT Name LIKE '%x%')`。後置の `Name NOT LIKE` はこの文法から生成しない。[論理演算][logical]・[WHERE][where]

### 8　複数選択リスト

**結論［公式資料／不明］** 公式対応は `=`、`!=`、`INCLUDES`、`EXCLUDES`。通常の `IN` と `LIKE` は対応表にない。検索値は選択肢のAPI名。

**根拠**　`F INCLUDES ('a;b','c')` は「a・bの両方、またはc」。包含でのaとbは集合条件。対して `F = 'a;b'` は完全一致で、a・b以外も選択された行まで含む述語ではない。完全一致時に `'b;a'` が同一となるかは公式例だけでは不明。保存時の並び、返却文字列、等値比較をT3で別々に採取する。[複数選択の公式演算表][multi]

### 9　filterable、sortable、groupable、aggregatable

**結論［公式資料］** 4つは独立した能力。各組織・項目のdescribeを優先し、集計関数はさらに型別表で判定する。たとえば日時は集計可能でも、そのままGROUP BYできるとは限らない。

| 公開定義の例 | filterable | sortable | groupable | aggregatable |
|---|---:|---:|---:|---:|
| Account.Name／Type／LastActivityDate | ○ | ○ | ○ | ○ |
| Account.CreatedDate／AnnualRevenue | ○ | ○ | × | ○ |
| Account.IsDeleted | ○ | ○ | ○ | × |
| Account.Description（長文） | × | × | × | × |
| Account.BillingStreet（同じtextarea系列） | ○ | ○ | ○ | ○ |
| Account.BillingAddress（複合） | ○ | × | × | × |

**根拠**　表はSalesforce公開のVS Code用メタデータの値。長文・リッチテキストは集計不可。複数選択は専用WHERE演算を使え、ソート・集計は不可。classic暗号化文字列は通常のWHERE／集計対象外。Shieldの決定論的暗号化には等値検索の例外があり、暗号設定も見る。数式は戻り型・項目定義に依存し、全て可／全て不可としない。未対応WHERE、ORDER BY、GROUP BYでの個別RESTエラーコードと原文は不明。許可していない機能はCLB側の診断とSalesforce由来エラーを分ける。[公開メタデータ][minmeta]・[項目定義][field]・[集計型表][aggtypes]・[暗号化][encryption]・[ORDER BY][sort]

## B　親子の関係

### 10　親へのドット記法、親がない場合

**結論［公式資料／不明］** 子→親は1経路最大5段、1照会最大55関係。親→子の関係数は別枠20。親フィールドはSELECT・WHERE・ORDER BY、一部はGROUP BYにも使える（問21）。

**根拠**　参照項目 `AccountId` と関係名 `Account` を使い分ける。親がない子もSELECT／ORDER BYで消えず、親フィールドを `= null` とする公式Case例では対象になる。親がない場合の `Account.Name != 'x'` は不明。並びは問14の参照列例外に注意。公開例ではOpportunityLineItem.PricebookEntry.Product2がオブジェクトとしてネストする（v53.0、付録JSON）。RESTは親ありなら `Account` に親の `attributes` と選択列をネストする。親なしの期待形は `"Account":null`［推定］。v68.0でこのキーが省略されるかを含む親あり／なし一対の実測原文は不明。T4で同一要求に両方を含める。[関係数の上限][soqllim]・[外部結合][outer]・[親のnull実例][nullpdf]・[関係クエリ][rel]・[親ありの公開例][clidata]

### 11　多態の参照

**結論［公式資料］** 通常ドット記法は多態関係のNameオブジェクトが公開する共通項目（例 `What.Id`、`What.Name`）を使う。型は `WHERE What.Type = 'Account'` で絞り、型固有項目はSELECTのTYPEOFで読む。

**根拠**　確認用は `SELECT Id, TYPEOF What WHEN Account THEN Industry WHEN Opportunity THEN StageName END FROM Task`。User／Groupを取り得る所有者も、親種別は当該OwnerIdのreferenceToに従う。全OwnerIdが多態とは限らない。TYPEOFはAPI v46.0以降、対象が対応する多態関係であることが条件。入れ子、集計／GROUP BY／HAVING、半結合の内側SELECT、Bulk API、Streaming PushTopic等には制限がある。WHEREの型指定とSELECTの型分岐を独立させる。[TYPEOFと制約][typeof]・[項目定義][field]

### 12　半結合・反結合

**結論［公式資料／不明］** 主照会のWHEREに最大2個。左辺は単一のIdまたは参照。副照会は同じ対象型と比較できる直接のID／参照キーを1列返す。**左辺がnullableな参照の場合にNOT IN（副照会）がそのnull行を返すかは不明**。

| 条件 | 判定 |
|---|---|
| 主条件のOR下、NOTで結合、半結合の入れ子、HAVING内 | 不可。否定にはNOT INを使う |
| 主・副照会のFROMが同一sObject | 不可 |
| 左辺の関係パス、副照会SELECTでドットを辿る | 不可。`Account.Id` でなく直接キーを使う。型の対応が必要 |
| 副照会WHEREの関係パス | 親項目での絞込みは可。ただしWHERE内に別の半結合を重ねない |
| 副照会のCOUNT、FOR UPDATE、ORDER BY、LIMIT | 不可。副照会一致件数と2個の構文上限は別物 |
| 主照会SELECT COUNT() | COUNT()自体の規則を守ればWHEREに置ける［公式文法からの推定］。副照会のCOUNT禁止と区別 |
| 副照会側の非対応オブジェクト | ActivityHistory、Attachment、Event、Note、OpenActivity、各Tag、Task。主照会でTaskを使うこととは別 |

**根拠**　公式の親子例は `Account.Id IN (SELECT AccountId FROM Opportunity …)`。参照から親IDへの照合例と、制約節の「副照会は外部キー」という表現が併存するので、左辺と投影の型・対象を組で確認する。OR違反にはSalesforceコミュニティに `MALFORMED_QUERY: Semi join sub-selects are not allowed with the 'OR' operator` の報告があるが、v68.0の公式REST応答本文は不明。他の違反もメッセージを創作しない。T4では右側にnullがある場合・ない場合を分ける。[公式の制約と各方向の例][cmp]・[COUNT][count]・[補助情報・コミュニティ投稿][semierror]

### 13　値リストINの件数

**結論［公式資料／不明］** 一般の `IN ('a',…)` 専用の固定個数上限は公式表には見つからない。SOQL全体・各文字列・HTTPサイズまで無制限という意味ではない。

**根拠**　SOQLは既定100,000文字、WHERE内は各文字列4,000文字。特定のjunction IDには500という別上限。半結合2件、レスポンス2,000件、Apexのバインド配列も別。CLBはエンコード後のサイズで分割し、複数要求を跨ぐ並び・件数を個別要求のものと混同しない。[SOQL上限][soqllim]・[HTTP上限][apilim]

## C　並び・ページ・件数

### 14　null順、文字順、無指定の順序

**結論［公式資料］** 通常列のSOQL仕様は未指定時のnullを先頭としており、ASC・DESCで別の既定を定めていない。方向ごとのDEでの確認は未実施。ORDER BYを省くと順序を保証できない。

**根拠**　昇順／降順とNULLS FIRST／LASTは別指定。nullableな関係フィールドでは明示したNULLS LASTも効かない公式例がある。英語ロケールは大文字化した値を基準に比較、英語以外はUnicode照合表を基礎とする。picklistは設定順。日本語の実際の同順位はDEの実行ユーザーのロケールで照合する。ページ境界では同値の最終キーにIdを足す。[ORDER BY][sort]・[関係のnull][outer]

### 15　LIMIT、OFFSET、totalSize、COUNT()

**結論［公式資料／不明］** OFFSETは最大2,000。超過は `NUMBER_OUTSIDE_VALID_RANGE`。通常のLIMITは総返却行数を制御し、2,000は1応答の上限。LIMITリテラル自体の最大整数・超過時の正確なコードは不明。

**根拠**　通常照会のtotalSizeは、LIMITで制限されたそのクエリの結果件数。条件だけの総件数が必要ならLIMIT/OFFSETを除いた独立の `SELECT COUNT() FROM …` を使う。LIMIT付きCOUNT()も指定件数までしか数えない。COUNT()はSELECTリストに単独で書き、その件数はtotalSizeで読む。COUNT(Id)は問17の集計行。SOQL共通ガイドのQueryResultは `records=null` と記載する一方、Salesforce公開.NET ToolkitのREST機能テストは件数ありでもRecords.Count == 0を検査する。これはデシリアライズ後の確認。v68.0のCOUNT()生JSONは不明。**テスト用期待形［推定］** は `{"totalSize":3,"done":true,"records":[]}`（3件の例）。実例として固定する前にT5で保存する。[LIMIT][limit]・[OFFSET上限][soqllim]・[REST応答][query]・[COUNT][count]・[公式CLIの件数試験][clitest]・[.NETのREST機能テスト][nettest]

### 16　ページサイズ、続きURL、寿命

**結論［公式資料］** 通常のQueryは既定最大2,000、`Sforce-Query-Options: batchSize=200` ～ `2000`。実際は少なくなることがある。カーソルと結果は2日間、オープン数の固定上限なし。

**根拠**　先頭のdone=falseなら、返された相対nextRecordsUrlにそのままGET。最終ページはdone=true。短いページを最終と判定しない。公式v66.0例の値（識別子を省略表現に置換）は `"nextRecordsUrl":"/services/data/v66.0/query/example-500"`。古い「15分・10個」は現行の規則ではない。元の条件とLIMITを足さず、最初に確認した組織ホスト以外へトークンを転送しない。[Query Options][batchsize]・[Query More][more]・[カーソル変更][cursors]・[公開応答例][restpdf]

## D　集計

### 17　集計行・キー名・型

**結論［公式資料］** 通常のGROUP BYは1組1行。無名の集計式だけに出現順でexpr0、expr1…が付き、明示した別名はその名前で返る。COUNT()とCOUNT(Id)を同じJSONにしない。

**根拠**　公式CLIの公開入力例から2行を抜粋（元の照会は `SELECT Name, Avg(AnnualRevenue) FROM Account GROUP BY Name`、16組）。数値はJSON numberで、値が無い集計にnullがある。集計行のattributesに通常sObjectのURLを合成しない。グループ軸の値自体がnullのときはnullの組と扱う［推定］。当該軸が `null` で入るv68.0原文は不明。別名の例 `COUNT(Id) n` は出力キー `n`。[公式CLIのデータ][clidata]・[別名][alias]・[集計][agg]

~~~json
[{"attributes":{"type":"AggregateResult"},"Name":"Sample Account for Entitlements","expr0":null},{"attributes":{"type":"AggregateResult"},"Name":"Edge Communications","expr0":139000000}]
~~~

| 引数の型 | COUNT(列)・COUNT_DISTINCT | MIN／MAX | SUM／AVG |
|---|---|---|---|
| 数値（int/double/percent/currency） | 可 | 可 | 可 |
| 通常の文字、メール、電話、URL、短いtextarea、単一picklist | 可 | 可（picklistは設定順） | 不可 |
| date、datetime | 可 | 可 | 不可 |
| ID、通常の参照 | 可 | 可 | 不可 |
| boolean、time、base64、住所、複数選択、暗号化文字、長文／リッチテキスト | 不可 | 不可 | 不可 |
| 数式 | 戻り型に従う | 戻り型に従う | 戻り型に従う |

COUNT()は引数なしで条件に一致した行数、COUNT(Id)は非nullのID数、COUNT(列)は非nullの個数、COUNT_DISTINCTは非nullの異なる値の数。通貨集計の単位は組織のシステム通貨が既定。[関数×型の公式表][aggtypes]・[COUNT][count]

### 18　対象行ゼロの集計

**結論［公式資料／推定］** COUNT()の件数は0。GROUP BYありはグループ0個。GROUP BYなしのCOUNT(列)、SUM／AVG等は、対象行がなくても返す集計行とその値を、COUNT()の件数専用応答と区別する。

| 照会 | 読み取る値 | 証拠 |
|---|---|---|
| COUNT()のみ | totalSize = 0 | 公式の件数定義 |
| GROUP BYなし、COUNT(Id)、COUNT_DISTINCT(F)、SUM(N)、AVG(N)、MIN(N)、MAX(N) | 1集計行。順に0、0、null、null、null、nullを期待 | 推定。v68.0で空集合の1応答を採れていない |
| GROUP BYあり | totalSize = 0、recordsが空を期待 | グループ意味論からの推定 |

**根拠**　「一致する行が0」と「行は存在するが被集計列が全部null」は別の試験。公式CLI例は後者のAVG=nullを示す。T5でゼロ件と全nullの両方を採取する。[COUNT][count]・[集計関数][agg]・[公式CLIサンプル][clidata]

### 19　2,000組、HAVING、集計の並び

**結論［公式資料］** RESTのGROUP BY結果はquery locatorで続きを取得できない。1バッチを超える集計に通常の一覧ページングは使えない。2,000超の全組を返した扱いにしない。

**根拠**　公開文言は `Aggregate query does not support queryMore(), use LIMIT to restrict the results to a single batch`。REST利用者の報告は `EXCEEDED_ID_LIMIT`。公式に確認したのは続き取得の禁止とエラーの文言で、v68.0のRESTのステータス・JSON原文は不明。1応答は複雑さで2,000より小さい場合もあり、2,000行の成功を保証しない。[GROUP BY制限][group]・[公式エラー例][agerr]・[補助情報・REST報告][agreport]

| 句 | 生成と制約 |
|---|---|
| HAVING | `HAVING COUNT(Id) > 1` 可。集約後の絞り込み。半結合不可 |
| ORDER BY | `ORDER BY COUNT(Id) DESC` など集計式またはグループキーを使用 |
| HAVING／ORDER BYでSELECT別名 | 公式の別名節が保証するのは結果の識別。出力別名を使える前提にせず元の式で生成する。各句での拒否コードは不明 |
| LIMIT／OFFSET | 引数は非負の整数。集計関数・結果別名を引数にしない。GROUP BY＋LIMITは可。非グループ集計にLIMITを付けない（単独COUNT()の例外は問15）。OFFSETも通常上限2,000。集計のOFFSET境界は要実測 |

[HAVING公式例][having]・[別名][alias]・[LIMIT][limit]

### 20　日時のグループ化、暦関数とタイムゾーン

**結論［公式資料］** 例えばAccount.CreatedDateはgroupable=false。日付粒度が欲しければ `DAY_ONLY(CreatedDate)` 等をSELECTとGROUP BYに用いる。UTCのままか実行ユーザーの暦日に寄せるかをCLBで決める。

| 関数 | 戻り値・引数 |
|---|---|
| DAY_ONLY | Date。datetimeのみ。dateはそのままグループ化可能な列を使う |
| HOUR_IN_DAY | 整数0〜23。datetimeのみ |
| CALENDAR_YEAR／CALENDAR_QUARTER／CALENDAR_MONTH | 整数（年／1〜4／1〜12）。date・datetime |
| WEEK_IN_YEAR | 整数。1月1〜7日を第1週とするSalesforceの定義。ISO週番号を代用しない |
| FISCAL_YEAR／FISCAL_QUARTER／FISCAL_MONTH | 整数。組織の会計年度基準。カスタム会計年度有効時はこれら3関数は非対応 |

**根拠**　datetimeはUTC。 `DAY_ONLY(convertTimezone(CreatedDate))` は組織の実行ユーザーのタイムゾーンで日を区切る。クライアント資格情報フローではCLB画面利用者でなく連携ユーザーの設定となる。date自体に時差を当てない。UTC日付と日本の日付で結果が分かれる例はT5。[日付関数][datefn]・[convertTimezone][tz]・[標準項目の公開値][minmeta]

### 21　親フィールドのGROUP BY、非対応句

**結論［公式資料／推定］** 通常の子→単一親のgroupableな項目は親パスを使う候補（例 `SELECT Account.Name, COUNT(Id) FROM Contact GROUP BY Account.Name`）。すべての関係や集計外のSELECT項目を許す実装にはできない。

**根拠**　非集計の投影はGROUP BYキーまたは対応する日付関数に整合させる。親→複数子の関係式・子サブクエリと単一親へのパスを区別する。公式ガイドはGROUP BY時のchild relationship expression（__r）を制限している。任意のカスタム親パス・多態パスを一律に許可せず、関係の方向と最終列を確認して受入試験へ。TYPEOF併用不可、COUNT()はGROUP BYに使えずCOUNT(Id)を使う。バイナリ・長文等の機能別制限は問9・17。[GROUP BY注意事項][group]・[関係][rel]・[TYPEOF][typeof]・[COUNT][count]

## E　認証と接続

### 22　クライアント資格情報フロー

**結論［公式資料］** My Domainを認証起点にし、実データ呼出しには成功応答のinstance_urlを使う。両者が常に同一ホストという保証はない。トークン例にはexpires_inもrefresh_tokenもない。

~~~http
POST /services/oauth2/token
Content-Type: application/x-www-form-urlencoded

grant_type=client_credentials&client_id=example&client_secret=example
~~~

**根拠**　上記は送信形。公式成功例は下記（資格情報は公式側のマスク、ホスト・識別子は置換）。スコープはアプリで付与し、このPOSTにscopeを追加しない。External Client Appでフローを有効にし、実行ユーザーを割り当てる。SandboxはそのSandboxのMy Domainを使う。Hyperforceを含めホスト同一性を判定条件にしない。公開のエラー表は誤ったIDがinvalid_client_id、誤った秘密がinvalid_client。フロー無効・Run As未指定・ポリシー拒否を区別した **v68.0環境のHTTPステータス・error_description原文は不明**。OAuthエラーは通常のRowsの配列とは別の形で処理する。[公式の要求・応答][cc]・[OAuthエラー表][oautherr]

~~~json
{"access_token":"*******************","instance_url":"https://example.salesforce.com","id":"https://login.salesforce.com/id/example/example","token_type":"Bearer","scope":"id api","issued_at":"1657741493799","signature":"c2lnbmF0dXJl"}
~~~

### 23　トークンの寿命、失効、事前照会

**結論［公式資料］** 通常の不透明トークンの寿命をissued_atから固定計算しない。組織・アプリのセッションポリシー、無効化／取消等に依存する。JWTベースのアクセストークンを選んだ構成では別途expを見る。

**根拠**　無効セッションの代表はHTTP 401。Salesforce Help掲載のエラー項目抜粋は `{"errorCode":"INVALID_SESSION_ID","message":"Session expired or invalid"}`。有効性は `POST /services/oauth2/introspect` にトークンと認証情報を渡し確認できるが、照会後の取消まで予知できない。401＋該当コードで共有キャッシュを無効化し新トークンを1回取り直す。ログに秘密を残さない。作成の応答途絶の扱いは問35。[セッション設定][session]・[introspection][intro]・[実際のエラー項目][sessionerr]・[HTTP][status]

### 24　API割当、同時要求、再試行

**結論［公式資料］** Platform RESTの日次割当超過は403／REQUEST_LIMIT_EXCEEDED。同時実行は20秒以上かかる要求がDE／Trialは5、本番／Sandboxは25。短時間要求にこの個数制限を当てない。

**根拠**　DEの日次表は15,000／24時間、他Editionはライセンス等で異なる。長時間同時枠の超過もREQUEST_LIMIT_EXCEEDED。必ず次の午前0時に復旧する仕組みではない。API使用量ヘッダー `Sforce-Limit-Info` と `GET /limits` を参照する。一時過負荷・保守は503、内部エラーは500。各経路の本文とRetry-Afterの常在は不明。あれば尊重し、なければ読取りのみジッター付きの有限バックオフ。割当枯渇時に即再送を繰り返さず、POSTの通信断は照合へ。UI APIのレート制限は別途503の場合がある。[API割当][apilim]・[RESTステータス][status]・[UI API制限][uiauth]

### 25　URI長、SOQL長、本文で送る方法

**結論［公式資料］** URI＋ヘッダー合計16,384バイト。超過は431、URI自体の超過は414になり得る。SOQL既定100,000文字、WHEREの4,000は**各文字列**に対する制限。

**根拠**　URLエンコード前の日本語文字数やSOQL長だけではHTTP上限を判定できない。複雑な式は展開でQUERY_TOO_COMPLICATEDになる。同期 `/query` はGET。長い要求は `POST /composite` のJSON内にGETの相対URLを置く方法（子要求固有の制約は残る）、または `POST /jobs/query` のJSONにSOQLを置くBulk API 2.0（非同期、CSV、構文制限あり）を使い分ける。Queryに無条件でPOSTする実装は避ける。[HTTP上限][apilim]・[文長][soqllim]・[Composite][comp]・[Bulk query][bulk]

~~~json
{"compositeRequest":[{"method":"GET","url":"/services/data/v68.0/query?q=SELECT%20Id%20FROM%20Account","referenceId":"q1"}]}
~~~

上は確認用の要求。Bulk用の要求は `{"operation":"query","query":"SELECT Id FROM Account","contentType":"CSV"}`。

## F　メタ情報

### 26　Describe Globalと業務オブジェクトの絞込み

**結論［公式資料／推定］** `GET /services/data/v68.0/sobjects/` は実行ユーザーから見える候補の列挙に使える。「業務」を表す単独のフラグはなく、queryable／layoutable／searchableのANDでは業務テーブルを取りこぼす。DEでの総数・絞込後の実測値は不明。

**根拠**　公式v66.0のsobjects配列からAccountの1要素を抜粋した（公開されている全キーは付録JSON）。`{"name":"Account","keyPrefix":"001","custom":false,"queryable":true,"layoutable":true,"searchable":true,"createable":true,"updateable":true}`。応答ルートのmaxBatchSizeをQueryのページサイズに転用しない。[Describe Global][global]・[公式の実例][globalex]

**CLBの判定案**　① queryableかつ非deprecatedAndHiddenを候補にする。② customSettingと、取得できればassociateEntityType／associateParentEntityを見て付随オブジェクトを「通常は非表示」にする。③ 標準のShare・Feed・History・ChangeEvent・Tag、カスタムの__Share／__Feed／__History／__ChangeEventは補助判定。名前の途中に“History”がある自作台帳まで除外しない。④ 既定候補＋管理者の明示選択／追加を保存する。書込可否はcreateable／updateable等で別判定。件数の目安は根拠のある数を出せない。検証時は組織Edition・機能・パッケージ・実行ユーザーと、①〜③各段階の個数を併記する。[オブジェクト定義][field]

### 27　個別describeの項目例、桁数・関係名

**結論［公式資料］** `GET /sobjects/{Object}/describe` のfields要素を使う。画面ラベル、API名、型、書込権限、参照先・関係名は別々に保持する。付録JSONに、公式ツールが配布している項目別のメタデータを収録した。

| 指定の型 | 公開例または識別方法 | 注意点 |
|---|---|---|
| 文字 | Account.Name、type=string | nameFieldで表示名項目を識別。主キーはId |
| 数値 | Account.NumberOfEmployees（int）、Account.BillingLatitude（double） | digitsとprecisionを混同しない |
| 通貨 | Account.AnnualRevenue、type=currency | scaleと通貨コードは別 |
| 選択リスト | Account.Type、type=picklist、picklistValues | value・label・activeを分ける |
| 参照 | Account.OwnerId、type=reference、relationshipName=Owner、referenceTo=["User"] | Case.OwnerId等では参照先が複数になり得る |
| 数式 | calculated=true、calculatedFormulaと戻り型。参照候補はOpportunity.ExpectedRevenue（標準の算出値） | 添付の標準定義はtype=currency。カスタム数式のcalculatedFormula付きv68.0生応答は不明 |
| 自動採番 | Case.CaseNumber。表示上は文字列 | RESTではautoNumberを確認。添付の簡略定義はtype=string。生応答のautoNumberを簡略定義から補完しない |
| 複数選択 | type=multipicklist、picklistValues | 公式SOQL例のMSP1__c。今回の公開サンプルにこの項目の完全なREST describeはなく不明 |
| 長文 | Account.Description。通常の短いtextareaと同じtype=textarea | length・extraTypeInfo・htmlFormatted・各能力を併用。長文とリッチを混同しない |

**根拠**　通常のAccount describeの公式v66.0例ではfields内の1項目が `{"length":18,"name":"Id","type":"id","defaultValue":{"value":null},"updateable":false,"label":"Account ID"}`（掲載キーの抜粋）。lengthは文字、byteLengthはバイト。型別に意味があり、REST実値を保持する。precisionは小数点を除いた総桁、scaleは小数点以下の桁、digitsは整数型の最大桁数。relationshipNameはSOQL経路、referenceToは可能な型の配列、compoundFieldNameは構成要素が属する複合項目名（例 BillingCity→BillingAddress）。公開された通常REST例と、Salesforce VS Code拡張の**簡略定義**は出所が違う。後者は完全なREST応答ではないため、省略キーをfalseとして復元しない。[sObject Describe][describe]・[Accountの応答例][objectex]・[フィールド属性辞書][field]・[公開のメタデータ][minmeta]・[複数選択の例][multi]

### 28　composite/batchでdescribeをまとめる

**結論［公式資料］** 可。最大25サブリクエスト。**API消費はサブリクエスト単位**。先に成功した処理は後の失敗でロールバックされない。

**根拠**　確認用要求を下に示す。結果は `hasErrors` と順序を保った `results[].statusCode/result`。既定haltOnError=falseで後続も処理。公式の失敗例は「Account describe成功→存在しないリソースで404→haltOnError=trueのためContact describeは未実行で412」。エラー文言は `Batch processing halted`。この3件を組み合わせたv68.0本文全文は不明。成功したbatchの公開JSONは付録に収録した。外側のHTTP成功を各describe成功とみなさない。リクエスト自体の構文エラーは全体400になり得る。[Batch][batch]・[失敗した実例][batcherr]・[応答定義][batchresponse]

~~~json
{"haltOnError":false,"batchRequests":[{"method":"GET","url":"v68.0/sobjects/Account/describe"},{"method":"GET","url":"v68.0/sobjects/Contact/describe"}]}
~~~

### 29　読取り値のJSON表現

**結論［公式資料］** 時刻・日付・IDは文字列、通常の数値はJSON number、真偽はJSON boolean。数値の文字列表現の末尾ゼロや桁数を固定しない。選んだ項目のnullと未選択の項目を区別する。

| 型 | 応答の扱い |
|---|---|
| datetime | UTC／オフセット付きISO系文字列。公開REST応答には `2011-12-16T17:43:01.000+0000` がある。ISOオフセットとZも入力パーサーで扱う。すべての経路で同じ末尾とはしない |
| date | `"2026-01-02"` のような暦日。UTC変換をしない |
| time | `"03:04:05.000Z"` 型。Time項目のZはタイムゾーン変換を指示しない |
| currency／percent／double | 例 `12.5`。固定2桁の文字列ではない。Salesforceは大きい数の指数表記を公式に説明。decimal向けには可能な限りJSONの数値字句から解析 |
| int／boolean | 例 `12`、`true`。文字列からの暗黙変換を必須にしない |
| multipicklist | 複数値はセミコロン連結の文字列。UI APIの選択肢配列とは別 |
| 住所 | BillingAddress等の選択ではstreet、city、state、postalCode、country等のメンバーを持つオブジェクト。構成列BillingCityだけを選ぶ場合はスカラー |
| null | 通常のQueryで選択したnull値をJSONのnullとして扱える。未投影の列は存在しない。集計・TYPEOF・アクセス不可や関係欠落も一律に「値を消す」と解釈しない |

**根拠**　表の日付・金額は値形式の説明。一次例は公式CLIの集計値／null（問17）、公式RESTのレコード例、SalesforceのTime仕様。公式Named QueryのAccount例はNumberOfEmployees=500、BillingAddress.city="Dallas"、latitude=null等を返す（v64.0、付録JSON）。同じ全キーが常に出るわけではない。対象9型を同時に投影したv68.0の生応答は不明。[REST照会例][restpdf]・[フィールド定義][field]・[Time][time]・[数値の指数表記][scientific]・[住所の公式例][address]・[集計例][clidata]

## G　書き込み

### 30　作成・更新・削除の成功応答

**結論［公式資料］** 通常の単件Rowsでは作成201＋結果JSON、既知Idの更新204＋空本文、削除204＋空本文。外部ID upsertは別（問35）。

| 操作 | 要求 | 成功応答 |
|---|---|---|
| 作成 | `POST /sobjects/Account`、Content-Type: application/json、本文にName | 201 Created。公式例（ID置換）は下記 |
| 更新 | `PATCH /sobjects/Account/{id}`、Content-Type: application/json、変更列のみ | 204 No Content。JSON `{}` や `null` を返さない |
| 削除 | `DELETE /sobjects/Account/{id}`、本文なし | 204 No Content。通常のSalesforce削除のごみ箱挙動は対象オブジェクトによる |

~~~json
{"id":"example","errors":[],"success":true}
~~~

**根拠**　公式の作成要求例は `{"Name":"Express Logistics and Transport"}`。公式Compositeの作成サブ応答にあるヘッダー例は `Location: /services/data/v66.0/sobjects/Account/example`（ID置換）。これを全更新／削除で必須としない。204は本文パーサーを通さない。公式のbatch内ではこの204が `{"statusCode":204,"result":null}` とラップされる（単件Rowsの本文は0バイト）。プロキシ由来を含む全レスポンスヘッダー一式のDE実測値は不明。[作成][create]・[本文の公式例][createex]・[Locationの掲載例][loc]・[更新][patch]・[削除][delete]・[HTTP][status]

### 31　失敗時のHTTP、errorCode、message、fields

**結論［公式資料／不明］** 通常のRowsのJSONエラーは配列。message・errorCodeを読み、fieldsを任意として保持する。DMLのエラー辞書と個々のHTTP要求のステータスは別の契約。下の「候補」はv68.0の採取済みfixtureではない。

| 再現する条件 | コード／HTTPの確認範囲 |
|---|---|
| 必須項目不足 | REQUIRED_FIELD_MISSING。入力不正の400系。どの項目が必須かはdescribe＋組織設定に従う |
| 入力規則 | FIELD_CUSTOM_VALIDATION_EXCEPTION。messageは管理者が定義。fieldsは項目エラーかレコードエラーかで異なり得る |
| 一意制約／重複ルール | 一意はDUPLICATE_VALUE、ルールはDUPLICATES_DETECTED。後者の追加構造を捨てない |
| 長さ超過 | STRING_TOO_LONG。項目名・値・長さを含む文言は項目・設定依存 |
| 制限つき選択肢 | INVALID_OR_NULL_FOR_RESTRICTED_PICKLIST。無効なAPI値・利用不可値等。対象レコードタイプも記録 |
| 数式・書けないシステム列 | 通常の候補はINVALID_FIELD_FOR_INSERT_UPDATE。作成時にIdを本文に含める公式の別例はINVALID_FIELD |
| 型不一致 | JSONの型・変換失敗はJSON_PARSER_ERRORまたは型に応じたDMLエラー。Id形式不正の公式例はMALFORMED_ID。同一コードにはまとめない |
| 存在しない参照／異種ID | INVALID_CROSS_REFERENCE_KEY、FIELD_INTEGRITY_EXCEPTION、MALFORMED_ID等。存在、型、共有権限を別々に変えて採取 |
| 存在しない正しい形式のIdへPATCH／DELETE | Rowsは404／NOT_FOUNDが候補。削除後に再DELETEする場合はごみ箱の条件を分け、同一応答と決めない |
| 削除済みId | ENTITY_IS_DELETEDの公開例あり。操作・可視性によりNOT_FOUND等との区別が必要 |
| 権限不足 | 403または存在を隠す404。オブジェクト権限、共有、FLS、書込権限によってエラーが異なる。INSUFFICIENT_ACCESS_OR_READONLY等 |
| 行ロック | UNABLE_TO_LOCK_ROW。公式の文言に `unable to obtain exclusive access`。単件RowsでのHTTP値・fieldsは不明 |

**根拠**　次はREST公式例のエラー3種。1番目は作成本文のId指定。2番目は形式の誤ったID（ID部分だけ置換）。3番目は見つからないリソース。一部のHTTPエラーにはfieldsがない。上表の各組合せのHTTP＋JSON全原文を確認したものではない。[RESTステータスと実例][status]・[REST公式作成エラー][createex]・[エラー辞書][errors]・[ロック][lock]・[削除済み][deletederr]・[選択値][pickerr]・[長さ超過][sizeerr]

~~~json
[{"message":"The Id field should not be specified in the sobject data.","errorCode":"INVALID_FIELD"}]
~~~

~~~json
[{"fields":["Id"],"message":"Account ID: id value of incorrect type: example","errorCode":"MALFORMED_ID"}]
~~~

~~~json
[{"message":"The requested resource does not exist","errorCode":"NOT_FOUND"}]
~~~

### 32　楽観的同時実行制御

**結論［公式資料］** RowsのPATCHはIf-Unmodified-Sinceをサポートし、古い条件なら412 Precondition Failed。**通常のsObject RowsのETag／If-MatchはAccountだけ**。全オブジェクトで使えるrevision列の代用品にはならない。

**根拠**　HTTP日時ヘッダーは秒まで（確認用 `If-Unmodified-Since: Sun, 06 Dec 2026 00:00:00 GMT`）。公式はレコードの最終変更日時と説明し、全オブジェクトでLastModifiedDate／SystemModstampのいずれを厳密に比較するか、サブ秒の丸め方、同秒内の競合が常に検出されるか、412の固定本文は不明。一般Rowsと外部オブジェクト固有の実装も区別。読込時の実値を保持し、更新直前の再取得時刻で上書きしない。DELETEについては条件ヘッダー総論に非対応とある一方、個別DELETEリファレンスはIf-Match等を列挙しており、資料同士が一致しない。DEで実際に古い条件が拒否されるかは不明。競合保証が必要な物理削除をPATCHと同様に表示しない。[PATCHのヘッダー][patch]・[条件ヘッダーと対象操作][cond]・[DELETE個別仕様][delete]・[412][status]

### 33　null書込み、空文字、作成既定値、boolean

**結論［公式資料／不明］** nullableな列をPATCHで消すときは `{"Phone":null}`、変更しない列は省略する。作成で既定を使いたい列は省略する。省略・null・空文字を同じ入力操作にしない。

**根拠**　更新可否はnillable、updateable、入力規則等に従う。文字検索で空文字とnullが同じであることは公式だが、REST書込の `""` が文字・選択・数値・日付の全型で同じ結果になる根拠はない。標準Case.StatusのようにdefaultedOnCreateとnillableの組でnullを許す公式例がある。すべての既定値に適用せず、POST省略／null／空文字→GETを比較する。checkboxには原則true/falseを送り、明示null時の結果・エラーを新規／更新別に確かめる。WHEREの `B = null` と切り離す。[PATCH][patch]・[標準項目の既定値][defaults]・[フィールド属性][field]・[空文字][empty]

### 34　自動化とRESTヘッダー

**結論［公式資料］** レコード保存は対象組織の自動化を通る。標準Rowsに、トリガー・レコードトリガーフロー・入力規則をまとめて停止するヘッダーはない。以下がこの要件に直接関係する。

| ヘッダー | 対象と既定 |
|---|---|
| Sforce-Auto-Assign | Accounts／Cases／Leadsの対象処理。省略はTRUE（アクティブなルール）。FALSEで適用抑止、有効なAssignmentRule IDでルール指定。対象sObjectで利用できるルールに従う |
| Sforce-Duplicate-Rule-Header | allowSave、includeRecordDetails、runAsCurrentUserがあり全て既定false。allowSaveはアラートを許容する設定で、ブロック型ルールや一意制約の一律無効化ではない |
| トリガー、フロー、入力規則 | 専用REST停止ヘッダーなし。組織自身がカスタム権限等による条件を設計している場合はその組織のルールに従う |

**根拠**　重複ルールの応答詳細と業務データの作成可否を別の設定として扱う。登録後に自動化が書き換えた列を表示する場合は再GETする。[自動割当][assign]・[重複ルール][dupe]・[標準ヘッダー一覧][headers]・[自動化の実行順][auto]

### 35　作成応答の喪失・照合と冪等性

**結論［公式資料／推定］** 通常のRows POSTに任意のIdempotency-Keyを付けて重複作成を防ぐ契約は見当たらない。送信前に操作IDを発行し、Salesforceの**一意**な外部ID列に保存し、当該キーで照合する。

**根拠**　`GET /sobjects/Account/ClbKey__c/{key}` で照合、`PATCH` の同じURLでupsert可能。一意でない外部IDが複数一致すれば300。v46以降の外部ID upsertは作成201／更新200。送信結果不明の直後は再照会し、存在＋意図した値を確認できれば完了。存在しなければ処理中も考慮して限定再照会する。作成専用なら同じ一意キーでの重複を照合して回収し、既存データを上書きするupsertに勝手に変えない。外部IDがなければ結果不明を残す。同一キーへのPATCHは二重レコードを防げても、更新トリガーの副作用まで冪等とは限らない。[外部ID upsert・応答例][upsert]

## H　後続機能

### 36　SalesforceをOpenID ConnectのIdPにする

**結論［公式資料］** 可能。discoveryは `https://<MyDomain>.my.salesforce.com/.well-known/openid-configuration`。CLB利用者本人のログインにはブラウザー経由の認可コードフローを使う。

**根拠**　外部クライアントアプリでOAuth、Callback URL、openidと必要なユーザー情報スコープ・ポリシーを設定。discoveryのissuer、authorization_endpoint、token_endpoint、userinfo_endpoint、jwks_uriを使い、署名・iss・aud・期限・nonce、要求のstateを検証する。公開UserInfoにはsubのほかorganization_id、user_id、preferred_username、email等がある。CLBのログインキーは `(iss, sub)`。必要に応じて明示のorg/user IDも保存し、メールや変更可能なusernameは表示・照合用とする。subのURLを単純にメールや生の15／18桁IDとみなさない。同一アプリに両フローの設定を持たせる構成は可能と判断［推定］。無人処理のRun Asと対話ユーザーの認可・資格情報ローテーションが違うため、CLBの設定は独立にする。[Discovery][discovery]・[UserInfo][userinfo]・[Web Server Flow][webflow]・[Client Credentials][cc]

### 37　Salesforce Filesの付与・一覧・ダウンロード・解除

**結論［公式資料］** ファイル本体の版はContentVersion、ファイルの識別はContentDocument、業務レコードへの関連付けはContentDocumentLink。あるレコードから外すだけなら対象のリンクを削除する。

| 操作 | 要求の形（確認用） |
|---|---|
| 初回作成して関連付け | `POST /sobjects/ContentVersion`。JSONなら `{"Title":"note","PathOnClient":"note.txt","VersionData":"YWJj","FirstPublishLocationId":"<recordId>"}`。成功時のidはバージョンID |
| 既存文書を別レコードに付与 | `POST /sobjects/ContentDocumentLink` にContentDocumentId、LinkedEntityId、ShareType（例V）。対象と権限によりVisibilityを指定 |
| 同じファイルの新版 | ContentVersionをPOSTし既存ContentDocumentIdを指定。新しいContentDocumentを作成しない |
| レコードの添付一覧 | `SELECT Id,ContentDocumentId,ContentDocument.Title,ContentDocument.LatestPublishedVersionId FROM ContentDocumentLink WHERE LinkedEntityId = '<recordId>'` |
| ダウンロード | `GET /sobjects/ContentVersion/{versionId}/VersionData`。バイナリとしてストリームで読み、JSONに変換しない |
| 外す | `DELETE /sobjects/ContentDocumentLink/{linkId}`。権限、暗黙リンク・共有種別の制限を確認。ファイルそのものの全体削除とは区別 |

**根拠**　Rows系multipartのContentVersionは最大2 GB、ほかの対応標準オブジェクトは最大500 MB。Collectionsの1要求合計500 MB。非multipartはテキスト50 MB、公式表現でbase64データ37.5 MBの制約があるため、大きいものはmultipartを使う。通常のAttachmentはParentId＋Bodyの旧方式でバージョン・複数リンクのモデルを持たない。旧「Notes & Attachments」既定25 MBと、REST転送経路の上限を混同しない。適用される小さい方の制限を確認する。[ContentVersion][cv]・[Blob送信上限][blob]・[添付の上限][attachlegacy]

### 38　Flow、Invocable Apex、Apex REST

**結論［公式資料］** FlowとInvocable Apexには `/services/data/v68.0/actions/custom/…` があり、要求のinputs配列・結果ごとのisSuccessを扱う。Apex RESTは `/services/apexrest/…` 配下で本文・ステータスを実装クラスが定める。

| 種類 | 要求・応答の根拠 |
|---|---|
| 自動起動Flow | `POST /actions/custom/flow/{API名}`。アクティブな画面なしフロー、外部入力・出力を公開。公式v65.0の要求は `{"inputs":[{"CommentCount":6,"FeedItemId":"example"}]}`（ID置換）。公式Escalate_to_Case例は成功要素で `"isSuccess":true`、outputValuesにCaseId・Status等。失敗要素のerrors[0]実例は下記。配列全体のHTTPだけで成功扱いしない |
| 呼出し可能Apex | `POST /actions/custom/apex/ActionTestWithSObject`。@InvocableMethodの**クラス名**を使う。公式例のobjects引数はAccount。要求形は `{"inputs":[{"objects":{"attributes":{"type":"Account"},"Id":"<accountId>"}}]}`（確認用）。公開Apexは対象の従業員数を増やしIDリストを返す。外側はアクション結果。クラス権限、入力エラー、当該クラスのoutputValuesのキー名・HTTP失敗時の全原文は未確認 |
| Apex REST | 公式Apex Recipes例は `POST /services/apexrest/integration-service/` にContact配列（確認用 `[{"LastName":"Example"}]`）。この実装では成功200／文字列 `Successful Insert`、作成権限がない分岐は500／文字列 `User does not have permission to create Contacts`。パース失敗は400。これはサンプルクラス固有の契約 |

**根拠**　Flowの成功例ではoutputValues内のCaseIdが設定され、StatusはEscalated。付録JSONに公式要求・成功要素・エラー要素を併載した。以下は公式エラー要素の原文。アクション結果のerrorsにはstatusCode、通常RowsのエラーにはerrorCodeが現れる。v68の自組織では `GET /actions/custom/flow/{name}` やApexのdescribeで入力型・出力を取得して対応付ける。[FlowのREST成功・失敗例][flow]・[Invocable Apex][apexaction]・[入力とコード][actionpdf]・[Apex REST公開実装][recipes]

~~~json
{"statusCode":"FLOW_ELEMENT_ERROR","message":"An error occurred at element MyDecision (Decision).","fields":[]}
~~~

### 39　レコードタイプ別・連動選択リスト

**結論［公式資料／推定］** `GET /services/data/v68.0/ui-api/object-info/{objectApiName}/picklist-values/{recordTypeId}/{fieldApiName}`。最後のfield指定を外すとレコードタイプ全部の候補。describeのpicklistValuesだけでレコードタイプ・連動条件を再現しない。

**根拠**　UI APIの応答はcontrollerValues（親のAPI値→整数index）、values[].value／label／validFor等。子のvalidForは許すindexの配列。公式例ではItalyのindexは5、Romeは5で有効。FLSで制御側が見えない場合、controllerValuesが空でも「非連動」と断定できない。付録JSONにSalesforce公開のv45.0 Type応答を収録。下は先頭候補そのまま。[エンドポイント][pickui]・[連動とFLS][dependent]・[公開fixture][pickfixture]

~~~json
{"attributes":null,"label":"Prospect","validFor":[],"value":"Prospect"}
~~~

UI APIの公式仕様はOAuth 2.0認証、クライアント資格情報フローは実行ユーザーとしてAPIを呼ぶ。**同じ資格情報で呼べる見込み［推定］**。条件はAPIスコープ、実行ユーザーの権限、UI API対応sObject、そのレコードタイプ・項目の可視性。UIセッションが発行されないこととUI APIのOAuth呼出しは別。今回のDEではこのgrantとURLの組み合わせを未実測。403時にはスコープ・ライセンス・FLS・RecordTypeを確認し、候補0件には変換しない。[UI API認証][uiauth]・[フローの権限とスコープ][cc]

## Developer Editionで差分を確定する対照試験

以下は**実測手順**であり、その実行結果ではない。モックへ移す単位は「HTTPメソッド・相対パス／未エンコードSOQL、API版、前提データ、ステータス、必要ヘッダー、加工前の本文」。認証ヘッダー、クライアントシークレット、Cookieは保存せず、公開する時だけID・ドメインを一貫して置き換える。応答が配列かオブジェクトか、キー欠落かnullか、204で0バイトかを保存する。

| 試験 | 入力・対照 | どの問いを確定するか |
|---|---|---|
| T1 否定と空値 | 同じnullableなTextにnull、x、xy、y、zを1行ずつ用意。固定の対象ID集合に対し `F != 'x'`、`F NOT IN ('x','y')`、`(NOT F LIKE '%x%')`、`F = null`、`F = ''` を**独立した5要求**で送り、各ID集合を比較 | 1・6 |
| T2 照合・型エラー | ja_JP／en_USの実行ユーザー。A/a、Ａ/A、ｶ/カ、か/カ、が/か＋結合濁点、絵文字を通常・一意テキストで照合。15／18桁は同じレコードの正規値と大小改変値を用意。問5の型不一致3式、指数、ミリ秒は1条件1要求 | 2〜5・14 |
| T3 複数選択 | a、b、a;b、a;b;c、空を用意。逆順b;aを別行に書いてGETし、等値と包含を個別比較。LIKE／INの拒否も保存。通常checkboxのPOST／PATCH省略、null、空文字、falseも独立 | 6・8・27・29・33 |
| T4 親と反結合 | Account A・B、Contact Pなし／P=A／P=B、OpportunityはAありと可能なら親なしの2通り。 `SELECT Id,Account.Name FROM Contact` の両形、親Name = null／!= 'x'を取得。`AccountId NOT IN (SELECT AccountId FROM Opportunity WHERE AccountId != null)` と右辺にnullが混ざる場合を分離。COUNT()を外側に、またOR内／入れ子等を個別発行 | 10〜12・21 |
| T5 件数・集計 | 同じDEの3行について普通のLIMIT 2、COUNT()、COUNT(Id)を採る。存在しない条件でGROUP BYなし／あり、全null列でも同じ照会。2,001の異なる組を用意できるときは2,000境界、または小さいbatchSizeでの差異を確認。UTC 15:00の前後でDAY_ONLYとconvertTimezoneを比較 | 14〜21 |
| T6 認証・メタ | 連携ユーザーでversions、sobjects一覧、各describeをGET。アクティブ機能・権限とフィルター段階別の個数を記録。独立したDEアプリで誤ID／誤secret／フロー無効／Run As未設定を分ける。失効済みトークンと、正しいトークンで有効／無効のレコードタイプ別picklistを比較 | 22〜24・26〜29・39 |
| T7 書く操作 | 専用カスタムオブジェクトに必須・一意external ID・長さ・入力規則・restricted picklist・数式を用意。問31の1異常だけを1回に発生。不存在とごみ箱は別ID。2セッションで異秒／同秒の条件付きPATCH、AccountのETag、非Accountの比較。上流で応答を読み捨てた後はexternal IDでGETして登録数を確認 | 30〜35 |

**実装の優先順**　まず公式応答でCRUD・ページ・型の正常系を固定する。次にT1・T4・T5・T7を行う。ここで誤ると検索漏れ・件数の過大表示・競合見落としが生じる。文言・省略キー・HTTPが確定していない組合せは、実測するまで推定値を「Salesforce互換」の合格データにしない。

[actionpdf]: https://resources.docs.salesforce.com/latest/latest/en-us/sfdc/pdf/api_action.pdf#page=13
[address]: https://resources.docs.salesforce.com/latest/latest/en-us/sfdc/pdf/api_rest.pdf#:~:text=2401%20Victory%20Avenue
[agerr]: https://help.salesforce.com/s/articleView?id=000386516&language=en_US&type=1
[agg]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-select-agg-functions.html
[aggtypes]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-select-agg-functions-field-types.html
[agreport]: https://salesforce.stackexchange.com/questions/415050/exceeded-id-limit-aggregate-query-does-not-support-querymore-use-limit-to-re
[alias]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-select-groupby-alias.html
[apexaction]: https://developer.salesforce.com/docs/platform/api-action/guide/actions-obj-apex.html
[apilim]: https://developer.salesforce.com/docs/platform/salesforce-app-limits-cheatsheet/guide/salesforce-app-limits-platform-api.html
[assign]: https://developer.salesforce.com/docs/platform/api-rest/guide/headers-autoassign.html
[attachlegacy]: https://help.salesforce.com/s/articleView?id=000229960&language=en_US&type=1
[auto]: https://help.salesforce.com/s/articleView?id=000005694&language=en_US&type=1
[batch]: https://developer.salesforce.com/docs/platform/api-rest/guide/resources-composite-batch.html
[batcherr]: https://developer.salesforce.com/blogs/tech-pubs/2017/02/handle-errors-with-composite-resources
[batchresponse]: https://developer.salesforce.com/docs/platform/api-rest/guide/responses-composite-batch.html
[batchsize]: https://developer.salesforce.com/docs/platform/api-rest/guide/headers-queryoptions.html
[blob]: https://developer.salesforce.com/docs/platform/api-rest/guide/dome-sobject-insert-update-blob.html
[bulk]: https://developer.salesforce.com/docs/platform/api-asynch/guide/query-create-job.html
[cc]: https://help.salesforce.com/s/articleView?id=sf.remoteaccess_oauth_client_credentials_flow.htm&language=en_US&type=5
[clidata]: https://github.com/salesforcecli/plugin-data/blob/3de54f8d319dc24cdddcb70524f40e696327f51d/test/test-files/soqlQuery.exemplars.ts
[clitest]: https://github.com/salesforcecli/plugin-data/blob/3de54f8d319dc24cdddcb70524f40e696327f51d/test/commands/data/query/query.nut.ts
[cmp]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-select-comparisonoperators.html
[comp]: https://developer.salesforce.com/docs/platform/api-rest/guide/resources-composite-composite-post.html
[cond]: https://developer.salesforce.com/docs/platform/api-rest/guide/intro-rest-conditional-requests.html
[count]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-select-count.html
[create]: https://developer.salesforce.com/docs/platform/api-rest/guide/dome-sobject-create.html
[createex]: https://resources.docs.salesforce.com/latest/latest/en-us/sfdc/pdf/api_rest.pdf#page=56
[curr]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-querying-currency-fields.html
[cursors]: https://developer.salesforce.com/docs/platform/salesforce-app-limits-cheatsheet/guide/salesforce-app-limits-platform-apicursors.html
[cv]: https://developer.salesforce.com/docs/platform/object-reference/references/standard-objects/object-contentversion.html
[datefn]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-select-date-functions.html
[dates]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-select-dateformats.html
[defaults]: https://help.salesforce.com/s/articleView?id=005225085&language=en_US&type=1
[delete]: https://developer.salesforce.com/docs/platform/api-rest/guide/resources-sobject-retrieve-delete.html
[deletederr]: https://help.salesforce.com/s/articleView?id=004461883&language=en_US&type=1
[dependent]: https://developer.salesforce.com/docs/platform/user-interface/guide/ui-api-features-records-dependent-picklist.html
[describe]: https://developer.salesforce.com/docs/platform/api-rest/guide/resources-sobject-describe.html
[discovery]: https://help.salesforce.com/s/articleView?id=sf.remoteaccess_using_openid_discovery_endpoint.htm&language=en_US&type=0
[dupe]: https://developer.salesforce.com/docs/platform/api-rest/guide/headers-duplicaterules.html
[empty]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-select-set-options.html
[encryption]: https://help.salesforce.com/s/articleView?id=xcloud.security_pe_deterministic_considerations.htm&language=en_US&type=5
[errors]: https://developer.salesforce.com/docs/platform/api/guide/sforce-api-calls-concepts-core-data-objects.html
[esc]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-select-quotedstringescapes.html
[field]: https://developer.salesforce.com/docs/platform/api/guide/sforce-api-calls-describesobjects-describesobjectresult.html
[flow]: https://help.salesforce.com/s/articleView?id=platform.flow_distribute_system_rest.htm&language=en_US&type=5
[global]: https://developer.salesforce.com/docs/platform/api-rest/guide/resources-describeglobal.html
[globalex]: https://resources.docs.salesforce.com/latest/latest/en-us/sfdc/pdf/api_rest.pdf#page=50
[group]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-select-group-by-considerations.html
[having]: https://resources.docs.salesforce.com/latest/latest/en-us/sfdc/pdf/salesforce_soql_sosl.pdf#page=49
[headers]: https://developer.salesforce.com/docs/platform/api-rest/guide/headers.html
[id]: https://help.salesforce.com/s/articleView?id=000389130&language=en_US&type=1
[intro]: https://help.salesforce.com/s/articleView?id=sf.remoteaccess_oidc_token_introspection_endpoint.htm&language=en_US&type=5
[limit]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-select-limit.html
[loc]: https://resources.docs.salesforce.com/latest/latest/en-us/sfdc/pdf/api_rest.pdf#page=401
[lock]: https://help.salesforce.com/s/articleView?id=005386855&language=en_US&type=1
[logical]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-select-logicaloperators.html
[minmeta]: https://github.com/forcedotcom/salesforcedx-vscode/blob/e1e068cfab6ea0e48e19d15d82bf317bac9b9e07/packages/salesforcedx-vscode-metadata/src/sobjects/resources/minSObjects.json
[more]: https://developer.salesforce.com/docs/platform/api-rest/guide/resources-query-more-results.html
[multi]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-querying-multiselect-picklists.html
[nettest]: https://github.com/developerforce/Force.com-Toolkit-for-NET/blob/279cefeca536c13f8018ac5f80de4d81291d0dd7/tests/ForceToolkitForNET.Tests/CommonFunctionalTests.cs
[null]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-null.html
[nullpdf]: https://resources.docs.salesforce.com/latest/latest/en-us/sfdc/pdf/salesforce_soql_sosl.pdf#:~:text=WHERE%20Contact.LastName
[oautherr]: https://help.salesforce.com/s/articleView?id=xcloud.remoteaccess_oauth_flow_errors.htm&language=en_US&type=5
[outer]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-relationships-lookup.html
[patch]: https://developer.salesforce.com/docs/platform/api-rest/guide/resources-sobject-retrieve-patch.html
[pickerr]: https://help.salesforce.com/s/articleView?id=Error-Invalid-or-Null-for-Restricted-Value&language=en_US&type=1
[pickfixture]: https://github.com/trailheadapps/lwc-recipes/blob/50d63899b65a35f3eee688ba8c7a590fad2f1344/force-app/main/default/lwc/wireGetPicklistValues/__tests__/data/getPicklistValues.json
[pickui]: https://resources.docs.salesforce.com/latest/latest/en-us/sfdc/pdf/api_ui.pdf#page=25
[query]: https://developer.salesforce.com/docs/platform/api-rest/guide/resources-query.html
[recipes]: https://github.com/trailheadapps/apex-recipes/blob/2b45b379edd38169e599a496a902e516a61d26c9/force-app/main/default/classes/Integration%20Recipes/CustomRestEndpointRecipes.cls
[rel]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-relationships.html
[release]: https://developer.salesforce.com/blogs/2026/10/developers-guide-to-the-winter-27-release
[restpdf]: https://resources.docs.salesforce.com/latest/latest/en-us/sfdc/pdf/api_rest.pdf#page=66
[scientific]: https://help.salesforce.com/s/articleView?id=000385889&language=en_US&type=1
[semierror]: https://trailhead.salesforce.com/zh-CN/trailblazer-community/feed/0D54V00007T4V3YSAV
[session]: https://help.salesforce.com/s/articleView?id=xcloud.shr_manage_session_policies_for_a_connected_app_session_timeout.htm&language=en_US&type=5
[sessionerr]: https://help.salesforce.com/s/articleView?id=000394471&language=en_US&type=1
[sizeerr]: https://help.salesforce.com/s/articleView?id=000386497&language=en_US&type=1
[soqllim]: https://developer.salesforce.com/docs/platform/salesforce-app-limits-cheatsheet/guide/salesforce-app-limits-platform-soslsoql.html
[sort]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-select-orderby.html
[status]: https://developer.salesforce.com/docs/platform/api-rest/guide/errorcodes.html
[time]: https://help.salesforce.com/s/articleView?id=platform.custom_field_time_classic.htm&language=en_US&type=5
[typeof]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-select-typeof.html
[tz]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-select-convert-time-zone.html
[uiauth]: https://developer.salesforce.com/docs/platform/user-interface/guide/ui-api-get-started-intro.html
[upsert]: https://developer.salesforce.com/docs/platform/api-rest/guide/dome-upsert.html
[userinfo]: https://help.salesforce.com/s/articleView?id=xcloud.remoteaccess_using_userinfo_endpoint.htm&language=en_US&type=5
[versions]: https://developer.salesforce.com/docs/platform/api-rest/guide/resources-versions.html
[webflow]: https://help.salesforce.com/s/articleView?id=xcloud.remoteaccess_oauth_web_server_flow.htm&language=en_US&type=5
[where]: https://developer.salesforce.com/docs/platform/salesforce-soql-sosl/guide/sforce-api-calls-soql-select-conditionexpression.html
[objectex]: https://resources.docs.salesforce.com/latest/latest/en-us/sfdc/pdf/api_rest.pdf#:~:text=Get%20Field%20and%20Other%20Metadata
