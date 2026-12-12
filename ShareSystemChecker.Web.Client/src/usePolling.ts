import { useCallback, useEffect, useRef, useState } from 'react';
import { errorMessage } from './api';

export interface Polling<T> {
    data: T | undefined;
    error: string | null;
    loading: boolean;
    /** 最後に取得に成功した時刻 */
    updatedAt: Date | null;
    reload: () => void;
}

/**
 * 取得関数を呼び、intervalMs ごとに再取得する（paused のときは止める）。
 * 前回の取得が終わるまで次は呼ばない。失敗しても直前のデータは残し、error に理由を入れる。
 */
export function usePolling<T>(fetcher: () => Promise<T>, intervalMs: number | null, paused = false): Polling<T> {
    const [data, setData] = useState<T>();
    const [error, setError] = useState<string | null>(null);
    const [loading, setLoading] = useState(true);
    const [updatedAt, setUpdatedAt] = useState<Date | null>(null);
    const fetcherRef = useRef(fetcher);
    fetcherRef.current = fetcher;
    const inFlight = useRef(false);
    const mounted = useRef(true);

    const reload = useCallback(async () => {
        if (inFlight.current) return;
        inFlight.current = true;
        setLoading(true);
        try {
            const result = await fetcherRef.current();
            if (!mounted.current) return;
            setData(result);
            setError(null);
            setUpdatedAt(new Date());
        } catch (e) {
            if (mounted.current) setError(errorMessage(e));
        } finally {
            inFlight.current = false;
            if (mounted.current) setLoading(false);
        }
    }, []);

    useEffect(() => {
        mounted.current = true;
        void reload();
        return () => {
            mounted.current = false;
        };
    }, [reload]);

    useEffect(() => {
        if (intervalMs === null || paused) return;
        const id = window.setInterval(() => {
            // 非表示のタブでは更新しない
            if (document.visibilityState === 'visible') void reload();
        }, intervalMs);
        return () => window.clearInterval(id);
    }, [intervalMs, paused, reload]);

    return { data, error, loading, updatedAt, reload: () => void reload() };
}
