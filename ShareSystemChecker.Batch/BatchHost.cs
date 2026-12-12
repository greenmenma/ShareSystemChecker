using System.Runtime.Versioning;
using Serilog;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ShareSystemChecker.Batch.AutoKill;
using ShareSystemChecker.Batch.Data;
using ShareSystemChecker.Batch.Detection;
using ShareSystemChecker.Batch.Incidents;
using ShareSystemChecker.Batch.Notification;
using ShareSystemChecker.Batch.Options;
using ShareSystemChecker.Batch.Sql;
using ShareSystemChecker.Batch.Workers;

namespace ShareSystemChecker.Batch;

/// <summary>Batch ホストの組み立て（テストからも使えるように Program から分離）。</summary>
public static class BatchHost
{
    public const string ServiceName = "ShareSystemChecker.Batch";

    public static HostApplicationBuilder CreateBuilder(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        var services = builder.Services;
        var config = builder.Configuration;

        // Windows サービスとして動く（コンソール実行時は通常のホスト）
        services.AddWindowsService(o => o.ServiceName = ServiceName);

        // ログはコンソール、ファイル（logs/batch-.log、日次ローテーション・30 世代）、Windows ではイベントログ（Warning 以上）
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole();
        var fileLogger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(Path.Combine(AppContext.BaseDirectory, "logs", "batch-.log"),
                rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30, shared: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
        builder.Logging.AddSerilog(fileLogger, dispose: true);
        if (OperatingSystem.IsWindows())
            AddEventLog(builder.Logging);

        services.Configure<MonitorOptions>(config.GetSection("Monitor"));
        services.Configure<MailOptions>(config.GetSection("Mail"));
        services.Configure<AutoKillOptions>(config.GetSection("AutoKill"));
        services.Configure<RetentionOptions>(config.GetSection("Retention"));

        // 各コンポーネントが接続文字列に Application Name=ShareSystemChecker.Batch を付ける（BatchConnection）
        // 既存コンポーネントは Options の中身（POCO）を直接受け取る
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<MonitorOptions>>().Value);
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<MailOptions>>().Value);
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<AutoKillOptions>>().Value);

        string Monitored(IServiceProvider sp) => RequireConnection(sp, "MonitoredDb");
        string Checker(IServiceProvider sp) => RequireConnection(sp, "CheckerDb");

        services.AddSingleton(sp => new CheckerRepository(Checker(sp)));
        services.AddSingleton<INotificationStore>(sp => sp.GetRequiredService<CheckerRepository>());
        services.AddSingleton<IOperationLog>(sp => sp.GetRequiredService<CheckerRepository>());
        services.AddSingleton(sp => new CheckerBootstrap(Checker(sp), sp.GetRequiredService<ILogger<CheckerBootstrap>>()));
        services.AddSingleton<IncidentGate>();

        services.AddSingleton(sp => new XeFileReader(Monitored(sp)));
        services.AddSingleton(sp => new LongRunningQuery(Monitored(sp)));
        services.AddSingleton<ILiveSessionSource>(sp => new LiveSessionQuery(Monitored(sp)));
        services.AddSingleton<ISessionKiller>(sp => new SqlSessionKiller(Monitored(sp)));

        services.AddSingleton<IMailSender, SmtpMailSender>();
        services.AddSingleton<IncidentTracker>();
        services.AddSingleton<NotificationDispatcher>();
        services.AddSingleton<AutoKillExecutor>();

        services.AddHostedService<BlockingWorker>();
        services.AddHostedService<LongRunningWorker>();
        services.AddHostedService<HousekeepingWorker>();

        return builder;
    }

    [SupportedOSPlatform("windows")]
    private static void AddEventLog(ILoggingBuilder logging) => logging.AddEventLog(s => s.SourceName = ServiceName)
            .AddFilter<Microsoft.Extensions.Logging.EventLog.EventLogLoggerProvider>(null, LogLevel.Warning);

    private static string RequireConnection(IServiceProvider sp, string name) =>
        sp.GetRequiredService<IConfiguration>().GetConnectionString(name)
        ?? throw new InvalidOperationException($"ConnectionStrings:{name} が設定されていません");
}
