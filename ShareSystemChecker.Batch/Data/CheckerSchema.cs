using Microsoft.Data.SqlClient;

namespace ShareSystemChecker.Batch.Data;

/// <summary>専用 DB（ShareSystemChecker）のスキーマ chk とテーブルを作成する。何度呼んでも同じ結果になる。</summary>
public static class CheckerSchema
{
    private const string Sql = """
        IF SCHEMA_ID(N'chk') IS NULL EXEC(N'CREATE SCHEMA chk');

        IF OBJECT_ID(N'chk.Incident', N'U') IS NULL
        CREATE TABLE chk.Incident (
            Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Incident PRIMARY KEY,
            Kind tinyint NOT NULL, -- 0=LongRunning, 1=Blocking, 2=UpdateBlocked
            IncidentKey nvarchar(200) NOT NULL,
            StartedAtUtc datetime2(3) NOT NULL,
            LastSeenAtUtc datetime2(3) NOT NULL,
            EndedAtUtc datetime2(3) NULL,
            MaxDurationMs bigint NOT NULL CONSTRAINT DF_Incident_MaxDurationMs DEFAULT 0,
            MaxBlockedCount int NOT NULL CONSTRAINT DF_Incident_MaxBlockedCount DEFAULT 0,
            Spid int NOT NULL,
            LoginName nvarchar(256) NULL,
            HostName nvarchar(256) NULL,
            ProgramName nvarchar(256) NULL,
            LoginTime datetime2(3) NULL,
            RequestStart datetime2(3) NULL,
            SqlText nvarchar(max) NULL,
            BlockedSqlText nvarchar(max) NULL,
            LastNotifiedAtUtc datetime2(3) NULL,
            NotifiedKind tinyint NULL,
            NotifyCount int NOT NULL CONSTRAINT DF_Incident_NotifyCount DEFAULT 0
        );

        -- 終了していないインシデントだけキーを一意にする
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Incident_OpenKey' AND object_id = OBJECT_ID(N'chk.Incident'))
        CREATE UNIQUE INDEX UX_Incident_OpenKey ON chk.Incident (IncidentKey) WHERE EndedAtUtc IS NULL;

        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Incident_StartedAtUtc' AND object_id = OBJECT_ID(N'chk.Incident'))
        CREATE INDEX IX_Incident_StartedAtUtc ON chk.Incident (StartedAtUtc DESC);

        IF OBJECT_ID(N'chk.BlockingEvent', N'U') IS NULL
        CREATE TABLE chk.BlockingEvent (
            Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_BlockingEvent PRIMARY KEY,
            IncidentId bigint NULL,
            EventTimeUtc datetime2(3) NOT NULL,
            ReceivedAtUtc datetime2(3) NOT NULL,
            MonitorLoop bigint NULL,
            BlockedSpid int NULL,
            BlockingSpid int NULL,
            EventXml xml NOT NULL
        );

        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BlockingEvent_IncidentId' AND object_id = OBJECT_ID(N'chk.BlockingEvent'))
        CREATE INDEX IX_BlockingEvent_IncidentId ON chk.BlockingEvent (IncidentId);

        IF OBJECT_ID(N'chk.OperationLog', N'U') IS NULL
        CREATE TABLE chk.OperationLog (
            Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_OperationLog PRIMARY KEY,
            AtUtc datetime2(3) NOT NULL,
            UserName nvarchar(256) NOT NULL,
            Action nvarchar(50) NOT NULL, -- Kill, AutoKill, Enable, Disable
            Spid int NULL,
            TargetLogin nvarchar(256) NULL,
            TargetHost nvarchar(256) NULL,
            TargetSql nvarchar(max) NULL,
            Reason nvarchar(1000) NULL,
            Succeeded bit NOT NULL,
            Detail nvarchar(max) NULL
        );

        IF OBJECT_ID(N'chk.MailLog', N'U') IS NULL
        CREATE TABLE chk.MailLog (
            Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_MailLog PRIMARY KEY,
            AtUtc datetime2(3) NOT NULL,
            IncidentId bigint NULL,
            ToAddresses nvarchar(1000) NOT NULL,
            Subject nvarchar(500) NOT NULL,
            Succeeded bit NOT NULL,
            Error nvarchar(max) NULL
        );

        IF OBJECT_ID(N'chk.XeReadState', N'U') IS NULL
        CREATE TABLE chk.XeReadState (
            Id tinyint NOT NULL CONSTRAINT PK_XeReadState PRIMARY KEY CONSTRAINT CK_XeReadState_Id CHECK (Id = 1),
            FileName nvarchar(400) NULL,
            FileOffset bigint NULL
        );

        IF OBJECT_ID(N'chk.MonitorSetting', N'U') IS NULL
        CREATE TABLE chk.MonitorSetting (
            Id tinyint NOT NULL CONSTRAINT PK_MonitorSetting PRIMARY KEY CONSTRAINT CK_MonitorSetting_Id CHECK (Id = 1),
            OriginalThresholdSeconds int NULL,
            XeFilePath nvarchar(400) NOT NULL,
            DatabaseId int NOT NULL,
            EnabledAtUtc datetime2(3) NOT NULL,
            EnabledBy nvarchar(256) NOT NULL
        );

        IF OBJECT_ID(N'chk.BatchStatus', N'U') IS NULL
        CREATE TABLE chk.BatchStatus (
            Id tinyint NOT NULL CONSTRAINT PK_BatchStatus PRIMARY KEY CONSTRAINT CK_BatchStatus_Id CHECK (Id = 1),
            HeartbeatAtUtc datetime2(3) NOT NULL,
            HostName nvarchar(256) NULL,
            Version nvarchar(100) NULL,
            SettingsJson nvarchar(max) NULL
        );
        """;

    /// <summary>スキーマ chk と 7 テーブルを、なければ作る。</summary>
    public static async Task EnsureAsync(SqlConnection conn, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = Sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
