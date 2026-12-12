import { useCallback, useEffect, useState } from 'react';
import { api, errorMessage } from '../api';
import SqlText from '../components/SqlText';
import { actionLabel, fmtDateTime, jstDateString, jstDateToUtcIso } from '../format';
import type { OperationLog } from '../types';

export default function OperationsPage() {
    const [from, setFrom] = useState(jstDateString(30));
    const [to, setTo] = useState(jstDateString(0));
    const [rows, setRows] = useState<OperationLog[] | null>(null);
    const [error, setError] = useState<string | null>(null);
    const [loading, setLoading] = useState(false);

    const search = useCallback(async () => {
        setLoading(true);
        setError(null);
        try {
            setRows(await api.operations(jstDateToUtcIso(from), jstDateToUtcIso(to, 1)));
        } catch (e) {
            setError(errorMessage(e));
        } finally {
            setLoading(false);
        }
    }, [from, to]);

    // 初回だけ自動で検索する（条件の変更は［検索］で反映）
    useEffect(() => void search(), []);

    return (
        <section>
            <div className="toolbar">
                <h2 className="page-title">操作ログ</h2>
                <span className="muted">切断（手動・自動）と監視の有効化／無効化</span>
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
                    <p className="summary muted">{rows.length} 件（新しい順。最大 500 件）</p>
                    <div className="table-wrap">
                        <table className="table">
                            <thead>
                                <tr>
                                    <th>日時</th>
                                    <th>操作者</th>
                                    <th>操作</th>
                                    <th>結果</th>
                                    <th>対象</th>
                                    <th>理由</th>
                                    <th>詳細</th>
                                </tr>
                            </thead>
                            <tbody>
                                {rows.map((r) => (
                                    <tr key={r.id} className={r.succeeded ? '' : 'row-danger'}>
                                        <td className="nowrap">{fmtDateTime(r.atUtc)}</td>
                                        <td>{r.userName}</td>
                                        <td className="nowrap">{actionLabel[r.action] ?? r.action}</td>
                                        <td className="nowrap">
                                            {r.succeeded ? <span className="status-ok">成功</span> : <span className="status-ng">失敗・中止</span>}
                                        </td>
                                        <td>
                                            {r.spid !== null ? (
                                                <>
                                                    <div>
                                                        spid <span className="strong">{r.spid}</span> {r.targetLogin ?? ''}
                                                    </div>
                                                    {r.targetHost && <div className="muted small">{r.targetHost}</div>}
                                                    {r.targetSql && <SqlText sql={r.targetSql} preview={80} />}
                                                </>
                                            ) : (
                                                <span className="muted">—</span>
                                            )}
                                        </td>
                                        <td className="wrap">{r.reason ?? <span className="muted">—</span>}</td>
                                        <td className="wrap">{r.detail ?? <span className="muted">—</span>}</td>
                                    </tr>
                                ))}
                                {rows.length === 0 && (
                                    <tr>
                                        <td colSpan={7} className="empty">
                                            条件に合う操作ログはありません。
                                        </td>
                                    </tr>
                                )}
                            </tbody>
                        </table>
                    </div>
                </>
            )}
        </section>
    );
}
