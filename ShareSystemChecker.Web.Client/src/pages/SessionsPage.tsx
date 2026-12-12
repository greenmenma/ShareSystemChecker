import { useMemo, useState } from 'react';
import { api } from '../api';
import KillDialog from '../components/KillDialog';
import SqlText from '../components/SqlText';
import { fmtDateTime, fmtDuration } from '../format';
import type { SessionRow } from '../types';
import { usePolling } from '../usePolling';

const REFRESH_MS = 10_000;

/** 表示順：ブロック元（待たせている数の多い順）→ 待たされている更新処理 → 待たされている → 実行時間の長い順 */
function rank(s: SessionRow): number {
    if (s.isHeadBlocker) return 0;
    if (s.requestsSchemaMod) return 1;
    if (s.blockingSpid !== null) return 2;
    return 3;
}

function sortSessions(rows: SessionRow[]): SessionRow[] {
    return [...rows].sort(
        (a, b) =>
            rank(a) - rank(b) ||
            b.blockedCount - a.blockedCount ||
            (b.elapsedMs ?? -1) - (a.elapsedMs ?? -1) ||
            a.spid - b.spid,
    );
}

function rowClass(s: SessionRow): string {
    if (s.isHeadBlocker) return 'row-head-blocker';
    if (s.requestsSchemaMod) return 'row-update-waiting';
    if (s.overLongRunning) return 'row-long-running';
    if (s.blockingSpid !== null) return 'row-blocked';
    return '';
}

export default function SessionsPage() {
    const [paused, setPaused] = useState(false);
    const [target, setTarget] = useState<SessionRow | null>(null);
    const [notice, setNotice] = useState<string | null>(null);
    // ダイアログを開いている間は一覧を入れ替えない（対象の行が動かないように）
    const { data, error, loading, updatedAt, reload } = usePolling(api.sessions, REFRESH_MS, paused || target !== null);
    const rows = useMemo(() => sortSessions(data ?? []), [data]);

    const headBlockers = rows.filter((r) => r.isHeadBlocker).length;
    const updateWaiting = rows.filter((r) => r.requestsSchemaMod).length;

    return (
        <section>
            <div className="toolbar">
                <h2 className="page-title">セッション一覧</h2>
                <span className="muted">監視対象 DB を使っているユーザーセッション（10 秒ごとに自動更新）</span>
                <span className="spacer" />
                <span className="muted small">
                    {updatedAt ? `最終更新 ${updatedAt.toLocaleTimeString('ja-JP', { timeZone: 'Asia/Tokyo' })}` : ''}
                    {loading && ' 更新中…'}
                </span>
                <button type="button" className="button" onClick={() => setPaused(!paused)} aria-pressed={paused}>
                    {paused ? '自動更新を再開' : '自動更新を一時停止'}
                </button>
                <button type="button" className="button" onClick={reload} disabled={loading}>
                    今すぐ更新
                </button>
            </div>

            {notice && (
                <div className="alert alert-success" role="status">
                    {notice}
                    <button type="button" className="link-button" onClick={() => setNotice(null)}>
                        閉じる
                    </button>
                </div>
            )}
            {error && (
                <div className="alert alert-danger" role="alert">
                    {error}
                </div>
            )}

            {data && (
                <p className="summary">
                    {rows.length} セッション
                    {headBlockers > 0 && <span className="badge badge-danger">ブロック元 {headBlockers}</span>}
                    {updateWaiting > 0 && <span className="badge badge-update">待たされている更新処理 {updateWaiting}</span>}
                </p>
            )}

            <div className="table-wrap">
                <table className="table sessions">
                    <thead>
                        <tr>
                            <th>spid</th>
                            <th>印</th>
                            <th>ログイン / ホスト / アプリ</th>
                            <th>状態</th>
                            <th>実行時間</th>
                            <th>待機種別</th>
                            <th>ブロック元</th>
                            <th>Tran</th>
                            <th>SQL</th>
                            <th>
                                <span className="visually-hidden">操作</span>
                            </th>
                        </tr>
                    </thead>
                    <tbody>
                        {rows.map((s) => (
                            <tr key={`${s.spid}-${s.loginTime}`} className={rowClass(s)}>
                                <td className="num strong">{s.spid}</td>
                                <td>
                                    <div className="marks">
                                    {s.isHeadBlocker && <span className="badge badge-danger">ブロック元（{s.blockedCount} 件待ち）</span>}
                                    {s.requestsSchemaMod && <span className="badge badge-update">待たされている更新処理</span>}
                                    {s.hasWriteActivity && <span className="badge badge-writer">書き込み中</span>}
                                    {s.overLongRunning && <span className="badge badge-caution">長時間実行</span>}
                                    </div>
                                </td>
                                <td>
                                    <div>{s.loginName ?? '—'}</div>
                                    <div className="muted small">{s.hostName ?? '—'}</div>
                                    <div className="muted small">{s.programName ?? '—'}</div>
                                </td>
                                <td>{s.status}</td>
                                <td className="num">
                                    {fmtDuration(s.elapsedMs)}
                                    {s.requestStart && <div className="muted small">{fmtDateTime(s.requestStart)} 開始</div>}
                                </td>
                                <td>
                                    {s.waitType ?? '—'}
                                    {s.waitResource && <div className="muted small wrap">{s.waitResource}</div>}
                                </td>
                                <td className="num">{s.blockingSpid ?? '—'}</td>
                                <td className="num">{s.openTranCount}</td>
                                <td className="sql-cell">
                                    <SqlText sql={s.sqlText} preview={120} />
                                </td>
                                <td>
                                    <button type="button" className="button button-danger button-small" onClick={() => setTarget(s)}>
                                        切断
                                    </button>
                                </td>
                            </tr>
                        ))}
                        {data && rows.length === 0 && (
                            <tr>
                                <td colSpan={10} className="empty">
                                    監視対象 DB を使っているユーザーセッションはありません。
                                </td>
                            </tr>
                        )}
                    </tbody>
                </table>
            </div>

            {target && (
                <KillDialog
                    session={target}
                    onClose={() => setTarget(null)}
                    onKilled={(message) => {
                        setTarget(null);
                        setNotice(message);
                        reload();
                    }}
                />
            )}
        </section>
    );
}
