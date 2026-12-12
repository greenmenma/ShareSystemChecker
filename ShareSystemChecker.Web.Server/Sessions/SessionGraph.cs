namespace ShareSystemChecker.Web.Server.Sessions;

/// <summary>セッション一覧に、待たせている数・head blocker・長時間実行の印を付ける。</summary>
public static class SessionGraph
{
    public static IReadOnlyList<SessionRow> Annotate(IReadOnlyList<SessionRow> rows, int longRunningMinutes)
    {
        // 待たせている側 spid → 直接待たされている spid の一覧（自分自身を待つ並列クエリは除く）
        var children = new Dictionary<int, List<int>>();
        foreach (var r in rows)
        {
            if (IsBlockedByOther(r))
            {
                if (!children.TryGetValue(r.BlockingSpid!.Value, out var list))
                    children[r.BlockingSpid.Value] = list = [];
                list.Add(r.Spid);
            }
        }

        var longMs = (long)longRunningMinutes * 60_000;
        var result = new List<SessionRow>(rows.Count);
        foreach (var r in rows)
        {
            var count = CountTransitivelyBlocked(r.Spid, children);
            result.Add(r with
            {
                BlockedCount = count,
                IsHeadBlocker = children.ContainsKey(r.Spid) && count > 0 && !IsBlockedByOther(r),
                OverLongRunning = longRunningMinutes > 0 && r.ElapsedMs is { } ms && ms >= longMs,
            });
        }
        return result;
    }

    private static bool IsBlockedByOther(SessionRow r) => r.BlockingSpid is > 0 && r.BlockingSpid != r.Spid;

    /// <summary>root が連鎖で待たせている spid の数（重複なし・自分自身は数えない・循環しても止まる）。</summary>
    private static int CountTransitivelyBlocked(int root, Dictionary<int, List<int>> children)
    {
        var visited = new HashSet<int> { root };
        var queue = new Queue<int>();
        queue.Enqueue(root);
        var count = 0;
        while (queue.Count > 0)
        {
            if (!children.TryGetValue(queue.Dequeue(), out var list)) continue;
            foreach (var child in list)
            {
                if (!visited.Add(child)) continue;
                count++;
                queue.Enqueue(child);
            }
        }
        return count;
    }
}
