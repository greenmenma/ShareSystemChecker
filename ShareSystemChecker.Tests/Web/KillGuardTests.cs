using ShareSystemChecker.Web.Server.Sessions;
using Xunit;

namespace ShareSystemChecker.Tests.Web;

public class KillGuardTests
{
    private static readonly DateTime Login = new(2026, 12, 12, 9, 0, 0, 123);
    private const int OwnSpid = 99;

    private static SessionRow Live(int spid, bool write = false, bool schemaMod = false) =>
        SessionGraphTests.Row(spid) with { LoginTime = Login, HasWriteActivity = write, RequestsSchemaMod = schemaMod };

    private static KillRequest Req(DateTime? login = null, bool confirm = false) => new(login ?? Login, confirm, null);

    [Fact]
    public void KillGuard_rejects_missing_session()
    {
        Assert.Equal(KillCheck.NotFound, KillGuard.Check(60, Req(), null, OwnSpid));
    }

    [Fact]
    public void KillGuard_rejects_reused_spid()
    {
        // 同じ spid でもログイン時刻が違えば別のセッション（再利用）
        Assert.Equal(KillCheck.Reused, KillGuard.Check(60, Req(Login.AddSeconds(5)), Live(60), OwnSpid));
        Assert.Equal(KillCheck.Reused, KillGuard.Check(60, Req(Login.AddSeconds(-2)), Live(60), OwnSpid));
    }

    [Fact]
    public void KillGuard_accepts_login_time_within_one_second()
    {
        Assert.Equal(KillCheck.Ok, KillGuard.Check(60, Req(Login.AddMilliseconds(999)), Live(60), OwnSpid));
        Assert.Equal(KillCheck.Ok, KillGuard.Check(60, Req(Login.AddSeconds(-1)), Live(60), OwnSpid));
        Assert.Equal(KillCheck.Reused, KillGuard.Check(60, Req(Login.AddMilliseconds(1001)), Live(60), OwnSpid));
    }

    [Fact]
    public void KillGuard_rejects_self_and_system()
    {
        Assert.Equal(KillCheck.SystemOrSelf, KillGuard.Check(50, Req(), Live(50), OwnSpid));
        Assert.Equal(KillCheck.SystemOrSelf, KillGuard.Check(1, Req(), Live(1), OwnSpid));
        Assert.Equal(KillCheck.SystemOrSelf, KillGuard.Check(OwnSpid, Req(), Live(OwnSpid), OwnSpid));
        // 一覧に無くてもシステム・自分自身として拒否する
        Assert.Equal(KillCheck.SystemOrSelf, KillGuard.Check(OwnSpid, Req(), null, OwnSpid));
    }

    [Fact]
    public void KillGuard_rejects_live_row_of_other_spid()
    {
        // 念のため：再確認の結果が別 spid なら見つからない扱い
        Assert.Equal(KillCheck.NotFound, KillGuard.Check(60, Req(), Live(61), OwnSpid));
    }

    [Fact]
    public void KillGuard_requires_confirm_for_writer()
    {
        Assert.Equal(KillCheck.NeedsWriterConfirm, KillGuard.Check(60, Req(), Live(60, write: true), OwnSpid));
        Assert.Equal(KillCheck.Ok, KillGuard.Check(60, Req(confirm: true), Live(60, write: true), OwnSpid));
    }

    [Fact]
    public void KillGuard_requires_confirm_for_schema_mod_requester()
    {
        Assert.Equal(KillCheck.NeedsWriterConfirm, KillGuard.Check(60, Req(), Live(60, schemaMod: true), OwnSpid));
        Assert.Equal(KillCheck.Ok, KillGuard.Check(60, Req(confirm: true), Live(60, schemaMod: true), OwnSpid));
    }

    [Fact]
    public void KillGuard_ok_for_reader()
    {
        Assert.Equal(KillCheck.Ok, KillGuard.Check(60, Req(), Live(60), OwnSpid));
    }

    [Fact]
    public void KillGuard_writer_message_mentions_write_or_update_lock()
    {
        var msg = KillGuard.Message(KillCheck.NeedsWriterConfirm, 60, Live(60, write: true));
        Assert.Contains("書き込み、または更新ロックを保持しています", msg);
    }
}
