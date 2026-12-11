using ShareSystemChecker.Web.Server.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<HostRedirectOptions>(builder.Configuration.GetSection("HostRedirect"));

var app = builder.Build();

// HTTPS 強制 + ドメイン補完（IIS のサブフォルダでは PathBase が自動設定される）
app.UseMiddleware<HostRedirectMiddleware>();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseDefaultFiles();
app.MapStaticAssets();

// API は後続タスクで追加する

app.MapFallbackToFile("/index.html");

app.Run();
