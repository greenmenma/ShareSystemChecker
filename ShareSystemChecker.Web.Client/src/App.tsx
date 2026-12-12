import { useEffect, useState } from 'react';
import { api } from './api';
import DashboardPage from './pages/DashboardPage';
import IncidentsPage from './pages/IncidentsPage';
import MonitorPage from './pages/MonitorPage';
import OperationsPage from './pages/OperationsPage';
import SessionsPage from './pages/SessionsPage';

type Tab = 'dashboard' | 'sessions' | 'incidents' | 'operations' | 'monitor';

const tabs: { id: Tab; label: string }[] = [
    { id: 'dashboard', label: 'ダッシュボード' },
    { id: 'sessions', label: 'セッション一覧' },
    { id: 'incidents', label: '検出履歴' },
    { id: 'operations', label: '操作ログ' },
    { id: 'monitor', label: '監視設定' },
];

interface Route {
    tab: Tab;
    /** #incidents/{id} の id */
    incidentId: number | null;
}

// ルーターは使わず、location.hash（#sessions、#incidents/123 など）でタブを切り替える
function parseHash(hash: string): Route {
    const [name, param] = hash.replace(/^#/, '').split('/');
    const tab = tabs.some((t) => t.id === name) ? (name as Tab) : 'dashboard';
    const id = tab === 'incidents' && param && /^\d+$/.test(param) ? Number(param) : null;
    return { tab, incidentId: id };
}

export default function App() {
    const [route, setRoute] = useState(() => parseHash(location.hash));
    const [user, setUser] = useState<string | null>(null);

    useEffect(() => {
        const onHash = () => setRoute(parseHash(location.hash));
        window.addEventListener('hashchange', onHash);
        return () => window.removeEventListener('hashchange', onHash);
    }, []);

    useEffect(() => {
        api.status().then((s) => setUser(s.user), () => undefined);
    }, []);

    return (
        <>
            <header className="app-header">
                <div>
                    <h1 className="app-title">SQL Server ブロッキング監視</h1>
                    <span className="app-sub">ShareSystemChecker</span>
                </div>
                {user && <span className="user">{user}</span>}
            </header>
            <nav className="tabs" aria-label="画面">
                {tabs.map((t) => (
                    <a key={t.id} href={`#${t.id}`} className={`tab${route.tab === t.id ? ' active' : ''}`}
                        aria-current={route.tab === t.id ? 'page' : undefined}>
                        {t.label}
                    </a>
                ))}
            </nav>
            <main className="content">
                {route.tab === 'dashboard' && <DashboardPage />}
                {route.tab === 'sessions' && <SessionsPage />}
                {route.tab === 'incidents' && (
                    <IncidentsPage selectedId={route.incidentId} onCloseDetail={() => (location.hash = '#incidents')} />
                )}
                {route.tab === 'operations' && <OperationsPage />}
                {route.tab === 'monitor' && <MonitorPage />}
            </main>
        </>
    );
}
