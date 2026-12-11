-- ShareSystemChecker 専用 DB の作成と権限付与
-- sysadmin（または DBA）が 1 回だけ実行する。
-- <DOMAIN\監視用アカウント> は、Batch と Web が使う Windows アカウントに置き換える。

USE master;
GO

-- 1. 専用 DB の作成（履歴の保存先。監視対象の DB とは別）
IF DB_ID(N'ShareSystemChecker') IS NULL
    CREATE DATABASE ShareSystemChecker;
GO

-- 2. 監視用アカウントのログイン作成
IF SUSER_ID(N'<DOMAIN\監視用アカウント>') IS NULL
    CREATE LOGIN [<DOMAIN\監視用アカウント>] FROM WINDOWS;
GO

-- 3. 専用 DB でユーザーを作成し db_owner を付与（テーブル作成・更新に必要）
USE ShareSystemChecker;
GO
IF USER_ID(N'<DOMAIN\監視用アカウント>') IS NULL
    CREATE USER [<DOMAIN\監視用アカウント>] FOR LOGIN [<DOMAIN\監視用アカウント>];
ALTER ROLE db_owner ADD MEMBER [<DOMAIN\監視用アカウント>];
GO

-- 4. サーバー権限（監視の有効化・切断・状態参照に必要）
USE master;
GO
-- blocked process threshold の変更（sp_configure）
GRANT ALTER SETTINGS TO [<DOMAIN\監視用アカウント>];
-- 拡張イベントセッションの作成・開始・停止
GRANT ALTER ANY EVENT SESSION TO [<DOMAIN\監視用アカウント>];
-- DMV（sys.dm_exec_sessions、sys.dm_tran_locks 等）の参照
GRANT VIEW SERVER STATE TO [<DOMAIN\監視用アカウント>];
-- KILL による切断
GRANT ALTER ANY CONNECTION TO [<DOMAIN\監視用アカウント>];
GO
