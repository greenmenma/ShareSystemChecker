// デバッグ用 Aspire AppHost
// Server（ASP.NET Core）・Client（Vite 開発サーバー）・Batch（Worker Service）を同時に起動する
var builder = DistributedApplication.CreateBuilder(args);

// Aspire から起動するときは SpaProxy を無効にする（Vite は下の client リソースで起動するため）
var server = builder.AddProject<Projects.ShareSystemChecker_Web_Server>("server")
    .WithEnvironment("ASPNETCORE_HOSTINGSTARTUPASSEMBLIES", "");

// Vite 開発サーバー。/api は vite.config.ts のプロキシで server に転送する
// Vite は vite.config.ts で開発証明書を使い HTTPS で待ち受けるので、エンドポイントも https にする
builder.AddViteApp("client", "../ShareSystemChecker.Web.Client")
    .WithEndpoint("http", e =>
    {
        e.UriScheme = "https";
        e.Port = 52741;
    })
    .WithReference(server)
    .WaitFor(server)
    .WithExternalHttpEndpoints();

// 監視バッチ（Windows サービスとして発行する Worker）
builder.AddProject<Projects.ShareSystemChecker_Batch>("batch");

builder.Build().Run();
