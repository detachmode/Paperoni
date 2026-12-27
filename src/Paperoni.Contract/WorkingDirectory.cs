using System.Text.Json;

namespace Paperoni.Contract;

public class WorkingDirectory
{
    private const string AlbumIdSequenceFile = ".next-album-id";
    private static readonly JsonSerializerOptions s_writeOptions = new() { WriteIndented = true };
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    public string? PaperoniWorkingDirectory { private get; init; }

    public string BasePath =>
        PaperoniWorkingDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".paperoni");

    public string GetAlbumDirectory(int messageId)
    {
        return Path.Combine(BasePath, messageId.ToString());
    }

    public int AllocateAlbumId()
    {
        _semaphore.Wait();
        try
        {
            Directory.CreateDirectory(BasePath);

            var maxExisting = 0;
            foreach (var dir in Directory.EnumerateDirectories(BasePath))
            {
                if (int.TryParse(Path.GetFileName(dir), out var existingId) && existingId > maxExisting)
                {
                    maxExisting = existingId;
                }
            }

            var sequencePath = Path.Combine(BasePath, AlbumIdSequenceFile);
            var lastAllocated = 0;
            if (File.Exists(sequencePath) &&
                int.TryParse(File.ReadAllText(sequencePath).Trim(), out var persisted) &&
                persisted > 0)
            {
                lastAllocated = persisted;
            }

            var nextId = Math.Max(maxExisting, lastAllocated) + 1;
            var tempPath = sequencePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tempPath, nextId.ToString());
                File.Move(tempPath, sequencePath, true);
            }
            catch
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }

                throw;
            }

            Directory.CreateDirectory(GetAlbumDirectory(nextId));
            return nextId;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public string RequireWorkingDirectory(int messageId)
    {
        var path = GetAlbumDirectory(messageId);
        Directory.CreateDirectory(path);

        return path;
    }

    public async Task WriteData<T>(int messageId, T data, CancellationToken stoppingToken = default)
    {
        await _semaphore.WaitAsync(stoppingToken);
        try
        {
            var workDir = RequireWorkingDirectory(messageId);
            var path = Path.Combine(workDir, typeof(T).Name + ".json");
            var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var json = JsonSerializer.Serialize(data, s_writeOptions);
            try
            {
                await File.WriteAllTextAsync(tempPath, json, stoppingToken);
                File.Move(tempPath, path, true);
            }
            catch
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }

                throw;
            }
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task<T> RequireData<T>(int messageId, CancellationToken stoppingToken = default) where T : class
    {
        return await GetData<T>(messageId, stoppingToken) ??
               throw new ArgumentException("Didn't find json for data of " + typeof(T).Name);
    }

    public async Task<T?> GetData<T>(int messageId, CancellationToken stoppingToken = default) where T : class
    {
        await _semaphore.WaitAsync(stoppingToken);
        try
        {
            var path = Path.Combine(GetAlbumDirectory(messageId), typeof(T).Name + ".json");

            if (!File.Exists(path))
            {
                return null;
            }

            var json = await File.ReadAllTextAsync(path, stoppingToken);
            return JsonSerializer.Deserialize<T>(json);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public void DeleteAlbumDirectory(int messageId)
    {
        var path = GetAlbumDirectory(messageId);
        if (Directory.Exists(path))
        {
            Directory.Delete(path, true);
        }
    }
}
