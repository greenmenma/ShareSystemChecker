import { useCallback, useEffect, useState } from 'react';
import { api, errorMessage } from '../api';
import IncidentTable from '../components/IncidentTable';
import KindBadge from '../components/KindBadge';
import Modal from '../components/Modal';
import SqlText from '../components/SqlText';
import { fmtDateTime, fmtDuration, jstDateString, jstDateToUtcIso, kindLabel } from '../format';
import type { Incident, IncidentDetail, IncidentKind } from '../types';

interface Props {
    /** URL（#incidents/{id}）で指定された詳細表示中のインシデント */
    selectedId: number | null;
    onCloseDetail: () => void;
}

export default function IncidentsPage({ selectedId, onCloseDetail }: Props) {
    const [from, setFrom] = useState(jstDateString(7));
    const [to, setTo] = useState(jstDateString(0));
    const [kind, setKind] = useState<IncidentKind | ''>('');
    const [rows, setRows] = useState<Incident[] | null>(null);
    const [error, setError] = useState<string | null>(null);
    const [loading, setLoading] = useState(false);

    const search = useCallback(async () => {
        setLoading(true);
        setError(null);
        try {
            // 終了日はその日の終わりまで（翌日 0 時未満）
            setRows(await api.incidents(jstDateToUtcIso(from), jstDateToUtcIso(to, 1), kind || null));
        } catch (e) {
            setError(errorMessage(e));
        } finally {
            setLoading(false);
        }
    }, [from, to, kind]);

    // 初回だけ自動で検索する（条件の変更は［検索］で反映）
    useEffect(() => void search(), []);

    return (
        <section>
            <div className="toolbar">
                <h2 className="page-title">検出履歴</h2>
            </div>
            <form
                className="filters"
                onSubmit={(e) => {
                    e.preventDefault();
                    void search();
                }}
            >
                <label>
                    開始日（日本時間）
                    <input type="date" className="input" value={from} onChange={(e) => setFrom(e.target.value)} />
                </label>
                <label>
                    終了日
                    <input type="date" className="input" value={to} onChange={(e) => setTo(e.target.value)} />
                </label>
                <label>
                    区分
                    <select className="input" value={kind} onChange={(e) => setKind(e.target.value as IncidentKind | '')}>
                        <option value="">すべて</option>
                        {(Object.keys(kindLabel) as IncidentKind[]).map((k) => (
                            <option key={k} value={k}>
                                {kindLabel[k]}
                            </option>
                        ))}
                    </select>
                </label>
                <button type="submit" className="button button-primary" disabled={loading}>
                    {loading ? '検索中…' : '検索'}
                </button>
            </form>
            {error && (
                <div className="alert alert-danger" role="alert">
                    {error}
                </div>
            )}
            {rows && (
                <>
                    <p className="summary muted">
                        {rows.length} 件（新しい順。最大 500 件）
                    </p>
                    <IncidentTable incidents={rows} emptyText="条件に合うインシデントはありません。" />
                </>
            )}
            {selectedId !== null && <IncidentDetailDialog id={selectedId} onClose={onCloseDetail} />}
        </section>
    );
}

