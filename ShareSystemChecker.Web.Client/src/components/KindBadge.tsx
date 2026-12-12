import { kindLabel } from '../format';
import type { IncidentKind } from '../types';

const kindClass: Record<IncidentKind, string> = {
    LongRunning: 'badge-caution',
    Blocking: 'badge-warning',
    UpdateBlocked: 'badge-danger',
};

/** インシデントの区分（注意・警告・警告（更新停止））の色付きバッジ */
export default function KindBadge({ kind }: { kind: IncidentKind }) {
    return <span className={`badge ${kindClass[kind]}`}>{kindLabel[kind]}</span>;
}
