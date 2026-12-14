# 引き継ぎ

Codeer.LowCode.Blazor.Connectors.Salesforce の作業を引き継ぐ人が、最初に読む文書です (2026-12-07 時点)。

## これは何か

Elaphos (旧称 Codeer.LowCode.Blazor・略称 CLB) のモジュールを、Salesforce のオブジェクト (標準オブジェクト・カスタムオブジェクト) につなぐコネクターです。
Salesforce の REST API と SOQL を、外部クライアントアプリケーションのクライアント資格情報フロー (連携用の実行ユーザー 1 人) で呼びます。
作りは先行のコネクター (FileMaker 版・NetSuite 版) と同じ構成です。

| パッケージ | 入れる所 | 内容 |
|---|---|---|
| `Codeer.LowCode.Blazor.Connectors.Salesforce.Server` | サーバー | コネクター本体 (一覧・検索・集計・作成・更新・削除・フロー / 呼び出し可能 Apex の実行・ファイルの読み書きとダウンロード)・Salesforce のアカウントでのアプリのログイン (`SalesforceLoginProvider`) |
| `Codeer.LowCode.Blazor.Connectors.Salesforce.Designer` | デザイナ | メニュー「Tools > Salesforce のメタ情報を更新」・デザインチェック・AI 用の仕様 (SpecDocs) |
| `Codeer.LowCode.Blazor.Connectors.Salesforce` | クライアントとサーバー | ファイル (Salesforce Files) のフィールド。使わないアプリには要りません |

## いまの状態

**公開済みで、実物の組織 (Developer Edition 1 つ) でも確かめてあります。急ぎの残作業はありません。** 次に触るのは、不具合の報告か [TODO.md](TODO.md) の項目です。
Salesforce のアカウントでのログイン (`SalesforceLoginProvider`) は後から足したもので、まだ公開していません。実物の組織では方式 1 (ユーザーの表は DB) のログインを 2026-12-08 に確かめました。方式 2 はモックでだけ確かめています。

| 項目 | 状態 |
|---|---|
| nuget.org の版 | `.Server` **0.1.1**・`.Designer` 0.1.0・クライアント用 0.1.0 (どれも公開済み) |
| 未公開の版 | `.Server` 0.1.2 (ログインの追加。Extras.Server 0.39.0 を参照)・`.Designer` 0.1.1 (SpecDocs にユーザーモジュールの節)。クライアント用は変更なし |
| 依存する本体 | 製品の csproj は `Codeer.LowCode.Blazor` 1.3.79・`Codeer.LowCode.Blazor.Designer` 1.3.77。Example と SeleniumTest は 1.3.80 (集計の画面で Enum の表示名が出ない本体の不具合は 1.3.80 で直っています) |
| `.Test` (単体・モックとの結合) | 680 件成功 (ログインの 28 件を含む。2026-12-07)。実物の組織は要りません |
| `SeleniumTest` (ブラウザ) | モック 19 件 (うちログイン 4 件。開発用証明書が要る)・実物 5 件、成功 (2026-12-07) |
| `DesignerTest` (デザイナの GUI) | モック 13 件・実物 1 件、成功 (2026-12-07) |
| 実物の組織での確認 | T1〜T9 と、ロケール en_US・フローの実行権限なし・クライアント資格情報フロー無効の場合、Salesforce のアカウントでのログイン (方式 1)。結果は [RealOrg-TestResults.md](RealOrg-TestResults.md) |
| 実物で確かめていないこと | `CLAUDE.md` の「まだ確かめていないこと」(楽観ロックの比べる列・同じ秒の更新・行ロック・2,000 行を超える GROUP BY・ログインの方式 2 / form_post / ログアウトの後など) |

## 準備

- Visual Studio 2026 (18。.NET デスクトップ開発と ASP.NET。`.Designer`・DesignerTest・Example のデザイナが WPF、Example の Web アプリが net10 のため)
- .NET 8 SDK と .NET 10 SDK
- DesignerTest・SeleniumTest・Example を動かすマシンには CLB のライセンスの登録が要ります (起動時のライセンス確認を通る前提)。SeleniumTest には Chrome も要ります (chromedriver は Selenium Manager が取ります)
- 参照するパッケージは全部 nuget.org から取れます。リポジトリに `NuGet.config` はありません (ローカルのフィードは要りません)

### 手元に置くリポジトリ

