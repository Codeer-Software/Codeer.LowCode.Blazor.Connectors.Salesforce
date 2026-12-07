# Salesforce ｜ 追加調査の依頼

2026-12-06 ｜ コネクターとモック (Salesforce の REST API の偽物) を実物どおりに作るために、細かい挙動を確かめたい。

## 回答の書き方

- 質問の番号ごとに「結論 (1〜2 行) → 根拠」。根拠は公式資料の URL か、実測 (Developer Edition・API 版を明記) の要求と応答の実例
- 実測と資料の読み取りを区別する (「実測」「公式資料」「推定」のどれかを各項目に付ける)。分からないものは「不明」と書く
- 応答の JSON・ヘッダー・ステータス・エラーコードは実例をそのまま載せる (組織固有の ID・ドメインは `example` などに置き換える)
- 前提: REST API (`/services/data/vXX.X`)・サーバー間接続 (クライアント資格情報フロー)。API 版は現行の最新

## A. SOQL の条件の意味

1. `!=`・`NOT IN (値の並び)`・`NOT LIKE` (`NOT Name LIKE '%x%'`) は、項目が null の行を返すか。それぞれ
2. 文字の `=`・`LIKE`・`IN` は大文字小文字・全角半角・かなを区別するか。項目の種類 (テキスト・選択リスト・メール・一意で大文字小文字を区別する設定の項目) で違うか
3. Id / 参照項目の比較: 15 桁と 18 桁のどちらも書けるか・大文字小文字の扱い・API が返す Id は常に 18 桁か
4. 文字リテラルのエスケープの一覧 (`'` `\` 改行 など)。`LIKE` の `%` `_` を文字として探す書き方。日本語・絵文字はそのまま書けるか
5. リテラルの書式: date・datetime (ミリ秒・時差つきの可否)・time・boolean・数値 (小数・負数・指数)・currency。**date 項目に日時リテラル / datetime 項目に日付リテラル / 文字の項目に引用符なしの値**を書いたときのエラーコードとメッセージ
6. `= null` / `!= null` の書き方。空文字 `''` との比較は null と同じ扱いか。boolean の項目に null はあるか
7. `AND` と `OR` を括弧なしで混ぜるとどうなるか。`NOT` の書ける位置 (`NOT (a AND b)`・`NOT a = 1`)
8. 複数選択リスト: `=`・`!=`・`INCLUDES`・`EXCLUDES`・`LIKE`・`IN` のどれが使え、値 `a;b` の順序は意味を持つか
9. 条件・並び・集計に使えない項目: describe の `filterable` / `sortable` / `groupable` / `aggregatable` が false になる項目の種類 (ロングテキストエリア・リッチテキスト・複数選択リスト・暗号化・数式・datetime など) の一覧と、使ったときのエラーコード

## B. 親子の関係

10. 親へのドット記法 (`Account.Owner.Name`): 段数の上限・SELECT / WHERE / ORDER BY / GROUP BY のどこに書けるか・1 照会あたりの関係の数の上限。親が無い行は `WHERE Account.Name = null` に合うか・`!= 'x'` に合うか・並びでの位置。応答の JSON の形 (親あり / 親なし)
11. 多態の参照 (`Task.WhatId`・`OwnerId` = User / Group): ドット記法で読める項目・`TYPEOF`・`What.Type` の使い方と制限
12. 半結合 `Id IN (SELECT AccountId FROM Opportunity WHERE ...)` と反結合 `NOT IN (SELECT ...)` の制限の全部: 1 照会あたりの個数・`OR` の下に書けるか・入れ子・主照会と同じオブジェクトを副照会に書けるか・左辺と副照会の項目の種類の条件・副照会に `ORDER BY` / `LIMIT` / ドット記法の条件を書けるか・`SELECT COUNT()` の照会に書けるか。
    **`NOT IN (副照会)` は左辺が null の行を返すか**。違反したときのエラーコードとメッセージの実例
13. 値の並びの `IN ('a','b',...)` に書ける値の数の上限はあるか

## C. 並び・ページ・件数

14. `ORDER BY` で `NULLS FIRST` / `NULLS LAST` を書かないときの null の位置 (ASC・DESC それぞれ)。文字の並びの規則 (大文字小文字・日本語・ロケール)。並びを書かないときの順序は決まっているか
15. `LIMIT` / `OFFSET` の上限と、超えたときのエラーコード。`LIMIT` つきの照会の `totalSize` は何の数か。`SELECT COUNT() FROM ...` の応答の形 (実例)
16. 1 回の応答の行数 (既定・`Sforce-Query-Options: batchSize` の範囲)・`done` / `nextRecordsUrl` の形・続き (query locator) の寿命・同時に持てる数

## D. 集計

17. `GROUP BY` の照会の応答の実例 (別名あり / なしのキー名・`attributes`・軸が null の行・数値の型)。`COUNT()` / `COUNT(Id)` / `COUNT(項目)` / `COUNT_DISTINCT` / `SUM` / `AVG` / `MIN` / `MAX` が使える項目の種類 (文字・日付の MIN / MAX は可能か)
18. 行が 1 つも無いときの集計の応答 (GROUP BY なし / あり)
19. `GROUP BY` の結果が 2000 組を超えたときの挙動 (続きを読めるか・エラーコードとメッセージ)。`HAVING`・`ORDER BY`・`LIMIT`・`OFFSET` に集計関数や別名を書けるか
20. datetime 項目を `GROUP BY` に直接書けるか。日付の関数 (`DAY_ONLY`・`HOUR_IN_DAY`・`CALENDAR_YEAR` / `QUARTER` / `MONTH`・`WEEK_IN_YEAR`・`FISCAL_*`) の戻り値の型と、タイムゾーン (`convertTimezone()` の有無での違い・連携ユーザーのタイムゾーンに依存するか)。date 項目に使えるか
21. `GROUP BY` に親のドット記法の項目を書けるか。集計の照会で使えない項目・句

## E. 認証と接続

22. クライアント資格情報フロー: 要求の形・トークン応答の実例 (`instance_url`・`expires_in` の有無)・`instance_url` は My Domain の URL と必ず同じホストか (Sandbox・Hyperforce を含む)。誤った ID / 秘密・フローが無効なときのエラー応答の実例
23. アクセストークンの寿命の決まり方と、失効したトークンで呼んだときの応答 (ステータス・本文)。失効を事前に知る方法はあるか
24. API の上限超過 (`REQUEST_LIMIT_EXCEEDED`)・同時要求の上限・一時的な障害のときのステータスと本文。再試行してよい条件 (`Retry-After` の有無)
25. 照会の URL の長さの上限と超えたときのステータス。SOQL の文の長さの上限 (WHERE 句の上限を含む)。長い SOQL を本文で送る口はあるか

## F. メタ情報

26. `GET sobjects/` (describe global) の 1 件の実例。「業務で使うオブジェクト」を絞る妥当な条件 (Share・Feed・History・ChangeEvent・Tag などを外す。`queryable` / `layoutable` / `searchable` などのフラグで足りるか)。Developer Edition でのオブジェクトの総数と、絞った後の数の目安
27. `sobjects/{Object}/describe` の項目 1 件の実例 (文字・数値・通貨・選択リスト・参照・数式・自動採番・複数選択リスト・ロングテキスト)。`length` / `precision` / `scale` / `digits` の意味、`nameField`、`relationshipName`、`referenceTo`、`compoundFieldName`
28. `composite/batch` で describe をまとめられるか: 1 回の上限件数・API 消費の数え方・1 件が失敗したときの応答の実例
29. 各型の応答の値の書式 (実例): datetime (`2026-01-02T03:04:05.000+0000` か)・date・time・currency / percent / double (小数の桁・指数表記の有無)・int・boolean・複数選択リスト・住所などの複合項目。null の項目は応答に `null` で入るか省かれるか

## G. 書き込み

30. 作成 (`POST sobjects/{Object}`)・更新 (`PATCH .../{Id}`)・削除 (`DELETE .../{Id}`) の成功の応答の実例 (ステータス・本文・ヘッダー)
31. エラーの応答の実例 (ステータス・errorCode・message・fields): 必須項目なし・入力規則・一意の重複・長さ超過・制限つき選択リストの外の値・書けない項目 (数式・システム項目) を送った・型の合わない値・無い参照先・無い Id の更新 / 削除・削除済み (ごみ箱) の Id・権限なし・行のロック
32. `PATCH` で `If-Unmodified-Since` は効くか (どのオブジェクトでも)。不一致のときのステータスと本文・比べる時刻 (`LastModifiedDate` か `SystemModstamp`)・精度 (秒)。`If-Match` / ETag は使えるか
33. 項目を空にする書き方 (`null`)。`""` を送るとどうなるか。作成で `null` を送った項目の既定値はどうなるか。boolean に `null` を送るとどうなるか
34. 書き込みで動く自動化 (トリガー・フロー・入力規則・重複ルール・割り当てルール) を API から止める / 選ぶヘッダー (`Sforce-Auto-Assign`・`Sforce-Duplicate-Rule-Header` など) の一覧と既定
35. 応答が失われた作成を再送せずに確かめる方法 (外部 ID・冪等キーの有無)

## H. 先の機能 (第 1 版では作らないが、作りを決めるために)

36. Salesforce のアカウントでログインする (OpenID Connect の IdP として使う): discovery の URL・必要な設定・`sub` と利用者の Id / ユーザー名 / メールの対応・クライアント資格情報フローのアプリと同じアプリで足りるか
37. 添付: `ContentVersion` / `ContentDocument` / `ContentDocumentLink` でレコードにファイルを付ける・一覧・ダウンロード・外す の要求の形と大きさの上限。従来の `Attachment` との違い
38. 名前で呼べる処理: 自動起動フロー (`actions/custom/flow/{名前}`)・Apex の呼び出し可能アクション・Apex REST の要求と応答の実例 (入力・出力・エラー)
39. レコードタイプ別・連動の選択リストの値を API で得る方法 (`ui-api/object-info/.../picklist-values/...`) の応答の実例と、クライアント資格情報フローで呼べるか
