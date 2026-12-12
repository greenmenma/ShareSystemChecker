import { useState } from 'react';

interface Props {
    sql: string | null | undefined;
    /** 一覧での省略表示の文字数（省略しないときは指定しない） */
    preview?: number;
}

/** SQL の表示。preview を指定すると先頭だけ表示し、クリックで全文を開閉する */
export default function SqlText({ sql, preview }: Props) {
    const [open, setOpen] = useState(false);
    if (!sql) return <span className="muted">—</span>;

    const text = sql.trim();
    if (!preview || text.length <= preview) return <pre className="sql">{text}</pre>;

    return (
        <div className="sql-collapsible">
            <pre className="sql">{open ? text : `${text.slice(0, preview).replace(/\s+/g, ' ')}…`}</pre>
            <button type="button" className="link-button" onClick={() => setOpen(!open)} aria-expanded={open}>
                {open ? '閉じる' : '全文を表示'}
            </button>
        </div>
    );
}
