using Xunit;
using ShareSystemChecker.Batch.Detection;

namespace ShareSystemChecker.Tests.Batch;

[Collection(ServerSettingsCollection.Name)]
public class XeFileReaderIntegrationTests
{
    private static readonly TimeSpan PollLimit = TimeSpan.FromSeconds(40);

    /// <summary>条件を満たす読み取り結果が出るまで繰り返し読む。</summary>
    private static async Task<XeReadResult> PollAsync(XeFileReader reader, string path, string? file, long? offset,
        Func<XeReadResult, bool> done)
    {
        var limit = DateTime.UtcNow + PollLimit;
        while (true)
        {
            var r = await reader.ReadAsync(path, file, offset, CancellationToken.None);
            if (done(r) || DateTime.UtcNow > limit) return r;
            await Task.Delay(1000);
        }
    }

    [Fact]
    public async Task XeFileReader_reads_new_events_from_offset()
    {
        var baseConn = TempDatabase.RequireBaseConnectionString();
        await using var db = await TempDatabase.CreateAsync(baseConn);
        await using var xe = await TempXeSession.CreateAsync(baseConn, db.Name);
        var reader = new XeFileReader(baseConn);

        // 何も起きていなければ空で、状態はそのまま返る
        var empty = await reader.ReadAsync(xe.FilePath, null, null, CancellationToken.None);
        Assert.Empty(empty.EventXmls);
        Assert.Null(empty.LastFile);
        Assert.Null(empty.LastOffset);

        await using var blocking = await SchemaModBlocking.StartAsync(db);

        // 1 回目：先頭から読み、1 件以上
        var first = await PollAsync(reader, xe.FilePath, null, null, r => r.EventXmls.Count >= 1);
        Assert.NotEmpty(first.EventXmls);
        Assert.NotNull(first.LastFile);
        Assert.NotNull(first.LastOffset);
        Assert.All(first.EventXmls, x => Assert.Contains("blocked_process_report", x));

        // 2 回目：続きから読み、ブロック継続中に出た新しいイベントだけ
        var second = await PollAsync(reader, xe.FilePath, first.LastFile, first.LastOffset, r => r.EventXmls.Count >= 1);
        Assert.NotEmpty(second.EventXmls);
        Assert.DoesNotContain(second.EventXmls, first.EventXmls.Contains);

        await blocking.ReleaseAsync();

        // 先頭から全部読んだ結果と比べ、1 回目＋2 回目がその先頭部分と一致する（重複・欠落なし）
        var all = await reader.ReadAsync(xe.FilePath, null, null, CancellationToken.None);
        Assert.Equal(first.EventXmls, all.EventXmls.Take(first.EventXmls.Count));
        Assert.Equal(second.EventXmls, all.EventXmls.Skip(first.EventXmls.Count).Take(second.EventXmls.Count));

        // 最後まで読んだ位置から読むと、新しいものはない
        var tail = await reader.ReadAsync(xe.FilePath, all.LastFile, all.LastOffset, CancellationToken.None);
        Assert.Empty(tail.EventXmls);
        Assert.Equal(all.LastFile, tail.LastFile);
        Assert.Equal(all.LastOffset, tail.LastOffset);

        // パーサーで解析でき、ブロック元・待たされた側の spid が取れる
        var report = BlockedProcessReportParser.Parse(first.EventXmls[0]);
        Assert.NotNull(report);
        Assert.Equal(blocking.HolderSpid, report.Blocking.Spid);
        Assert.Equal(blocking.WaiterSpid, report.Blocked.Spid);
        Assert.True(report.IsSchemaModWait());
    }

