var builder = Host.CreateApplicationBuilder(args);

// Windows サービスとしての動作は後続タスクで有効化する
// （Microsoft.Extensions.Hosting.WindowsServices を追加して UseWindowsService を呼ぶ）

var host = builder.Build();
host.Run();
