// Web.Server の API が返す JSON（C# のレコードを camelCase にしたもの）
// 日時：〜AtUtc・eventTimeUtc などは UTC（末尾 Z 付き）。loginTime・requestStart はサーバーのローカル時刻（オフセットなし）。

export type IncidentKind = 'LongRunning' | 'Blocking' | 'UpdateBlocked';

export type KillCheck = 'Ok' | 'NotFound' | 'Reused' | 'SystemOrSelf' | 'NotTargetDb' | 'NeedsWriterConfirm';

export interface SessionRow {
    spid: number;
    loginName: string | null;
    hostName: string | null;
    programName: string | null;
    loginTime: string;
    status: string;
    requestStart: string | null;
    elapsedMs: number | null;
    waitType: string | null;
    waitResource: string | null;
    blockingSpid: number | null;
    openTranCount: number;
    currentDb: string | null;
    hasWriteActivity: boolean;
    requestsSchemaMod: boolean;
    sqlText: string | null;
    blockedCount: number;
    isHeadBlocker: boolean;
    overLongRunning: boolean;
}

export interface KillRequest {
    loginTime: string;
    confirmWriter: boolean;
    reason: string | null;
}

export interface KillResponse {
    result: KillCheck;
    message: string;
}

export interface MonitorStatus {
    thresholdSeconds: number | null;
    sessionExists: boolean;
    sessionRunning: boolean;
    xeFilePath: string | null;
    enabledAtUtc: string | null;
    enabledBy: string | null;
    /** 有効化・無効化は成功したが操作ログの記録に失敗した場合などの注記 */
    message?: string | null;
}

/** Batch がハートビートに載せる設定（BatchStatus.SettingsJson）。古い Batch では欠ける項目があり得る */
export interface BatchSettings {
    monitor?: {
        databaseName?: string;
        xePollSeconds?: number;
        longRunningPollSeconds?: number;
        longRunningMinutes?: number;
        incidentCloseMinutes?: number;
        blockedProcessThresholdSeconds?: number;
    };
    mail?: {
        host?: string;
        port?: number;
        useStartTls?: boolean;
        from?: string;
        to?: string[];
        suppressMinutes?: number;
        notifyKinds?: IncidentKind[];
        screenUrl?: string | null;
    };
    autoKill?: {
        enabled?: boolean;
        minBlockedSeconds?: number;
        excludeLogins?: string[];
    };
}

export interface BatchStatus {
    heartbeatAtUtc: string;
    hostName: string | null;
    version: string | null;
    settings: BatchSettings | null;
    alive: boolean;
}

export interface Incident {
    id: number;
    kind: IncidentKind;
    incidentKey: string;
    startedAtUtc: string;
    lastSeenAtUtc: string;
    endedAtUtc: string | null;
    maxDurationMs: number;
    maxBlockedCount: number;
    spid: number;
    loginName: string | null;
    hostName: string | null;
    programName: string | null;
    loginTime: string | null;
    requestStart: string | null;
    sqlText: string | null;
    blockedSqlText: string | null;
    lastNotifiedAtUtc: string | null;
    notifyCount: number;
}

export interface BlockingEvent {
    id: number;
    eventTimeUtc: string;
    receivedAtUtc: string;
    monitorLoop: number | null;
    blockedSpid: number | null;
    blockingSpid: number | null;
    eventXml: string;
}

export interface MailLog {
    id: number;
    atUtc: string;
    toAddresses: string;
    subject: string;
    succeeded: boolean;
    error: string | null;
}

export interface IncidentDetail {
    incident: Incident;
    events: BlockingEvent[];
    mails: MailLog[];
}

export interface OperationLog {
    id: number;
    atUtc: string;
    userName: string;
    action: string;
    spid: number | null;
    targetLogin: string | null;
    targetHost: string | null;
    targetSql: string | null;
    reason: string | null;
    succeeded: boolean;
    detail: string | null;
}

export interface StatusResponse {
    user: string;
    batch: BatchStatus | null;
    monitor: MonitorStatus;
    openIncidents: Incident[];
}
