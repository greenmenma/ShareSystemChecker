import { api } from '../api';
import IncidentTable from '../components/IncidentTable';
import { fmtDateTime } from '../format';
import type { BatchStatus, MonitorStatus } from '../types';
import { usePolling } from '../usePolling';

const REFRESH_MS = 15_000;

export function BatchCard({ batch }: { batch: BatchStatus | null }) {
    return (
        <div className={`card ${batch?.alive ? '' : 'card-danger'}`}>
            <h3>Batch（検出・通知のサービス）</h3>
            {batch ? (
                <dl className="kv">
                    <dt>状態</dt>
                    <dd>
                        {batch.alive ? (
                            <span className="status-ok">稼働中</span>
                        ) : (
                            <span className="status-ng">停止の疑い（2 分以上ハートビートがありません）</span>
                        )}
                    </dd>
                    <dt>最終ハートビート</dt>
                    <dd>{fmtDateTime(batch.heartbeatAtUtc)}</dd>
                    <dt>サーバー</dt>
                    <dd>{batch.hostName ?? '—'}</dd>
                    <dt>バージョン</dt>
                    <dd>{batch.version ?? '—'}</dd>
                </dl>
            ) : (
                <p className="status-ng">Batch のハートビートがまだ記録されていません（サービスが起動していない可能性があります）。</p>
            )}
        </div>
    );
}

export function MonitorCard({ monitor }: { monitor: MonitorStatus }) {
    const active = monitor.sessionExists && monitor.sessionRunning && (monitor.thresholdSeconds ?? 0) > 0;
    return (
        <div className={`card ${active ? '' : 'card-warning'}`}>
            <h3>ブロッキング監視（拡張イベント）</h3>
            <dl className="kv">
                <dt>状態</dt>
                <dd>{active ? <span className="status-ok">有効</span> : <span className="status-warn">無効（ブロッキングを検出できません）</span>}</dd>
                <dt>blocked process threshold</dt>
                <dd>
                    {monitor.thresholdSeconds === null
                        ? '—'
                        : monitor.thresholdSeconds === 0
                            ? '0（無効）'
                            : `${monitor.thresholdSeconds} 秒`}
                </dd>
                <dt>拡張イベントのセッション</dt>
                <dd>{monitor.sessionExists ? (monitor.sessionRunning ? '作成済み・稼働中' : '作成済み・停止中') : 'なし'}</dd>
                <dt>有効化</dt>
                <dd>{monitor.enabledAtUtc ? `${fmtDateTime(monitor.enabledAtUtc)}（${monitor.enabledBy ?? '—'}）` : '—'}</dd>
            </dl>
        </div>
    );
}

export default function DashboardPage() {
    const { data, error, updatedAt } = usePolling(api.status, REFRESH_MS);

    return (
        <section>
            <div className="toolbar">
                <h2 className="page-title">ダッシュボード</h2>
                <span className="spacer" />
                <span className="muted small">
                    {updatedAt ? `最終更新 ${updatedAt.toLocaleTimeString('ja-JP', { timeZone: 'Asia/Tokyo' })}（15 秒ごとに自動更新）` : ''}
                </span>
            </div>
            {error && (
                <div className="alert alert-danger" role="alert">
                    {error}
                </div>
            )}
            {data && (
                <>
                    <div className="cards">
                        <BatchCard batch={data.batch} />
                        <MonitorCard monitor={data.monitor} />
                    </div>
                    <h3 className="section-title">進行中のインシデント</h3>
                    <IncidentTable incidents={data.openIncidents} emptyText="進行中のインシデントはありません。" />
                </>
            )}
        </section>
    );
}
