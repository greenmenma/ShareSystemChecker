import { fmtDateTime, fmtDuration } from '../format';
import type { Incident } from '../types';
import KindBadge from './KindBadge';

interface Props {
    incidents: Incident[];
    emptyText: string;
}

const kindRowClass = { LongRunning: 'row-caution', Blocking: 'row-warning', UpdateBlocked: 'row-danger' } as const;

/** インシデントの一覧。行のリンクで詳細（#incidents/{id}）を開く */
export default function IncidentTable({ incidents, emptyText }: Props) {
    return (
        <div className="table-wrap">
            <table className="table">
                <thead>
                    <tr>
                        <th>区分</th>
                        <th>開始</th>
                        <th>最終検出</th>
                        <th>状態</th>
                        <th>最大の待機・実行時間</th>
                        <th>待たせている数</th>
                        <th>spid / ログイン / ホスト</th>
                        <th>通知</th>
                        <th>
                            <span className="visually-hidden">詳細</span>
                        </th>
                    </tr>
                </thead>
                <tbody>
                    {incidents.map((i) => (
                        <tr key={i.id} className={kindRowClass[i.kind]}>
                            <td className="nowrap">
                                <KindBadge kind={i.kind} />
                            </td>
                            <td className="nowrap">{fmtDateTime(i.startedAtUtc)}</td>
                            <td className="nowrap">{fmtDateTime(i.lastSeenAtUtc)}</td>
                            <td className="nowrap">{i.endedAtUtc ? <span className="muted">終了 {fmtDateTime(i.endedAtUtc)}</span> : <strong>進行中</strong>}</td>
                            <td className="num">{fmtDuration(i.maxDurationMs)}</td>
                            <td className="num">{i.kind === 'LongRunning' ? '—' : i.maxBlockedCount}</td>
                            <td>
                                <div>
                                    <span className="strong">{i.spid}</span> {i.loginName ?? '—'}
                                </div>
                                <div className="muted small">{i.hostName ?? '—'}</div>
                            </td>
                            <td>{i.notifyCount > 0 ? `${i.notifyCount} 回` : <span className="muted">なし</span>}</td>
                            <td>
                                <a href={`#incidents/${i.id}`}>詳細</a>
                            </td>
                        </tr>
                    ))}
                    {incidents.length === 0 && (
                        <tr>
                            <td colSpan={9} className="empty">
                                {emptyText}
                            </td>
                        </tr>
                    )}
                </tbody>
            </table>
        </div>
    );
}
