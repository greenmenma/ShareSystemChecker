using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using ShareSystemChecker.Web.Server.Endpoints;
using ShareSystemChecker.Web.Server.History;
using ShareSystemChecker.Web.Server.Infrastructure;
using ShareSystemChecker.Web.Server.Monitoring;
using ShareSystemChecker.Web.Server.Sessions;

var builder = WebApplication.CreateBuilder(args);

// JSON 設定（camelCase、列挙型は文字列、日本語はエスケープしない）
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Encoder = JavaScriptEncoder.Create(UnicodeRanges.All);
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.Configure<HostRedirectOptions>(builder.Configuration.GetSection("HostRedirect"));
builder.Services.Configure<WebMonitorOptions>(builder.Configuration.GetSection("Monitor"));

// 接続文字列（Application Name が無ければ ShareSystemChecker.Web を付ける）
string RequireConnectionString(string name) =>
    builder.Configuration.GetConnectionString(name) is { Length: > 0 } cs
        ? cs
        : throw new InvalidOperationException($"appsettings.json の ConnectionStrings:{name} が設定されていません。");

builder.Services.AddSingleton(sp =>
{
    var monitor = sp.GetRequiredService<IOptions<WebMonitorOptions>>().Value;
    return new SessionQuery(RequireConnectionString("MonitoredDb"), monitor.DatabaseName);
});
builder.Services.AddSingleton(_ => new OperationLogStore(RequireConnectionString("CheckerDb")));
builder.Services.AddSingleton(_ => new HistoryQuery(RequireConnectionString("CheckerDb")));
builder.Services.AddSingleton(sp =>
{
    var monitor = sp.GetRequiredService<IOptions<WebMonitorOptions>>().Value;
    return new MonitorSetupService(RequireConnectionString("MonitoredDb"), RequireConnectionString("CheckerDb"),
        monitor.DatabaseName, monitor.BlockedProcessThresholdSeconds, sp.GetRequiredService<ILogger<MonitorSetupService>>());
});
builder.Services.AddSingleton<KillService>();

// 認証：Windows 認証（IIS の Windows 認証＋Negotiate）。全エンドポイントで認証必須
// 開発環境で Auth:DevUser が設定されているときだけ、その名前で認証済みにする（Mac での動作確認用。本番では使わない）
var devUser = builder.Configuration["Auth:DevUser"];
if (builder.Environment.IsDevelopment() && !string.IsNullOrWhiteSpace(devUser))
{
    builder.Services.AddAuthentication(DevUserAuthenticationHandler.SchemeName)
        .AddScheme<DevUserAuthenticationOptions, DevUserAuthenticationHandler>(DevUserAuthenticationHandler.SchemeName,
            o => o.UserName = devUser);
}
else
{
    builder.Services.AddAuthentication(NegotiateDefaults.AuthenticationScheme).AddNegotiate();
}
builder.Services.AddAuthorization(o =>
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

var app = builder.Build();

if (app.Environment.IsDevelopment() && !string.IsNullOrWhiteSpace(devUser))
    app.Logger.LogWarning("開発用の認証（Auth:DevUser = {DevUser}）で動作しています。", devUser);

// HTTPS 強制 + ドメイン補完（IIS のサブフォルダでは PathBase が自動設定される）
app.UseMiddleware<HostRedirectMiddleware>();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseDefaultFiles();
app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();
app.MapApi();
app.MapFallbackToFile("/index.html");

app.Run();
