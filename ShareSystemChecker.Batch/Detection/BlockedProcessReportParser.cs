using System.Globalization;
using System.Xml.Linq;

namespace ShareSystemChecker.Batch.Detection;

/// <summary>拡張イベントの event_data（blocked_process_report）XML を解析する。</summary>
public static class BlockedProcessReportParser
{
    /// <summary>解析できなければ null を返す（例外は投げない）。</summary>
    public static BlockedProcessReport? Parse(string eventXml)
    {
        if (string.IsNullOrWhiteSpace(eventXml)) return null;
        try
        {
            var ev = XDocument.Parse(eventXml).Root;
            if (ev is null) return null;

            var ts = ev.Attribute("timestamp")?.Value;
            if (!DateTime.TryParse(ts, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var eventTime))
                return null;
            eventTime = DateTime.SpecifyKind(eventTime, DateTimeKind.Utc);

            var dbText = DataValue(ev, "database_id")?.Value;
            if (!int.TryParse(dbText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dbId)) return null;

            // blocked_process は通常、value 直下に XML 要素として入る。文字列として入っている場合にも対応する。
            var valueEl = DataValue(ev, "blocked_process");
            if (valueEl is null) return null;
            var report = valueEl.Element("blocked-process-report");
            if (report is null && !valueEl.HasElements && !string.IsNullOrWhiteSpace(valueEl.Value))
                report = XElement.Parse(valueEl.Value);
            if (report is null) return null;

            var blocked = ParseProcess(report.Element("blocked-process")?.Element("process"));
            var blocking = ParseProcess(report.Element("blocking-process")?.Element("process"));
            if (blocked is null || blocking is null) return null;

            long.TryParse(report.Attribute("monitorLoop")?.Value, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var monitorLoop);

            return new BlockedProcessReport(eventTime, dbId, monitorLoop, blocked, blocking, eventXml);
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    private static XElement? DataValue(XElement ev, string name) =>
        ev.Elements("data").FirstOrDefault(d => (string?)d.Attribute("name") == name)?.Element("value");

    private static ProcessInfo? ParseProcess(XElement? p)
    {
        if (p is null) return null;
        if (!int.TryParse(p.Attribute("spid")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var spid))
            return null;
        return new ProcessInfo(
            spid,
            Str(p, "loginname"),
            Str(p, "hostname"),
            Str(p, "clientapp"),
            // サーバーのローカル時刻（オフセットなし）。変換せず Unspecified のまま保持する
            DateTime.TryParse(Str(p, "lastbatchstarted"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var lbs)
                ? DateTime.SpecifyKind(lbs, DateTimeKind.Unspecified) : null,
            Long(p, "xactid"),
            Str(p, "lockMode"),
            Str(p, "waitresource"),
            Long(p, "waittime") ?? 0,
            p.Element("inputbuf")?.Value,
            (int?)Long(p, "currentdb"));
    }

    private static string? Str(XElement p, string attr) => p.Attribute(attr)?.Value;

    private static long? Long(XElement p, string attr) =>
        long.TryParse(Str(p, attr), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
}
