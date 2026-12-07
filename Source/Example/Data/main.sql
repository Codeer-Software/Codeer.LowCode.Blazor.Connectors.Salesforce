-- データソース Main (SQLite) の表: ログインするユーザーと一時ファイル。Salesforce のデータはここに置かない
-- 初期ユーザー: admin / admin
-- salesforce_user_id = Salesforce のアカウントでログインするときに突き合わせる Salesforce のユーザーの Id (18 桁。AppUser の LoginAccountContractField の ExternalLoginName)。
-- taro.yamada はモックのユーザー yamada (mock-data.json の User)。パスワード (hash / salt) が空なので Salesforce のログイン専用
CREATE TABLE app_users (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    user_name TEXT NOT NULL UNIQUE,
    name TEXT,
    email TEXT,
    salesforce_user_id TEXT,
    hash TEXT NOT NULL,
    salt TEXT NOT NULL,
    session_stamp TEXT
);

CREATE TABLE temporary_files (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    guid TEXT NOT NULL,
    created_date_time TEXT NULL
);

INSERT INTO app_users (id, user_name, name, email, hash, salt) VALUES
(1, 'admin', '管理者', NULL, 'pUNVPHEWYngAim7aUFjf6kWtIROxrpzJPprcipyPujw=', 'CPYn8K+ecURogSHP5KTZ04lEbiAjZoq9wvwk5aIAQQg=');

INSERT INTO app_users (id, user_name, name, email, salesforce_user_id, hash, salt) VALUES
(2, 'taro.yamada', '山田 太郎', 'taro.yamada@example.com', '005000000000002AAA', '', '');
