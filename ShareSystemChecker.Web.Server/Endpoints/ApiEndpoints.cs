using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using ShareSystemChecker.Web.Server.History;
using ShareSystemChecker.Web.Server.Infrastructure;
using ShareSystemChecker.Web.Server.Monitoring;
using ShareSystemChecker.Web.Server.Sessions;

namespace ShareSystemChecker.Web.Server.Endpoints;

/// <summary>画面（Client）が使う API。すべて認証必須（FallbackPolicy）。PathBase 下の相対パス api/...。</summary>
public static class ApiEndpoints
{
    /// <summary>
    /// 状態を変える POST に必須のヘッダー（Windows 認証は資格情報が自動送信されるため、他サイトからの
    /// フォーム送信（CSRF）を防ぐ。カスタムヘッダー付きの要求はクロスオリジンでは事前確認で拒否される）。
    /// </summary>
    public const string CsrfHeaderName = "X-ShareSystemChecker";

    public static void MapApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/status", async (HttpContext http, HistoryQuery history, MonitorSetupService monitor, CancellationToken ct) =>
            await HandleAsync(async () =>
            {
                var monitorStatus = await monitor.GetStatusAsync(ct);
                var batch = await history.GetBatchStatusAsync(ct);
                var openIncidents = await history.GetOpenIncidentsAsync(ct);
                return Results.Ok(new { user = UserName(http), batch, monitor = monitorStatus, openIncidents });
            }));

        api.MapGet("/sessions", async (SessionQuery sessions, IOptions<WebMonitorOptions> options, CancellationToken ct) =>
            await HandleAsync(async () =>
            {
                try
                {
                    var rows = await sessions.ListAsync(ct);
                    return Results.Ok(SessionGraph.Annotate(rows, options.Value.LongRunningMinutes));
                }
                catch (SqlException ex)
                {
                    throw new UserFacingException(SqlPermissionMessage.FromSqlException(ex, SqlPermissionMessage.SessionList)
                        ?? $"セッション一覧の取得に失敗しました：{ex.Message}", ex);
                }
            }));

        api.MapPost("/sessions/{spid:int}/kill", async (int spid, KillRequest request, HttpContext http, KillService kill,
            CancellationToken ct) =>
            await HandleAsync(async () =>
            {
                var outcome = await kill.KillAsync(spid, request, UserName(http), ct);
                return Results.Json(new { result = outcome.Result, message = outcome.Message }, statusCode: outcome.HttpStatus);
            }))
            .AddEndpointFilter(RequireCsrfHeader);

        api.MapPost("/monitor/enable", async (HttpContext http, MonitorSetupService monitor, CancellationToken ct) =>
            await HandleAsync(async () => Results.Ok(await monitor.EnableAsync(UserName(http), ct))))
            .AddEndpointFilter(RequireCsrfHeader);

        api.MapPost("/monitor/disable", async (HttpContext http, MonitorSetupService monitor, CancellationToken ct) =>
            await HandleAsync(async () => Results.Ok(await monitor.DisableAsync(UserName(http), ct))))
            .AddEndpointFilter(RequireCsrfHeader);

        api.MapGet("/incidents", async (string? fromUtc, string? toUtc, string? kind, HistoryQuery history, CancellationToken ct) =>
            await HandleAsync(async () =>
            {
                if (!TryParseUtc(fromUtc, out var from) || !TryParseUtc(toUtc, out var to))
                    return BadRequest("fromUtc・toUtc は ISO 8601 形式（例：2026-12-01T00:00:00Z）で指定してください。");
                IncidentKind? k = null;
                if (!string.IsNullOrWhiteSpace(kind))
                {
                    if (!Enum.TryParse<IncidentKind>(kind, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
                        return BadRequest("kind は LongRunning・Blocking・UpdateBlocked のいずれかを指定してください。");
                    k = parsed;
                }
                return Results.Ok(await history.GetIncidentsAsync(from, to, k, ct));
            }));

        api.MapGet("/incidents/{id:long}", async (long id, HistoryQuery history, CancellationToken ct) =>
            await HandleAsync(async () =>
            {
                var detail = await history.GetIncidentAsync(id, ct);
                return detail is null
                    ? Results.Json(new { message = $"インシデント {id} が見つかりません。" }, statusCode: StatusCodes.Status404NotFound)
                    : Results.Ok(detail);
            }));

        api.MapGet("/operations", async (string? fromUtc, string? toUtc, HistoryQuery history, CancellationToken ct) =>
            await HandleAsync(async () =>
            {
                if (!TryParseUtc(fromUtc, out var from) || !TryParseUtc(toUtc, out var to))
                    return BadRequest("fromUtc・toUtc は ISO 8601 形式（例：2026-12-01T00:00:00Z）で指定してください。");
                return Results.Ok(await history.GetOperationsAsync(from, to, ct));
            }));

        // 存在しない api/... は index.html ではなく 404 を返す
        api.MapFallback(() => Results.Json(new { message = "API が見つかりません。" }, statusCode: StatusCodes.Status404NotFound));
    }

    /// <summary>操作者名（Windows 認証のユーザー名）。</summary>
    private static string UserName(HttpContext http) => http.User.Identity?.Name ?? "(不明)";

    private static async ValueTask<object?> RequireCsrfHeader(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (!context.HttpContext.Request.Headers.ContainsKey(CsrfHeaderName))
            return Results.Json(new { message = $"要求ヘッダー {CsrfHeaderName} がありません。画面から操作してください。" },
                statusCode: StatusCodes.Status400BadRequest);
        return await next(context);
    }

    /// <summary>画面向けの失敗を { message } の JSON にする。</summary>
    private static async Task<IResult> HandleAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (CheckerNotReadyException ex)
        {
            return Results.Json(new { message = ex.Message }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (TargetDbNotFoundException ex)
        {
            return Results.Json(new { message = ex.Message }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (UserFacingException ex)
        {
            return Results.Json(new { message = ex.Message }, statusCode: StatusCodes.Status500InternalServerError);
        }
        catch (SqlException ex)
        {
            return Results.Json(new { message = $"SQL Server への接続・実行に失敗しました：{ex.Message}" },
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    private static IResult BadRequest(string message) =>
        Results.Json(new { message }, statusCode: StatusCodes.Status400BadRequest);

    /// <summary>ISO 8601 の日時を UTC にする。未指定は null（成功）。</summary>
    private static bool TryParseUtc(string? s, out DateTime? utc)
    {
        utc = null;
        if (string.IsNullOrWhiteSpace(s)) return true;
        if (!DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto)) return false;
        utc = dto.UtcDateTime;
        return true;
    }
}
