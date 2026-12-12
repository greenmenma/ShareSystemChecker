import type { IncidentKind } from './types';

const TIME_ZONE = 'Asia/Tokyo';

const jstFormatter = new Intl.DateTimeFormat('ja-JP', {
    timeZone: TIME_ZONE,
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    second: '2-digit',
    hour12: false,
});

const OFFSET = /(Z|[+-]\d{2}:?\d{2})$/i;
const LOCAL = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})/;

/**
 * 日時を「YYYY/MM/DD HH:mm:ss」（日本時間）で表示する。
 * - オフセット付き（UTC の 〜AtUtc など）：日本時間に変換する
 * - オフセットなし（loginTime・requestStart＝SQL Server のローカル時刻）：そのまま表示する（サーバーは日本時間の前提）
 */
export function fmtDateTime(value: string | null | undefined): string {
    if (!value) return '—';
    if (!OFFSET.test(value)) {
        const m = LOCAL.exec(value);
        return m ? `${m[1]}/${m[2]}/${m[3]} ${m[4]}:${m[5]}:${m[6]}` : value;
    }
    const d = new Date(value);
    return Number.isNaN(d.getTime()) ? value : jstFormatter.format(d);
}

/** ミリ秒を「1 時間 2 分 3 秒」形式で表示する */
export function fmtDuration(ms: number | null | undefined): string {
    if (ms === null || ms === undefined) return '—';
    const total = Math.floor(ms / 1000);
    const h = Math.floor(total / 3600);
    const m = Math.floor((total % 3600) / 60);
    const s = total % 60;
    if (h > 0) return `${h} 時間 ${m} 分 ${s} 秒`;
    if (m > 0) return `${m} 分 ${s} 秒`;
    return `${s} 秒`;
}

/** 日本時間の日付（input type="date" の値 YYYY-MM-DD）の 0 時を UTC の ISO 文字列にする */
export function jstDateToUtcIso(date: string, addDays = 0): string | null {
    if (!date) return null;
    const [y, mo, d] = date.split('-').map(Number);
    if (!y || !mo || !d) return null;
    // 日本時間は UTC+9（夏時間なし）
    return new Date(Date.UTC(y, mo - 1, d + addDays, -9)).toISOString();
}

/** 今日から days 日前の日本時間の日付（YYYY-MM-DD） */
export function jstDateString(daysAgo = 0): string {
    const d = new Date(Date.now() + 9 * 3600_000 - daysAgo * 86_400_000);
    return d.toISOString().slice(0, 10);
}

export const kindLabel: Record<IncidentKind, string> = {
    LongRunning: '注意（長時間実行）',
    Blocking: '警告（ブロッキング）',
    UpdateBlocked: '警告（更新停止）',
};

export const actionLabel: Record<string, string> = {
    Kill: '切断',
    AutoKill: '自動切断',
    Enable: '監視を有効化',
    Disable: '監視を無効化',
};
