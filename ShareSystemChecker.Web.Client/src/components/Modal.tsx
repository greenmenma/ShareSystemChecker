import { useEffect, useId, useRef, type ReactNode } from 'react';

interface Props {
    title: string;
    /** 閉じた（Esc・閉じるボタンを含む）ときに呼ぶ。親はこれで表示をやめる */
    onClose: () => void;
    children: ReactNode;
    /** ダイアログ下部のボタン群 */
    footer?: ReactNode;
    wide?: boolean;
    /** 危険な操作の確認（枠を赤くする） */
    danger?: boolean;
}

/**
 * ネイティブの <dialog> を showModal() で開くモーダル。
 * フォーカスの閉じ込め・Esc で閉じる・背景の操作無効化はブラウザーに任せる。
 */
export default function Modal({ title, onClose, children, footer, wide, danger }: Props) {
    const ref = useRef<HTMLDialogElement>(null);
    const titleId = useId();
    const onCloseRef = useRef(onClose);
    onCloseRef.current = onClose;

    useEffect(() => {
        const dialog = ref.current;
        if (!dialog) return;
        if (!dialog.open) dialog.showModal();
        // close イベントは非同期に届くため、開き直した後に届いた古いイベント（StrictMode の再実行など）は無視する
        const handleClose = () => {
            if (!dialog.open) onCloseRef.current();
        };
        dialog.addEventListener('close', handleClose);
        return () => {
            dialog.removeEventListener('close', handleClose);
            if (dialog.open) dialog.close();
        };
    }, []);

    return (
        <dialog ref={ref} aria-labelledby={titleId} className={`modal${wide ? ' modal-wide' : ''}${danger ? ' modal-danger' : ''}`}>
            <header className="modal-header">
                <h1 id={titleId}>{title}</h1>
                <button type="button" className="icon-button" aria-label="閉じる" onClick={() => ref.current?.close()}>
                    ×
                </button>
            </header>
            <div className="modal-body">{children}</div>
            {footer && <footer className="modal-footer">{footer}</footer>}
        </dialog>
    );
}