    [Fact]
    public async Task XeFileReader_restarts_from_head_when_saved_file_missing()
    {
        var baseConn = TempDatabase.RequireBaseConnectionString();
        await using var db = await TempDatabase.CreateAsync(baseConn);
        await using var xe = await TempXeSession.CreateAsync(baseConn, db.Name);
        var reader = new XeFileReader(baseConn);

        await using (var blocking = await SchemaModBlocking.StartAsync(db))
        {
            await PollAsync(reader, xe.FilePath, null, null, r => r.EventXmls.Count >= 1);
            await blocking.ReleaseAsync();
        }
        var all = await reader.ReadAsync(xe.FilePath, null, null, CancellationToken.None);
        Assert.NotEmpty(all.EventXmls);

        // ロールオーバーで消えたファイル（存在しないファイル名）を保存位置として渡す
        var missing = xe.Folder + xe.Separator + xe.Name + "_0_100000000000000000.xel";
        var r = await reader.ReadAsync(xe.FilePath, missing, 12345, CancellationToken.None);

        Assert.Equal(all.EventXmls, r.EventXmls);
        Assert.Equal(all.LastFile, r.LastFile);
        Assert.Equal(all.LastOffset, r.LastOffset);
    }

    [Fact]
    public async Task XeFileReader_restarts_from_head_when_saved_file_belongs_to_other_pattern()
    {
        var baseConn = TempDatabase.RequireBaseConnectionString();
        await using var db = await TempDatabase.CreateAsync(baseConn);
        // 旧セッション（old）と、別名で再有効化した新セッション（current）。どちらも同じブロッキングを記録する
        await using var old = await TempXeSession.CreateAsync(baseConn, db.Name);
        await using var current = await TempXeSession.CreateAsync(baseConn, db.Name);
        var reader = new XeFileReader(baseConn);

        await using (var blocking = await SchemaModBlocking.StartAsync(db))
        {
            await PollAsync(reader, old.FilePath, null, null, r => r.EventXmls.Count >= 1);
            await PollAsync(reader, current.FilePath, null, null, r => r.EventXmls.Count >= 1);
            await blocking.ReleaseAsync();
        }
        var oldAll = await reader.ReadAsync(old.FilePath, null, null, CancellationToken.None);
        var currentAll = await reader.ReadAsync(current.FilePath, null, null, CancellationToken.None);
        Assert.NotNull(oldAll.LastFile);
        Assert.NotEmpty(currentAll.EventXmls);

        // 保存済み位置は旧セッションのファイル → 新しいパターンの先頭から読む
        var r = await reader.ReadAsync(current.FilePath, oldAll.LastFile, oldAll.LastOffset, CancellationToken.None);
        Assert.Equal(currentAll.EventXmls, r.EventXmls);
        Assert.Equal(currentAll.LastFile, r.LastFile);
        Assert.Equal(currentAll.LastOffset, r.LastOffset);
    }

    [Theory]
    [InlineData("/var/opt/mssql/log/ShareSystemChecker_Blocking_0_1334.xel", "/var/opt/mssql/log/ShareSystemChecker_Blocking*.xel", true)]
    [InlineData(@"D:\Log\SHARESYSTEMCHECKER_BLOCKING_0_1.xel", @"d:\log\ShareSystemChecker_Blocking*.xel", true)]
    [InlineData(@"D:\Log\ShareSystemChecker_Blocking_0_1.xel", "D:/Log/ShareSystemChecker_Blocking*.xel", true)]
    [InlineData("/var/opt/mssql/log/ShareSystemChecker_Blocking_0_1.xel", @"\var\opt\mssql\log\ShareSystemChecker_Blocking*.xel", true)]
    [InlineData("/var/opt/mssql/log/Other_0_1.xel", "/var/opt/mssql/log/ShareSystemChecker_Blocking*.xel", false)]
    [InlineData("/old/ShareSystemChecker_Blocking_0_1.xel", "/var/opt/mssql/log/ShareSystemChecker_Blocking*.xel", false)]
    public void BelongsToPattern_compares_folder_and_base_name_ignoring_case(string file, string pattern, bool expected) =>
        Assert.Equal(expected, XeFileReader.BelongsToPattern(file, pattern));
}
