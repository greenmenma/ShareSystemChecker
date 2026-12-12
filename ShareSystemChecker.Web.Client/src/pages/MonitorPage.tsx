import { useState } from 'react';
import { api, errorMessage } from '../api';
import Modal from '../components/Modal';
import { kindLabel } from '../format';
import type { BatchSettings, MonitorStatus } from '../types';
import { usePolling } from '../usePolling';
import { BatchCard, MonitorCard } from './DashboardPage';

type Action = 'enable' | 'disable';

export default function MonitorPage() {
    const { data, error, reload, updatedAt } = usePolling(api.status, null);
    const [confirm, setConfirm] = useState<Action | null>(null);
    const [busy, setBusy] = useState(false);
    const [result, setResult] = useState<{ ok: boolean; text: string } | null>(null);
    // 有効化・無効化の直後は、その応答の状態を表示する（status の再取得を待たない）
    const [latest, setLatest] = useState<{ status: MonitorStatus; at: Date } | null>(null);

    async function run(action: Action) {
        setConfirm(null);
        setBusy(true);
        setResult(null);
        try {
            const status = action === 'enable' ? await api.enableMonitor() : await api.disableMonitor();
            setLatest({ status, at: new Date() });
            const done = action === 'enable' ? '監視を有効化しました。' : '監視を無効化しました。';
            setResult({ ok: !status.message, text: status.message ? `${done}${status.message}` : done });
            reload();
        } catch (e) {
            setResult({ ok: false, text: errorMessage(e) });
        } finally {
            setBusy(false);
        }
    }

    const monitor = latest && (!updatedAt || latest.at > updatedAt) ? latest.status : data?.monitor;

    return (
        <section>
            <div className="toolbar">
                <h2 className="page-title">監視設定</h2>
            </div>
            {error && (
                <div className="alert alert-danger" role="alert">
                    {error}
                </div>
            )}

            <div className="card">
                <h3>ブロッキング監視の有効化・無効化</h3>
                <p>
                  ［監視を有効化］は、SQL Server の <code>blocked process threshold</code> を設定し、拡張イベントのセッション
                  （<code>ShareSystemChecker_Blocking</code>）を作成・開始します。元の閾値は記録し、［監視を無効化］で元に戻します。
                  何度押しても同じ結果になります。
                </p>
                <div className="button-row">
                    <button type="button" className="button button-primary" disabled={busy} onClick={() => setConfirm('enable')}>
                        監視を有効化
                    </button>
                    <button type="button" className="button" disabled={busy} onClick={() => setConfirm('disable')}>
                        監視を無効化
                    </button>
                    {busy && <span className="muted">実行中…</span>}
                </div>
                {result && (
                    <div className={`alert ${result.ok ? 'alert-success' : 'alert-danger'}`} role={result.ok ? 'status' : 'alert'}>
                        {result.text}
                    </div>
                )}
            </div>

            {monitor && data && (
                <div className="cards">
                    <MonitorCard monitor={monitor} />
                    <BatchCard batch={data.batch} />
                </div>
            )}
            {monitor?.xeFilePath && (
                <p className="muted small">
                    拡張イベントのファイル：<code>{monitor.xeFilePath}</code>
                </p>
            )}

            {data && <BatchSettingsCard settings={data.batch?.settings ?? null} />}

            {confirm && (
                <Modal
                    title={confirm === 'enable' ? '監視を有効化しますか？' : '監視を無効化しますか？'}
                    onClose={() => setConfirm(null)}
                    footer={
                        <>
                            <button type="button" className="button" onClick={() => setConfirm(null)} autoFocus>
                                キャンセル
                            </button>
                            <button type="button" className="button button-primary" onClick={() => void run(confirm)}>
                                {confirm === 'enable' ? '有効化する' : '無効化する'}
                            </button>
                        </>
                    }
                >
                    {confirm === 'enable' ? (
                        <p>
                            SQL Server のサーバー全体の設定（blocked process threshold）を変更し、拡張イベントのセッションを作成・開始します。
                        </p>
                    ) : (
                        <p>
                            拡張イベントのセッションを停止・削除し、blocked process threshold を有効化前の値に戻します。
                            無効化している間はブロッキングを検出できません（長時間実行の検出は続きます）。
                        </p>
                    )}
                </Modal>
            )}
        </section>
    );
}

function onOff(v: boolean | undefined): string {
    return v === undefined ? '—' : v ? '有効' : '無効';
}

function num(v: number | undefined, unit: string): string {
    return v === undefined ? '—' : `${v} ${unit}`;
}

/** Batch がハートビートで書いた設定値（表示のみ。変更は Batch の appsettings.json） */
function BatchSettingsCard({ settings }: { settings: BatchSettings | null }) {
    if (!settings) {
        return (
            <div className="card">
                <h3>Batch の設定</h3>
                <p className="muted">Batch の設定値はまだ記録されていません。</p>
            </div>
        );
    }
    const { monitor: m = {}, mail = {}, autoKill = {} } = settings;
    return (
        <div className="card">
            <h3>Batch の設定（表示のみ。変更は Batch の appsettings.json）</h3>
            <div className="settings-grid">
                <dl className="kv">
                    <dt>監視対象 DB</dt>
                    <dd>{m.databaseName || '—'}</dd>
                    <dt>blocked process threshold</dt>
                    <dd>{num(m.blockedProcessThresholdSeconds, '秒')}</dd>
                    <dt>長時間実行とみなす時間</dt>
                    <dd>{num(m.longRunningMinutes, '分')}</dd>
                    <dt>拡張イベントの読み取り間隔</dt>
                    <dd>{num(m.xePollSeconds, '秒')}</dd>
                    <dt>長時間実行の確認間隔</dt>
                    <dd>{num(m.longRunningPollSeconds, '秒')}</dd>
                    <dt>インシデントを終了とみなす時間</dt>
                    <dd>{num(m.incidentCloseMinutes, '分')}</dd>
                </dl>
                <dl className="kv">
                    <dt>メール通知の対象</dt>
                    <dd>{mail.notifyKinds?.length ? mail.notifyKinds.map((k) => kindLabel[k] ?? k).join('、') : 'なし'}</dd>
                    <dt>再送の抑止時間</dt>
                    <dd>{num(mail.suppressMinutes, '分')}</dd>
                    <dt>SMTP サーバー</dt>
                    <dd>{mail.host ? `${mail.host}:${mail.port ?? ''}${mail.useStartTls ? '（STARTTLS）' : ''}` : '—'}</dd>
                    <dt>差出人</dt>
                    <dd>{mail.from || '—'}</dd>
                    <dt>宛先</dt>
                    <dd>{mail.to?.length ? mail.to.join('、') : '—'}</dd>
                </dl>
                <dl className="kv">
                    <dt>自動切断</dt>
                    <dd className={autoKill.enabled ? 'status-warn' : ''}>{onOff(autoKill.enabled)}</dd>
                    <dt>自動切断までの待機時間</dt>
                    <dd>{num(autoKill.minBlockedSeconds, '秒')}</dd>
                    <dt>自動切断の除外ログイン</dt>
                    <dd>{autoKill.excludeLogins?.length ? autoKill.excludeLogins.join('、') : 'なし'}</dd>
                </dl>
            </div>
        </div>
    );
}