| リポジトリ | 要るとき |
|---|---|
| このリポジトリ | いつも。ビルドとテストはこれだけでできます (ほかのリポジトリのコードは参照していません) |
| FileMaker 版 https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.FileMaker ・NetSuite 版 https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.NetSuite | 構成の手本 (プロジェクトの分け方・csproj・テストのハーネス・Example・デザイナの結線)。ファイルのダウンロードの手順は FileMaker 版の `GetContainerAsync` と同じです |
| desknet's NEO 版 https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.DeskNets | SeleniumTest・DesignerTest の手本 (同じ形で作りました) |
| マニュアル https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual | 本体がコネクターに渡すものの約束が [データソースのコネクターを作る](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual/blob/main/JP/user_code/data_source_connector.md) にあります (Web で読めます) |
| CLB の本体 `Codeer.LowCode.Blazor` (社内のリポジトリ。公開していません) | 無くても作業できます。マニュアルに書いていない細かい所を確かめたいときだけ (本体のソースの `DataIO/Connectors/` のコメントが正本です) |
| Starter https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Starter | Example の Web アプリの元 (Cookie のホストのテンプレート)。Example を作り直すとき |

### ビルドとテスト

Visual Studio なら `Source/Codeer.LowCode.Blazor.Connectors.Salesforce.slnx` を開いて、ビルドとテスト エクスプローラーでの実行ができます。

コマンドなら次のとおりです。WPF のプロジェクトは dotnet CLI ではビルドしません (Visual Studio か、その MSBuild を使います。手順は [CLAUDE.md](../CLAUDE.md) の「ビルド・テスト」)。

```bash
cd Source
MSBUILDDISABLENODEREUSE=1 dotnet test Codeer.LowCode.Blazor.Connectors.Salesforce.Test -m:1
```

`.Test` は実物の組織に接続しません (HTTP の偽物と、テストのプロセスの中に立てるモック `Salesforce.Mock`)。
SeleniumTest と DesignerTest は、実行中に Chrome (ヘッドレス) やデザイナの画面を自分で起動します。DesignerTest の実行中はマウス・キーボードに触りません。
どちらも一時フォルダを使うので、置き場所の準備は要りません。

Example を手で動かすときは [Example.md](Example.md) の手順です。DB とデザインの置き場所は `C:\Codeer.LowCode.Blazor.Local\...` を例にしています (`LowCodeApp.Server/appsettings.Development.json` も同じ)。別の場所にするときは、Example.md のとおり設定をそろえます。

### 実物の組織を相手にしたテスト

実物の組織につなぐのは、カテゴリ `SalesforceLive` のテスト (SeleniumTest の 5 件・DesignerTest の 1 件) だけで、環境変数 `SALESFORCE_RUN_LIVE=1` のときだけ動きます (無ければ Ignore)。

- **接続情報はリポジトリに置きません。** 環境変数 `ConnectionStrings__Salesforce` に接続文字列 (`Provider=Salesforce;Url=<My Domain の URL>;ClientId=...;ClientSecret=...`) を入れます。
  [Set-SalesforceTestConnection.ps1](Set-SalesforceTestConnection.ps1) を実行すると、URL・コンシューマー鍵・秘密を聞いて、その PowerShell のセッションに設定します。同じ PowerShell から `dotnet test` (または Claude Code) を起動します
- テストは接続文字列・URL・鍵・秘密を出力に出しません。`Objects` はテストが決め直します
- **組織の準備**: 前任者が使った Developer Edition の組織には、テスト用のオブジェクト・項目・フロー・Apex・権限セット・データが入ったままです。その組織を使い続けるか、新しい組織を用意するかは、前任者と決めてください。
  新しく用意するときは、[TestEnvironment.md](TestEnvironment.md) の手順と [SalesforceTestMetadata/](SalesforceTestMetadata/) (`package.xml` つきのメタデータ: オブジェクト・項目・フロー・Apex・権限セット) で同じ状態を作ります (Claude Code に読ませて、会話しながら進められます)
- SeleniumTest の実物のテストは、取引先 `CLB Files Test` と、管理者が画面から付けたファイル 2 つ (`テスト資料.txt` 7 バイト・`noext` 3 バイト) を前提にしています (1 回目の準備の「6.」)。
  既存の行は読むだけで、書くのは実行ごとに作る `CLB-RUN-<GUID>` の取引先とファイルだけです (後始末もテストがします)
- DesignerTest の実物のテストは、メタ情報を更新するだけで、データは書きません

## 読む順

1. この文書
2. [README.md](../README.md) — 利用者から見た使い方と制限
3. [CLAUDE.md](../CLAUDE.md) — 設計の全部 (なぜそうしたか・決めてあること・実物での確認と未確認)。Claude Code 用ですが、人が読む設計書でもあります
4. [TODO.md](TODO.md) — 残っている作業
5. [RealOrg-TestResults.md](RealOrg-TestResults.md) — 実物の組織で記録した Salesforce の挙動
6. 必要に応じて: [SalesforceMock.md](SalesforceMock.md) (モックの使い方と実物との違い)・[Example.md](Example.md) (サンプルの動かし方)

