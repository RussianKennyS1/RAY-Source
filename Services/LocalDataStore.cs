
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using RAY.Models;

namespace RAY.Services;

public sealed class LocalDataStore
{
    private readonly string _folderPath;
    private readonly string _filePath;
    private readonly string _tempPath;

    private readonly SemaphoreSlim _lock = new(1, 1);

    private readonly JsonSerializerOptions _options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public LocalDataStore()
    {
        _folderPath = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "RAY");

        _filePath = Path.Combine(_folderPath, "data.json");
        _tempPath = Path.Combine(_folderPath, "data.tmp");
    }

    public string StoragePath => _filePath;

    public async Task<LocalData> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);

        try
        {
            Directory.CreateDirectory(_folderPath);

            if (!File.Exists(_filePath))
                return new LocalData();

            await using var stream = new FileStream(
                _filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                81920,
                useAsync: true);

            return await JsonSerializer.DeserializeAsync<LocalData>(
                stream,
                _options,
                cancellationToken) ?? new LocalData();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveAsync(
        LocalData data,
        CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);

        try
        {
            Directory.CreateDirectory(_folderPath);

            await using (var stream = new FileStream(
                _tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                81920,
                useAsync: true))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    data,
                    _options,
                    cancellationToken);

                await stream.FlushAsync(cancellationToken);
            }

            File.Move(_tempPath, _filePath, overwrite: true);
        }
        finally
        {
            _lock.Release();
        }
    }
}

public sealed class LocalData
{
    public List<Conversation> Conversations { get; set; } = new();

    public List<MemoryEntry> Memories { get; set; } = new();
}
