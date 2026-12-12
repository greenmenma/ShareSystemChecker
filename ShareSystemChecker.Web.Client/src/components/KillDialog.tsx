import { useId, useState } from 'react';
import { api, errorMessage } from '../api';
import { fmtDateTime, fmtDuration } from '../format';
import type { KillResponse, SessionRow } from '../types';
import Modal from './Modal';
import SqlText from './SqlText';

interface Props {
    session: SessionRow;
    onClose: () => void;
    /** 切断に成功した（一覧を更新する） */
    onKilled: (message: string) => void;
}

/**
 * 切断の確認ダイアログ。書き込み中・Sch-M 要求中のセッションは赤い警告と確認チェックを必須にする
 * （サーバー側でも ConfirmWriter がなければ拒否する）。
 */
export default function KillDialog({ session: s, onClose, onKilled }: Props) {
    const [reason, setReason] = useState('');
    const [confirmWriter, setConfirmWriter] = useState(false);
    const [busy, setBusy] = useState(false);
    const [result, setResult] = useState<KillResponse | null>(null);
    const [error, setError] = useState<string | null>(null);
    // 表示後に書き込みを始めた場合はサーバーが NeedsWriterConfirm を返すので、その後は確認を必須にする
    const [serverSaysWriter, setServerSaysWriter] = useState(false);
    const reasonId = useId();

    const isWriter = s.hasWriteActivity || s.requestsSchemaMod || serverSaysWriter;
    const canSubmit = !busy && (!isWriter || confirmWriter);

    async function submit() {
        setBusy(true);
        setError(null);
        setResult(null);
        try {
            const res = await api.kill(s.spid, {
                // 一覧で受け取ったログイン時刻をそのまま返す（spid の再利用をサーバーで検出する）
                loginTime: s.loginTime,
                confirmWriter: isWriter && confirmWriter,
                reason: reason.trim() || null,
            });
            if (res.result === 'Ok') {
                onKilled(res.message);
                return;
            }
            if (res.result === 'NeedsWriterConfirm') setServerSaysWriter(true);
            setResult(res);
        } catch (e) {
            setError(errorMessage(e));
        } finally {
            setBusy(false);
        }
    }

    return (
        <Modal
            title={`spid ${s.spid} を切断しますか？`}
            onClose={onClose}
            wide
            danger={isWriter}
            footer={
                <>
                    <button type="button" className="button" onClick={onClose} autoFocus>
                        キャンセル
                    </button>
                    <button type="button" className="button button-danger" onClick={submit} disabled={!canSubmit}>
                        {busy ? '切断中…' : '切断する'}
                    </button>
                </>
            }
        >
            {isWriter && (
                <div className="alert alert-danger" role="alert">
                    <strong>このセッションは更新処理の可能性があります。</strong>
                    <ul>
                        {s.hasWriteActivity && <li>書き込み、または更新ロックを保持しています（切断するとロールバックされます）。</li>}
                        {s.requestsSchemaMod && <li>スキーマ変更（Sch-M。DROP・ALTER・TRUNCATE など）を要求して待っています。</li>}
                        {serverSaysWriter && !s.hasWriteActivity && !s.requestsSchemaMod && (
                            <li>一覧の表示後に書き込みを始めました。</li>
                        )}
                    </ul>
                    通常は、更新を止めている参照側（head blocker）を切断してください。
                </div>
            )}

            <dl className="kv">
                <dt>spid</dt>
                <dd>{s.spid}</dd>
                <dt>ログイン</dt>
                <dd>{s.loginName ?? '—'}</dd>
                <dt>ホスト</dt>
                <dd>{s.hostName ?? '—'}</dd>
                <dt>アプリ</dt>
                <dd>{s.programName ?? '—'}</dd>
                <dt>ログイン時刻</dt>
                <dd>{fmtDateTime(s.loginTime)}</dd>
                <dt>状態</dt>
                <dd>
                    {s.status}
                    {s.elapsedMs !== null && `（実行 ${fmtDuration(s.elapsedMs)}）`}
                </dd>
                <dt>待たせている数</dt>
                <dd>{s.blockedCount > 0 ? `${s.blockedCount} セッション` : 'なし'}</dd>
                <dt>オープントランザクション</dt>
                <dd>{s.openTranCount}</dd>
            </dl>

            <h2 className="section-title">SQL</h2>
            <SqlText sql={s.sqlText} />

            <label htmlFor={reasonId} className="field-label">
                理由（任意。操作ログに残ります）
            </label>
            <textarea id={reasonId} className="input" rows={2} maxLength={1000} value={reason}
                onChange={(e) => setReason(e.target.value)} />

            {isWriter && (
                <label className="check-danger">
                    <input type="checkbox" checked={confirmWriter} onChange={(e) => setConfirmWriter(e.target.checked)} />
                    書き込み中であることを理解して切断する
                </label>
            )}

            {result && (
                <div className="alert alert-warning" role="alert">
                    {result.message}
                </div>
            )}
            {error && (
                <div className="alert alert-danger" role="alert">
                    {error}
                </div>
            )}
        </Modal>
    );
}
