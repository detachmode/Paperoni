using Paperoni;
using Paperoni.Ai;
using Paperoni.AlbumProcessing;
using Paperoni.AlbumProcessing.Workers;
using Paperoni.Contract;
using Paperoni.Diagnostics;
using Paperoni.ImageProcessing;
using Paperoni.Telegram;
using Paperoni.Web;

if (args.Contains(WorkerEntrypoint.ValidateScriptArg))
{
    return await WorkerEntrypoint.RunValidateScriptAsync(args);
}

if (args.Contains(WorkerEntrypoint.ProcessAlbumArg))
{
    return await WorkerEntrypoint.RunProcessAlbumAsync(args, TelegramRegistration.AddWorkerNotifications);
}

Console.WriteLine($"Paperoni starting...");

var lockFilePath = Path.Combine(Path.GetTempPath(), "Paperoni.lock");
FileStream? lockFile;
try
{
    lockFile = new FileStream(lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
}
catch (IOException)
{
    Console.Error.WriteLine("Another instance of Paperoni is already running.");
    return 1;
}

SplashScreen.Render();

using var _ = lockFile;

var builder = Host.CreateApplicationBuilder(args);

var workingDir = builder.Services.AddPaperoniWorkingDirectory(builder.Configuration);
builder.Services.AddDiagnostics(builder.Configuration);
builder.Services.AddAiSettings(builder.Configuration);
builder.Services.AddImageProcessingSettings(builder.Configuration);
builder.Services.AddDaemonAlbumProcessor(builder.Configuration);
builder.Services.AddPaperoniTelegram(builder.Configuration);
builder.Services.AddPaperoniWeb(builder.Configuration);
builder.Services.AddPaperoniTelemetry(workingDir);

using var host = builder.Build();

await WorkerEntrypoint.ValidatePipelineScriptAsync();

host.Run();
return 0;
