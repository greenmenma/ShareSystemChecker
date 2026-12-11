namespace ShareSystemChecker.Batch.Detection;

/// <summary>ブロッキング連鎖（head が待たせている全員の集まり）。</summary>
public sealed record BlockingChain(DateTime EventTimeUtc, ProcessInfo Head, int BlockedCount,
    long MaxWaitMs, bool HasSchemaModWait, IReadOnlyList<BlockedProcessReport> Reports);

public static class BlockingChainBuilder
{
    /// <summary>同じ MonitorLoop のレポートを 1 グループとし、head ごとに連鎖を組み立てる。</summary>
    public static IReadOnlyList<BlockingChain> Build(IReadOnlyList<BlockedProcessReport> reports)
    {
        var chains = new List<BlockingChain>();
        foreach (var group in reports.GroupBy(r => r.MonitorLoop))
        {
            var list = group.ToList();
            var blockedSpids = list.Select(r => r.Blocked.Spid).ToHashSet();

            // blocked として現れない blocking spid が head（循環のみのグループは head なしで対象外）
            var heads = list.Where(r => !blockedSpids.Contains(r.Blocking.Spid))
                .GroupBy(r => r.Blocking.Spid);

            foreach (var h in heads)
            {
                // head から逆向きに辿り、推移的に待っている全レポートを集める
                var members = new List<BlockedProcessReport>();
                var visited = new HashSet<int> { h.Key };
                var queue = new Queue<int>();
                queue.Enqueue(h.Key);
                while (queue.Count > 0)
                {
                    var blocking = queue.Dequeue();
                    foreach (var r in list.Where(x => x.Blocking.Spid == blocking))
                    {
                        members.Add(r);
                        if (visited.Add(r.Blocked.Spid)) queue.Enqueue(r.Blocked.Spid);
                    }
                }

                chains.Add(new BlockingChain(
                    members.Max(r => r.EventTimeUtc),
                    h.First().Blocking,
                    members.Select(r => r.Blocked.Spid).Distinct().Count(),
                    members.Max(r => r.Blocked.WaitTimeMs),
                    members.Any(r => r.IsSchemaModWait()),
                    members));
            }
        }
        return chains;
    }
}
