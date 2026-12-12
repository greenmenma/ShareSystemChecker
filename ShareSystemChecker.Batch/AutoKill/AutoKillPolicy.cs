using ShareSystemChecker.Batch.Incidents;
using ShareSystemChecker.Batch.Sql;

namespace ShareSystemChecker.Batch.AutoKill;

/// <summary>自動切断の判定結果。Kill=false のときも理由を持つ。</summary>
public sealed record AutoKillDecision(bool Kill, string Reason);

/// <summary>
/// 自動切断してよいかの判定。誤って別のセッションを切らないことを最優先にし、
/// 全条件を満たしたときだけ Kill=true にする。
/// </summary>
public static class AutoKillPolicy
{
    // 時刻の一致は 1 秒以内の差を同一とみなす（lastbatchstarted と last_request_start_time の精度差）
    private static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(1);

    private static bool Same(DateTime a, DateTime b) => (a - b).Duration() <= Tolerance;

    public static AutoKillDecision Decide(Incident i, LiveSessionState? live, AutoKillOptions o, DateTime nowUtc)
    {
        if (!o.Enabled) return new(false, "自動切断は無効です");
        if (i.Kind != IncidentKind.UpdateBlocked) return new(false, "更新停止（Sch-M 待ち）のインシデントではありません");
        if (i.EndedAtUtc != null) return new(false, "インシデントは既に終了しています");
        if (i.MaxDurationMs < (long)o.MinBlockedSeconds * 1000)
            return new(false, $"ブロック継続が {o.MinBlockedSeconds} 秒未満です");
        if (live is null) return new(false, "セッションが既に存在しないか、監視対象 DB を使っていません");
        if (live.Spid != i.Spid) return new(false, "spid が一致しません");

        // 同一性の確認（spid の再利用で別セッションを切らないため）
        if (i.RequestStart is not { } reqStart || live.LastRequestStart is not { } liveStart)
            return new(false, "同一性を確認できない（リクエスト開始時刻がありません）");
        if (!Same(reqStart, liveStart))
            return new(false, "リクエスト開始時刻が一致しません（spid が再利用された可能性）");
        if (i.LoginTime is { } lt && !Same(lt, live.LoginTime))
            return new(false, "ログイン時刻が一致しません（spid が再利用された可能性）");

        if (live.HasWriteActivity) return new(false, "書き込み中の可能性があるため切断しません");
        if (!live.IsBlockingSchemaModWaiter) return new(false, "現在は Sch-M 待ちを妨げていません");
        // ログイン名が不明なら除外判定ができないため、切らない
        if (string.IsNullOrEmpty(i.LoginName)) return new(false, "ログイン名が不明なため除外判定できません");
        if (o.ExcludeLogins.Any(x => string.Equals(x, i.LoginName, StringComparison.OrdinalIgnoreCase)))
            return new(false, $"除外ログイン（{i.LoginName}）です");

        return new(true, $"読み取り専用のセッションが Sch-M 待ちを {o.MinBlockedSeconds} 秒以上妨げているため自動切断");
    }
}
