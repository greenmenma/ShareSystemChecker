using System.Globalization;

using Microsoft.Extensions.Logging;
using ShareSystemChecker.Batch.Incidents;
using ShareSystemChecker.Batch.Notification;
using ShareSystemChecker.Batch.Options;
using ShareSystemChecker.Batch.Sql;

namespace ShareSystemChecker.Batch.AutoKill;

/// <summary>切断直前の再確認に使うセッション状態の取得元（テストで差し替える）。</summary>
public interface ILiveSessionSource
{
    Task<LiveSessionState?> GetAsync(int spid, string databaseName, CancellationToken ct);
}

/// <summary>セッションの切断（KILL）の抽象。</summary>
public interface ISessionKiller
{
    Task KillAsync(int spid, CancellationToken ct);
}

/// <summary>操作ログの記録先の抽象。</summary>
public interface IOperationLog
{
    Task AddOperationAsync(string user, string action, SessionSnapshot? target, string? reason, bool ok,
        string? detail, CancellationToken ct);
}

/// <summary>監視対象サーバーで KILL を実行する。</summary>
public sealed class SqlSessionKiller(string monitoredConnectionString) : ISessionKiller
{
    private readonly string _connectionString = BatchConnection.WithApplicationName(monitoredConnectionString);

    public async Task KillAsync(int spid, CancellationToken ct)
    {
        // KILL はパラメーター化できないため、int を書式化して連結する（数値のみ）。システム spid は拒否
        if (spid <= 50) throw new ArgumentOutOfRangeException(nameof(spid), "spid は 51 以上のみ切断できます");
        await using var conn = await BatchConnection.OpenAsync(_connectionString, ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "KILL " + spid.ToString(CultureInfo.InvariantCulture);
        cmd.CommandTimeout = 30;
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>開いている更新停止インシデントのうち、条件を満たす先頭セッションを自動切断する。</summary>
public sealed class AutoKillExecutor(ILiveSessionSource live, ISessionKiller killer, IOperationLog ops,
    IMailSender mail, AutoKillOptions o, MonitorOptions m, MailOptions mo, ILogger<AutoKillExecutor> log)
{
    public const string UserName = "Batch(自動)";
    public const string ActionName = "AutoKill";

    /// <summary>キャンセル以外の例外は投げない。1 件の失敗で他を止めない。</summary>
    public async Task RunAsync(IReadOnlyList<Incident> open, DateTime nowUtc, CancellationToken ct)
    {
        if (!o.Enabled) return;
        var killed = new HashSet<int>();
        foreach (var inc in open)
        {
            ct.ThrowIfCancellationRequested();
            if (inc.EndedAtUtc != null || inc.Kind != IncidentKind.UpdateBlocked) continue;
            if (killed.Contains(inc.Spid)) continue;
            try
            {
                var state = await live.GetAsync(inc.Spid, m.DatabaseName, ct);
                var d = AutoKillPolicy.Decide(inc, state, o, nowUtc);
                if (!d.Kill)
                {
                    log.LogInformation("自動切断しません。incident {Id} spid {Spid}: {Reason}", inc.Id, inc.Spid, d.Reason);
                    continue;
                }
                killed.Add(inc.Spid);
                bool ok = true;
                string? error = null;
                try { await killer.KillAsync(inc.Spid, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    ok = false;
                    error = ex.Message;
                    log.LogWarning(ex, "自動切断に失敗しました。incident {Id} spid {Spid}", inc.Id, inc.Spid);
                }
                var target = new SessionSnapshot(inc.Spid, inc.LoginName, inc.HostName, inc.ProgramName,
                    inc.LoginTime, inc.RequestStart, inc.SqlText);
                try { await ops.AddOperationAsync(UserName, ActionName, target, d.Reason, ok, error, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { log.LogWarning(ex, "操作ログの記録に失敗しました。incident {Id}", inc.Id); }
                await TrySendAsync(inc, ok, error, nowUtc, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                log.LogWarning(ex, "自動切断の判定中に失敗しました。incident {Id} spid {Spid}", inc.Id, inc.Spid);
            }
        }
    }

    private async Task TrySendAsync(Incident inc, bool ok, string? error, DateTime nowUtc, CancellationToken ct)
    {
        var to = mo.To.Where(a => !string.IsNullOrWhiteSpace(a)).ToArray();
        if (to.Length == 0 || string.IsNullOrWhiteSpace(mo.Host)) return;
        try { await mail.SendAsync(to, MailComposer.ComposeAutoKill(inc, ok, error, nowUtc, mo), ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { log.LogWarning(ex, "自動切断の通知メール送信に失敗しました。incident {Id}", inc.Id); }
    }
}
