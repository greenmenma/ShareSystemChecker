namespace ShareSystemChecker.Web.Server.Sessions;

/// <summary>
/// 監視対象 DB を使っているユーザーセッション 1 件（画面のセッション一覧の 1 行）。
/// LoginTime・RequestStart はサーバーのローカル時刻（DMV の値そのまま）。
/// HasWriteActivity：対象 DB でログを使ったトランザクション、または書き込み系ロック（S/IS/Sch-S/RangeS-S/NL 以外）を保持。
/// RequestsSchemaMod：Sch-M（DDL）を要求して待っている（LCK_M_SCH_M）。
/// </summary>
public sealed record SessionRow(int Spid, string? LoginName, string? HostName, string? ProgramName, DateTime LoginTime,
    string Status, DateTime? RequestStart, long? ElapsedMs, string? WaitType, string? WaitResource, int? BlockingSpid,
    int OpenTranCount, string? CurrentDb, bool HasWriteActivity, bool RequestsSchemaMod, string? SqlText)
{
    /// <summary>このセッションが（連鎖を含めて）待たせているセッションの数。</summary>
    public int BlockedCount { get; init; }

    /// <summary>他を待たせていて、自分は待たされていない（ブロッキングの起点）。</summary>
    public bool IsHeadBlocker { get; init; }

    /// <summary>実行時間が長時間実行の閾値（Monitor:LongRunningMinutes）以上。</summary>
    public bool OverLongRunning { get; init; }
}

/// <summary>切断要求。LoginTime は画面に表示したセッションのログイン時刻（spid 再利用の検出用）。</summary>
public sealed record KillRequest(DateTime LoginTime, bool ConfirmWriter, string? Reason);

/// <summary>切断前の安全確認の結果。</summary>
public enum KillCheck { Ok, NotFound, Reused, SystemOrSelf, NotTargetDb, NeedsWriterConfirm }
