using System.Text.Json;
using System.Text.Json.Serialization;
using ShareSystemChecker.Batch.AutoKill;
using ShareSystemChecker.Batch.Options;

namespace ShareSystemChecker.Batch.Workers;

/// <summary>ハートビートに載せる設定の有効値（BatchStatus.SettingsJson）。メールの UserName・Password は含めない。</summary>
public static class HeartbeatSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string ToJson(MonitorOptions monitor, MailOptions mail, AutoKillOptions autoKill) =>
        JsonSerializer.Serialize(new
        {
            monitor,
            mail = new
            {
                mail.Host,
                mail.Port,
                mail.UseStartTls,
                mail.From,
                mail.To,
                mail.SuppressMinutes,
                NotifyKinds = mail.EffectiveNotifyKinds.Distinct().ToArray(),
                mail.ScreenUrl,
            },
            autoKill,
        }, JsonOptions);
}
