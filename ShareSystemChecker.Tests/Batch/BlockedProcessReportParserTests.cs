using Xunit;
using ShareSystemChecker.Batch.Detection;

namespace ShareSystemChecker.Tests.Batch;

public class BlockedProcessReportParserTests
{
    private static string Load(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Batch", "Samples", name));

    [Fact]
    public void Parse_schema_mod_wait()
    {
        var r = BlockedProcessReportParser.Parse(Load("a_schema_mod_wait.xml"));

        Assert.NotNull(r);
        Assert.Equal(new DateTime(2026, 12, 11, 1, 2, 3, 456, DateTimeKind.Utc), r.EventTimeUtc);
        Assert.Equal(DateTimeKind.Utc, r.EventTimeUtc.Kind);
        Assert.Equal(5, r.DatabaseId);
        Assert.Equal(1234, r.MonitorLoop);
        Assert.Equal(60, r.Blocked.Spid);
        Assert.Equal("Sch-M", r.Blocked.LockMode);
        Assert.True(r.IsSchemaModWait());
        Assert.Equal(12000, r.Blocked.WaitTimeMs);
        Assert.Equal("OBJECT: 5:581577110:0 ", r.Blocked.WaitResource);
        Assert.Equal("ssc_user", r.Blocked.LoginName);
        Assert.Equal("APP01", r.Blocked.HostName);
        Assert.Equal("SSC.Batch", r.Blocked.ClientApp);
        Assert.Equal(new DateTime(2026, 12, 11, 10, 1, 50, 123), r.Blocked.LastBatchStarted);
        Assert.Equal(DateTimeKind.Unspecified, r.Blocked.LastBatchStarted!.Value.Kind);
        Assert.Equal(123456, r.Blocked.XactId);
        Assert.Equal(5, r.Blocked.CurrentDb);
        Assert.Equal("DROP TABLE dbo.Pub", r.Blocked.InputBuffer);
        Assert.Equal(54, r.Blocking.Spid);
        Assert.Equal("report_user", r.Blocking.LoginName);
        Assert.Null(r.Blocking.LockMode);
        Assert.Null(r.Blocking.WaitResource);
        Assert.Equal(0, r.Blocking.WaitTimeMs);
        Assert.Equal("SELECT * FROM dbo.Pub", r.Blocking.InputBuffer);
        Assert.Contains("blocked-process-report", r.EventXml);
    }

    [Fact]
    public void Parse_reader_blocked_behind_ddl()
    {
        var r = BlockedProcessReportParser.Parse(Load("b_reader_behind_ddl.xml"));

        Assert.NotNull(r);
        Assert.Equal("Sch-S", r.Blocked.LockMode);
        Assert.False(r.IsSchemaModWait());
        Assert.Equal(62, r.Blocking.Spid);
        Assert.Equal("DROP TABLE dbo.Pub", r.Blocking.InputBuffer);
    }

    [Fact]
    public void Parse_proc_inputbuf_keeps_text()
    {
        var r = BlockedProcessReportParser.Parse(Load("c_proc_inputbuf.xml"));

        Assert.NotNull(r);
        Assert.Equal("Proc [Database Id = 5 Object Id = 1989582126]", r.Blocked.InputBuffer);
        Assert.Equal("EXEC dbo.usp_GetPub @id = 1", r.Blocking.InputBuffer);
    }

    [Theory]
    [InlineData("<not xml")]
    [InlineData("")]
    [InlineData("<event name=\"blocked_process_report\" timestamp=\"2026-12-11T01:02:03.456Z\"></event>")]
    public void Parse_broken_xml_returns_null(string xml)
    {
        Assert.Null(BlockedProcessReportParser.Parse(xml));
    }
}
