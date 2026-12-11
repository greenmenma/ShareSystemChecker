var builder = Host.CreateApplicationBuilder(args);

// Windows サービスとして動作できるようにする（コンソール実行も可）
// UseWindowsService は後続タスクで Microsoft.Extensions.Hosting.WindowsServices を追加して有効化する

var host = builder.Build();
host.Run();
