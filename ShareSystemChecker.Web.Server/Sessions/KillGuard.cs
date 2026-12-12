namespace ShareSystemChecker.Web.Server.Sessions;

/// <summary>
/// 切断（KILL）直前の安全確認。誤ったセッションを切断しないことを最優先にする。
/// live は KILL の直前に SessionQuery で取り直した行（監視対象 DB を使っていなければ null）。
/// </summary>
public static class KillGuard
{
    /// <summary>ログイン時刻の一致判定で同一とみなす差（DMV と画面の往復での丸めを吸収する）。</summary>
    public static readonly TimeSpan LoginTimeTolerance = TimeSpan.FromSeconds(1);

    public static KillCheck Check(int spid, KillRequest req, SessionRow? live, int ownSpid)
    {
        // システムセッション・自分自身の接続は、一覧に有無にかかわらず拒否する
        if (spid <= 50 || spid == ownSpid) return KillCheck.SystemOrSelf;
        if (live is null || live.Spid != spid) return KillCheck.NotFound;
        if ((live.LoginTime - req.LoginTime).Duration() > LoginTimeTolerance) return KillCheck.Reused;
        if ((live.HasWriteActivity || live.RequestsSchemaMod) && !req.ConfirmWriter) return KillCheck.NeedsWriterConfirm;
        return KillCheck.Ok;
    }

    /// <summary>画面に表示する結果の説明。</summary>
    public static string Message(KillCheck check, int spid, SessionRow? live) => check switch
    {
        KillCheck.Ok => $"spid {spid} を切断しました。",
        KillCheck.NotFound => $"spid {spid} のセッションが見つかりません（既に終了した可能性があります）。一覧を更新してください。",
        KillCheck.Reused => $"spid {spid} は画面に表示したセッションとは別のセッションです（ログイン時刻が異なります）。一覧を更新してください。",
        KillCheck.SystemOrSelf => $"spid {spid} はシステムセッション、または本ツール自身の接続のため切断できません。",
        KillCheck.NotTargetDb => $"spid {spid} は監視対象 DB を使っているユーザーセッションではないため切断できません（本ツール自身の接続を含む）。",
        KillCheck.NeedsWriterConfirm => $"spid {spid} は{WriterReason(live)}。更新処理を止める可能性があります。内容を確認のうえ、もう一度確認して切断してください。",
        _ => $"spid {spid} は切断できません。",
    };

    private static string WriterReason(SessionRow? live) =>
        live is { HasWriteActivity: false, RequestsSchemaMod: true }
            ? "スキーマ変更（Sch-M）を要求中です（更新バッチの可能性があります）"
            : live is { RequestsSchemaMod: true }
                ? "書き込み、または更新ロックを保持しています。また、スキーマ変更（Sch-M）を要求中です"
                : "書き込み、または更新ロックを保持しています";
}
