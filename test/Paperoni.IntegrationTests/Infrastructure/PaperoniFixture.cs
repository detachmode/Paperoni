using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Xunit.Abstractions;

namespace Paperoni.IntegrationTests.Infrastructure;

internal sealed class PaperoniFixture : IAsyncDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("paperoni-integration-");
    private bool _aiStarted;
    private Process? _daemon;

    public PaperoniFixture(ITestOutputHelper output)
    {
        _output = output;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestPipeline.csx"), Script);
    }

    public int AiTimeoutSeconds { get; set; } = 30;
    public int AiMaxPages { get; set; } = 2;
    public FakeAiServer Ai { get; } = new();
    public HttpClient Client { get; } = new() { Timeout = TimeSpan.FromSeconds(10) };
    public string Work => Path.Combine(_root.FullName, "work");
    public string Published => Path.Combine(_root.FullName, "published");
    public string Script => Path.Combine(_root.FullName, "Pipeline.csx");

    public async ValueTask DisposeAsync()
    {
        await StopDaemonAsync();
        Client.Dispose();
        await Ai.DisposeAsync();
        _root.Delete(true);
    }

    public Task StartAsync()
    {
        return EnsureStartedAsync();
    }

    public async Task EnsureStartedAsync()
    {
        if (_daemon is not null)
        {
            return;
        }

        if (!_aiStarted)
        {
            await Ai.StartAsync();
            _aiStarted = true;
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            Client.BaseAddress = new Uri($"http://127.0.0.1:{port}");
            Client.DefaultRequestHeaders.Add("X-Paperoni", "1");
        }

        await StartDaemonAsync();
    }

    private async Task StartDaemonAsync()
    {
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { Path.Combine(AppContext.BaseDirectory, "Paperoni.dll") },
            WorkingDirectory = _root.FullName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        // Isolate the per-machine lock as well as the albums, log files and publishing targets.
        // Environment keys are case-sensitive on Unix, configuration keys are not.
        // Never inherit developer credentials or conflicting AI__Endpoint / Ai__Endpoint values.
        var env = start.Environment;
        env.Clear();
        foreach (var name in new[] { "PATH", "SystemRoot", "DOTNET_ROOT", "DOTNET_ROLL_FORWARD", "LD_LIBRARY_PATH" })
        {
            if (Environment.GetEnvironmentVariable(name) is { } value)
            {
                env[name] = value;
            }
        }

        env["HOME"] = env["USERPROFILE"] = _root.FullName;
        env["HTTP_PROXY"] = env["HTTPS_PROXY"] = "http://127.0.0.1:1";
        env["NO_PROXY"] = "127.0.0.1";
        env["TMPDIR"] = env["TMP"] = env["TEMP"] = _root.FullName;
        env["DOTNET_ENVIRONMENT"] = "Production";
        env["PaperoniWorkingDirectory"] = Work;
        env["AlbumProcessing__MarkdownOutputPath"] = env["AlbumProcessing__PdfOutputPath"] = Published;
        env["AlbumProcessing__TestMode"] = "false";
        env["AlbumProcessing__ScriptFilePath"] = Script;
        env["Diagnostics__LogPath"] = Work;
        env["Telegram__Enabled"] = env["SmokeTestInPipeline"] = "false";
        env["Web__Address"] = "127.0.0.1";
        env["Web__Port"] = Client.BaseAddress!.Port.ToString();
        env["Ai__Endpoint"] = Ai.Endpoint;
        env["Ai__ApiKey"] = "local-test";
        env["Ai__Model"] = "local-test";
        env["Ai__TimeoutSeconds"] = AiTimeoutSeconds.ToString();
        env["Ai__MaxRetries"] = "1";
        env["Ai__MaxPages"] = AiMaxPages.ToString();

        Assert.Equal("127.0.0.1", new Uri(env["Ai__Endpoint"]!).Host);
        _daemon = Process.Start(start)!;
        _daemon.OutputDataReceived += Log;
        _daemon.ErrorDataReceived += Log;
        _daemon.BeginOutputReadLine();
        _daemon.BeginErrorReadLine();
        await WaitUntilAsync(async () =>
        {
            try
            {
                using var response = await Client.GetAsync("/config");
                return response.IsSuccessStatusCode;
            }
            catch (HttpRequestException)
            {
                return false;
            }
        }, "daemon startup");
    }

    private void Log(object sender, DataReceivedEventArgs args)
    {
        if (args.Data is not null)
        {
            _output.WriteLine(args.Data);
        }
    }

    public async Task RestartAsync()
    {
        await StopDaemonAsync();
        AiTimeoutSeconds = 30;
        await StartDaemonAsync();
    }

    public async Task<int> UploadAsync(params string[] images)
    {
        await EnsureStartedAsync();
        using var form = new MultipartFormDataContent();
        foreach (var image in images)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Images", image);
            form.Add(new ByteArrayContent(await File.ReadAllBytesAsync(path)), "files", image);
        }

        using var response = await Client.PostAsync("/albums", form);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    public async Task RedoAsync(int id, params string[] images)
    {
        var files = images.Length > 0 ? images : ["example-doc.png"];
        using var form = new MultipartFormDataContent();
        foreach (var image in files)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Images", image);
            form.Add(new ByteArrayContent(await File.ReadAllBytesAsync(path)), "files", image);
        }

        using var response = await Client.PutAsync($"/albums/{id}", form);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    public async Task<JsonElement> WaitForStatusAsync(int id, string expected)
    {
        JsonElement album = default;
        await WaitUntilAsync(async () =>
            {
                var albums = await Client.GetFromJsonAsync<JsonElement[]>("/albums");
                album = albums!.SingleOrDefault(a => a.GetProperty("id").ToString() == id.ToString());
                if (album.ValueKind == JsonValueKind.Undefined)
                {
                    return false;
                }

                var status = album.GetProperty("status").GetString();
                if (status == "Failed" && expected == "Ready")
                {
                    Assert.Fail($"Processing failed: {album}");
                }

                return status == expected;
            }, $"album {id} to reach {expected}");
        return album;
    }

    public async Task WaitUntilAsync(Func<Task<bool>> condition, string description)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(60))
        {
            if (_daemon!.HasExited)
            {
                Assert.Fail($"Daemon exited with code {_daemon.ExitCode} while waiting for {description}.");
            }

            if (await condition())
            {
                return;
            }

            await Task.Delay(100);
        }

        Assert.Fail($"Timed out waiting for {description}. AI requests: {Ai.Requests.Count}");
    }

    private async Task StopDaemonAsync()
    {
        if (_daemon is null)
        {
            return;
        }

        if (!_daemon.HasExited)
        {
            _daemon.Kill(true);
        }

        await _daemon.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        _daemon.Dispose();
        _daemon = null;
    }
}