`04-Salesforce-API.md`・`Bk/04-Salesforce-Design.md` は作り始める前の資料、`05-Research-Request.md`・`05-Salesforce-Research-Answers.md`・`05-Salesforce-Public-Examples.json` は外部の調査者への依頼と回答 (公開資料による。実測ではありません) です。食い違う所は CLAUDE.md が正です。
`ChatGPT-Salesforce-Setup*.md`・`ClaudeCode-Salesforce-Test.md` は、検証の組織を準備したときの作業依頼 (経緯の資料) です。今のテスト環境の作り方は [TestEnvironment.md](TestEnvironment.md) です。

## 知っておくこと

### 分からない挙動に頼らない作り

Salesforce の挙動が資料から決まらないもの (否定の条件と空の値・親の無い行の並び・応答の形の揺れなど) は、どちらの挙動でも同じ結果になる要求を出しています。
モックはその挙動を切り替え (`SalesforceMockOptions`) にしてあり、結合テストは既定と `Reversed` (全部逆) の 2 通りで同じ期待値を流します。
新しく頼る挙動が出たら、切り替えを足して両側で通します。モックの既定は実物 (1 組織) に合わせてありますが、コードはモックの既定に合わせて書きません。

### 照合は連携ユーザーのロケールで変わる

ロケール ja_JP では、集計 (GROUP BY) がひらがな・カタカナ・半角カナ、英字の全角・半角を 1 つのグループにまとめるため、条件で絞った件数とグループの件数が合わないことがあります。
コネクターでは直さず README に制限として書きました (行を読んでメモリで集計し直すと `MaxRows` を超える集計が失敗し、ロケールごとの照合も再現できないため)。

### 書き込みは 1 件ずつ確定し、送り直さない

Salesforce の REST の 1 件の操作はトランザクションに入りません。応答を失った作成を送り直すと二重にできうるので、結果が分からないときは `WriteResultUnknown` で知らせます (外部 ID での照合は TODO)。

### 表の定義はデザインのファイルから読む

実行時に describe を取りに行きません。デザイナのメニューでメタ情報のファイル (`ServerFiles/salesforce.<データソース名>.metadata.json`) を作り、デザインと一緒にデプロイします。
`Source/Example/Design/ServerFiles/salesforce.Salesforce.metadata.json` はモックの定義です。モックのデータの定義を変えたら、デザイナのメニューで作り直します (DesignerTest がこのファイルと同じ内容になることを確かめています)。

### ルートの artifacts フォルダ

前任者の PC のルートにあった `artifacts/` は Git に入っていません (`.gitignore` の対象)。実物の組織の準備で使った手元の資料 (ファイルの添付のテストに付けたファイルなど) で、clone した環境にはありません。作業には要りません。

## 次にやること

どれも急ぎではありません。くわしくは [TODO.md](TODO.md)。

1. **不具合の報告が来たら**、モックで再現するテストを `.Test` に足してから直します (既定と `Reversed` の両方で通す)
2. **実物で確かめていないことを確かめる** (TODO の 1)。どれも両方の挙動で正しくなる作りなので、確かめるのは「頼っていないこと」の確認です
3. **既知で直していない点** (TODO の 2) と **未実装の機能** (TODO の 3) は、要望が来たら優先を決めます

## 守ること

- **公開リポジトリです。** 実在の組織の URL・組織 ID・レコードの Id・コンシューマー鍵・秘密・トークン・顧客の名前・利用者名を、コード・テスト・文書・コミットに入れません (例は `example.my.salesforce.com`)。
  接続情報はリポジトリの外 (環境変数・ユーザー シークレット) に置きます。実測の応答を文書に貼るときは Id と名前を伏せます
- 実物で確かめていないことを「確認済み」と書かない
- CLB の本体は本体のリポジトリで変えます (このリポジトリの都合で直接は変えません)。足りない口があれば本体の担当に相談します
- 公開済みの版の番号で作り直しません。未公開の `.Server` 0.1.2・`.Designer` 0.1.1 は、公開するまでその番号のまま変更を足せます (手順は CLAUDE.md の「リリース」)
- 文書は日本語 (パッケージの `PackageReleaseNotes` だけ英語)。会社名の表記は Codeer

## Claude Code で作業するとき

このリポジトリのフォルダで Claude Code を開けば、[CLAUDE.md](../CLAUDE.md) が自動で読み込まれ、設計・ビルドの手順・守ることが伝わります。準備は要りません。

- 最初の依頼は「`Docs/Handover.md` と `Docs/TODO.md` を読んで、現在地を教えて」で通じます
- 実物の組織のテストを Claude Code に流させるときは、接続情報を設定した PowerShell から Claude Code を起動します。鍵・秘密を会話に貼りません
- 設計を変えた・実物で何かが分かったときは、CLAUDE.md も一緒に直させてください (次に開いたときの前提になります)
- 個人の設定 (`.claude/settings.local.json`・`CLAUDE.local.md`) は Git に入りません。チームで共有したい設定ができたら `.claude/settings.json` に置いてコミットします
