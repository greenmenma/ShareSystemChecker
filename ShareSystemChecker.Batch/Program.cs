using ShareSystemChecker.Batch;

var host = BatchHost.CreateBuilder(args).Build();
host.Run();