function IncidentDetailDialog({ id, onClose }: { id: number; onClose: () => void }) {
    const [detail, setDetail] = useState<IncidentDetail | null>(null);
    const [error, setError] = useState<string | null>(null);

    useEffect(() => {
        let alive = true;
        api.incident(id)
            .then((d) => alive && setDetail(d))
            .catch((e) => alive && setError(errorMessage(e)));
        return () => {
            alive = false;
        };
    }, [id]);

    const i = detail?.incident;
    const isBlocking = i && i.kind !== 'LongRunning';

    return (
        <Modal title={`インシデント ${id}`} onClose={onClose} wide>
            {error && (
                <div className="alert alert-danger" role="alert">
                    {error}
                </div>
            )}
            {!detail && !error && <p className="muted">読み込み中…</p>}
            {detail && i && (
                <>
                    <p>
                        <KindBadge kind={i.kind} /> {i.endedAtUtc ? '終了' : <strong>進行中</strong>}
                    </p>
                    <dl className="kv">
                        <dt>開始</dt>
                        <dd>{fmtDateTime(i.startedAtUtc)}</dd>
                        <dt>最終検出</dt>
                        <dd>{fmtDateTime(i.lastSeenAtUtc)}</dd>
                        <dt>終了</dt>
                        <dd>{fmtDateTime(i.endedAtUtc)}</dd>
                        <dt>{isBlocking ? '最大待機時間' : '最大実行時間'}</dt>
                        <dd>{fmtDuration(i.maxDurationMs)}</dd>
                        {isBlocking && (
                            <>
                                <dt>待たせている数（最大）</dt>
                                <dd>{i.maxBlockedCount}</dd>
                            </>
                        )}
                        <dt>{isBlocking ? 'ブロック元 spid' : 'spid'}</dt>
                        <dd>{i.spid}</dd>
                        <dt>ログイン</dt>
                        <dd>{i.loginName ?? '—'}</dd>
                        <dt>ホスト</dt>
                        <dd>{i.hostName ?? '—'}</dd>
                        <dt>アプリ</dt>
                        <dd>{i.programName ?? '—'}</dd>
                        <dt>ログイン時刻</dt>
                        <dd>{fmtDateTime(i.loginTime)}</dd>
                        <dt>リクエスト開始</dt>
                        <dd>{fmtDateTime(i.requestStart)}</dd>
                        <dt>最終通知</dt>
                        <dd>
                            {fmtDateTime(i.lastNotifiedAtUtc)}（{i.notifyCount} 回）
                        </dd>
                    </dl>

                    <h2 className="section-title">{isBlocking ? '待たせている側の SQL' : '実行中の SQL'}</h2>
                    <SqlText sql={i.sqlText} />
                    {isBlocking && (
                        <>
                            <h2 className="section-title">待たされている側の SQL</h2>
                            <SqlText sql={i.blockedSqlText} />
                        </>
                    )}

                    {isBlocking && (
                        <>
                            <h2 className="section-title">拡張イベント（{detail.events.length} 件）</h2>
                            {detail.events.length === 0 && <p className="muted">記録された拡張イベントはありません。</p>}
                            {detail.events.map((ev) => (
                                <details key={ev.id} className="event">
                                    <summary>
                                        {fmtDateTime(ev.eventTimeUtc)}　spid {ev.blockedSpid ?? '—'} が spid {ev.blockingSpid ?? '—'} を待機
                                        {ev.monitorLoop !== null && <span className="muted small">（monitorLoop {ev.monitorLoop}）</span>}
                                    </summary>
                                    <pre className="sql xml">{ev.eventXml}</pre>
                                </details>
                            ))}
                        </>
                    )}

                    <h2 className="section-title">通知の送信履歴</h2>
                    {detail.mails.length === 0 ? (
                        <p className="muted">送信履歴はありません。</p>
                    ) : (
                        <div className="table-wrap">
                            <table className="table">
                                <thead>
                                    <tr>
                                        <th>日時</th>
                                        <th>結果</th>
                                        <th>件名</th>
                                        <th>宛先</th>
                                    </tr>
                                </thead>
                                <tbody>
                                    {detail.mails.map((m) => (
                                        <tr key={m.id} className={m.succeeded ? '' : 'row-danger'}>
                                            <td>{fmtDateTime(m.atUtc)}</td>
                                            <td>
                                                {m.succeeded ? (
                                                    <span className="status-ok">送信</span>
                                                ) : (
                                                    <span className="status-ng">失敗：{m.error ?? '—'}</span>
                                                )}
                                            </td>
                                            <td>{m.subject}</td>
                                            <td className="wrap">{m.toAddresses}</td>
                                        </tr>
                                    ))}
                                </tbody>
                            </table>
                        </div>
                    )}
                </>
            )}
        </Modal>
    );
}
