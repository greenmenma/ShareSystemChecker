using System.Text;
using ShareSystemChecker.Batch.Incidents;
using ShareSystemChecker.Batch.Options;

namespace ShareSystemChecker.Batch.Notification;

/// <summary>インシデントから通知メールの件名・本文を組み立てる。</summary>
public static class MailComposer
{
    private static readonly TimeZoneInfo Jst = FindJst();

    private static TimeZoneInfo FindJst()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time"); }
        catch (Exception) { }
        try { return TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo"); }
        catch (Exception) { }
        // どちらも無い環境では固定の UTC+9 を使う
        return TimeZoneInfo.CreateCustomTimeZone("JST", TimeSpan.FromHours(9), "JST", "JST");
    }

    private static string KindName(IncidentKind k) => k switch
    {
        IncidentKind.LongRunning => "注意（長時間実行）",
        IncidentKind.Blocking => "警告（ブロッキング）",
        IncidentKind.UpdateBlocked => "警告（更新停止）",
        _ => k.ToString(),
    };

    // DateTime は UTC として扱う（Kind 未指定でも UTC とみなす）
    private static string Jp(DateTime? utc) => utc is null ? "-" :
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc), Jst)
            .ToString("yyyy-MM-dd HH:mm:ss") + " (JST)";

    private static string Head(string? s, int max) =>
        string.IsNullOrEmpty(s) ? "(なし)" : s.Length <= max ? s : s[..max] + "…";

    // 件名に入れる値の制御文字（CR/LF を含む）を空白に置換する（ヘッダーインジェクション対策）
    private static string Clean(string? s) =>
        s is null ? "" : new string(s.Select(c => char.IsControl(c) ? ' ' : c).ToArray());

    public static MailMessageData Compose(Incident i, MailOptions o, DateTime nowUtc)
    {
        var minutes = (long)Math.Floor((nowUtc - i.StartedAtUtc).TotalMinutes);
        if (minutes < 0) minutes = 0;
        // 継続＝同じ区分で通知済み（抑制期間が過ぎた再送）。区分の昇格は継続ではない
        var isContinuation = i.LastNotifiedAtUtc != null && i.NotifiedKind == i.Kind;
        var subject = $"{(isContinuation ? "[継続]" : "")}[ShareSystemChecker][{KindName(i.Kind)}] " +
                      $"spid {i.Spid} {Clean(i.LoginName)} {minutes}分";

        var sb = new StringBuilder();
        sb.AppendLine($"区分: {KindName(i.Kind)}");
        sb.AppendLine($"検出開始: {Jp(i.StartedAtUtc)}");
        sb.AppendLine($"継続時間: {minutes} 分");
        sb.AppendLine($"待たされている数: {i.MaxBlockedCount}");
        sb.AppendLine();
        sb.AppendLine("[対象セッション]");
        sb.AppendLine($"spid: {i.Spid}");
        sb.AppendLine($"ログイン: {i.LoginName}");
        sb.AppendLine($"ホスト: {i.HostName}");
        sb.AppendLine($"アプリ: {i.ProgramName}");
        sb.AppendLine($"ログイン時刻: {Jp(i.LoginTime)}");
        sb.AppendLine();
        sb.AppendLine("[SQL（先頭 1000 文字）]");
        sb.AppendLine(Head(i.SqlText, 1000));
        sb.AppendLine();
        sb.AppendLine("[待たされている側の SQL（先頭 500 文字）]");
        sb.AppendLine(Head(i.BlockedSqlText, 500));
        if (!string.IsNullOrWhiteSpace(o.ScreenUrl))
        {
            sb.AppendLine();
            sb.AppendLine($"画面: {o.ScreenUrl}");
        }
        return new MailMessageData(subject, sb.ToString());
    }

    /// <summary>自動切断の結果通知。o を渡すと画面 URL を付ける。</summary>
    public static MailMessageData ComposeAutoKill(Incident i, bool ok, string? error, DateTime nowUtc, MailOptions? o = null)
    {
        var subject = $"[ShareSystemChecker][自動切断] spid {i.Spid} {Clean(i.LoginName)}{(ok ? "" : " 失敗")}";
        var sb = new StringBuilder();
        sb.AppendLine(ok ? "更新停止の原因となっていたセッションを自動切断しました。" : "自動切断に失敗しました。");
        sb.AppendLine($"結果: {(ok ? "成功" : "失敗")}");
        if (!ok) sb.AppendLine($"エラー: {error}");
        sb.AppendLine($"時刻: {Jp(nowUtc)}");
        sb.AppendLine();
        sb.AppendLine("[対象セッション]");
        sb.AppendLine($"spid: {i.Spid}");
        sb.AppendLine($"ログイン: {i.LoginName}");
        sb.AppendLine($"ホスト: {i.HostName}");
        sb.AppendLine($"アプリ: {i.ProgramName}");
        sb.AppendLine($"ログイン時刻: {Jp(i.LoginTime)}");
        sb.AppendLine($"最大ブロック継続: {i.MaxDurationMs / 1000} 秒");
        sb.AppendLine();
        sb.AppendLine("[SQL（先頭 1000 文字）]");
        sb.AppendLine(Head(i.SqlText, 1000));
        sb.AppendLine();
        sb.AppendLine("[理由]");
        sb.AppendLine("読み取り専用のセッションが Sch-M 待ち（公開の切替）を妨げていたため");
        if (o != null && !string.IsNullOrWhiteSpace(o.ScreenUrl))
        {
            sb.AppendLine();
            sb.AppendLine($"画面: {o.ScreenUrl}");
        }
        return new MailMessageData(subject, sb.ToString());
    }
}
