using ShareSystemChecker.Batch.Incidents;

namespace ShareSystemChecker.Batch.Workers;

/// <summary>
/// 各ワーカーが Apply に渡す open インシデントを自分の担当区分だけに絞る（純粋ロジック）。
/// 担当外を渡すと、検出に現れないため「見えなくなった」と判断されて閉じられてしまう。
/// </summary>
public static class IncidentScope
{
    public static IReadOnlyList<Incident> ForLongRunning(IEnumerable<Incident> open) =>
        open.Where(i => i.Kind == IncidentKind.LongRunning).ToList();

    public static IReadOnlyList<Incident> ForBlocking(IEnumerable<Incident> open) =>
        open.Where(i => i.Kind is IncidentKind.Blocking or IncidentKind.UpdateBlocked).ToList();
}
