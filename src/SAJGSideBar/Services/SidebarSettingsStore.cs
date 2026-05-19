using System.IO;
using System.Text.Json;
using SAJGSideBar.Models;

namespace SAJGSideBar.Services;

public sealed class SidebarSettingsStore
{
    private const int FileRetryCount = 8;
    private static readonly TimeSpan FileRetryDelay = TimeSpan.FromMilliseconds(120);
    private readonly string _filePath;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public SidebarSettingsStore()
    {
        _filePath = AppPaths.GetAppDataPath("settings.json");
    }

    public async Task<SidebarSettings> LoadAsync()
    {
        if (!File.Exists(_filePath))
        {
            var defaults = new SidebarSettings();
            await SaveAsync(defaults);
            return defaults;
        }

        for (var attempt = 1; attempt <= FileRetryCount; attempt++)
        {
            try
            {
                await using var stream = new FileStream(
                    _filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    4096,
                    useAsync: true);

                if (stream.Length == 0)
                {
                    return new SidebarSettings();
                }

                return await JsonSerializer.DeserializeAsync<SidebarSettings>(stream, JsonOptions)
                       ?? new SidebarSettings();
            }
            catch (IOException) when (attempt < FileRetryCount)
            {
                await Task.Delay(FileRetryDelay);
            }
            catch (JsonException) when (attempt < FileRetryCount)
            {
                await Task.Delay(FileRetryDelay);
            }
        }

        return new SidebarSettings();
    }

    public async Task SaveAsync(SidebarSettings settings)
    {
        var tempPath = Path.Combine(
            Path.GetDirectoryName(_filePath)!,
            $"{Path.GetFileName(_filePath)}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");

        await using (var stream = new FileStream(
                         tempPath,
                         FileMode.CreateNew,
                         FileAccess.Write,
                         FileShare.Read,
                         4096,
                         useAsync: true))
        {
            await JsonSerializer.SerializeAsync(stream, settings, JsonOptions);
        }

        await ReplaceFileWithRetryAsync(tempPath);
    }

    private async Task ReplaceFileWithRetryAsync(string tempPath)
    {
        for (var attempt = 1; attempt <= FileRetryCount; attempt++)
        {
            try
            {
                if (File.Exists(_filePath))
                {
                    File.Replace(tempPath, _filePath, null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempPath, _filePath);
                }

                return;
            }
            catch (IOException) when (attempt < FileRetryCount)
            {
                await Task.Delay(FileRetryDelay);
            }
            catch (UnauthorizedAccessException) when (attempt < FileRetryCount)
            {
                await Task.Delay(FileRetryDelay);
            }
        }

        try
        {
            File.Copy(tempPath, _filePath, overwrite: true);
            File.Delete(tempPath);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
