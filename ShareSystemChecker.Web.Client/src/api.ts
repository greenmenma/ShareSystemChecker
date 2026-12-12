import type {
    IncidentDetail, Incident, IncidentKind, KillRequest, KillResponse, MonitorStatus, OperationLog, SessionRow,
    StatusResponse,
} from './types';

/** API の失敗。status は HTTP ステータス、body は応答の JSON（あれば） */
export class ApiError extends Error {
    readonly status: number;
    readonly body: unknown;

    constructor(status: number, message: string, body: unknown) {
        super(message);
        this.status = status;
        this.body = body;
    }
}

// IIS のサブフォルダで動くよう、先頭に / を付けない相対パスで呼び出す
async function request<T>(path: string, init?: RequestInit): Promise<T> {
    const headers: Record<string, string> = { Accept: 'application/json' };
    if (init?.method === 'POST') {
        headers['Content-Type'] = 'application/json';
        // 状態を変える POST に必須のヘッダー（サーバー側の CSRF 対策）
        headers['X-ShareSystemChecker'] = '1';
    }
    const res = await fetch(`api/${path}`, { ...init, headers: { ...headers, ...(init?.headers ?? {}) } });

    const text = await res.text();
    let body: unknown = undefined;
    if (text) {
        try {
            body = JSON.parse(text);
        } catch {
            body = text;
        }
    }
    if (!res.ok) {
        const message =
            typeof body === 'object' && body !== null && 'message' in body && typeof body.message === 'string'
                ? body.message
                : res.status === 401
                    ? 'Windows 認証に失敗しました（ログインしていない、またはブラウザーが資格情報を送っていません）。'
                    : `${res.status} ${res.statusText}`;
        throw new ApiError(res.status, message, body);
    }
    return body as T;
}

function query(params: Record<string, string | null | undefined>): string {
    const q = new URLSearchParams();
    for (const [k, v] of Object.entries(params)) if (v) q.set(k, v);
    const s = q.toString();
    return s ? `?${s}` : '';
}

export const api = {
    status: () => request<StatusResponse>('status'),
    sessions: () => request<SessionRow[]>('sessions'),
    /** 切断。409（安全確認で拒否）も結果として返す（message をそのまま表示する） */
    kill: async (spid: number, req: KillRequest): Promise<KillResponse> => {
        try {
            return await request<KillResponse>(`sessions/${spid}/kill`, { method: 'POST', body: JSON.stringify(req) });
        } catch (e) {
            if (e instanceof ApiError && e.status === 409 && typeof e.body === 'object' && e.body !== null && 'result' in e.body)
                return e.body as KillResponse;
            throw e;
        }
    },
    enableMonitor: () => request<MonitorStatus>('monitor/enable', { method: 'POST' }),
    disableMonitor: () => request<MonitorStatus>('monitor/disable', { method: 'POST' }),
    incidents: (fromUtc: string | null, toUtc: string | null, kind: IncidentKind | null) =>
        request<Incident[]>(`incidents${query({ fromUtc, toUtc, kind })}`),
    incident: (id: number) => request<IncidentDetail>(`incidents/${id}`),
    operations: (fromUtc: string | null, toUtc: string | null) =>
        request<OperationLog[]>(`operations${query({ fromUtc, toUtc })}`),
};

export function errorMessage(e: unknown): string {
    return e instanceof Error ? e.message : String(e);
}
