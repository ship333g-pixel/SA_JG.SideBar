using System.IO;
using System.Text.Json;
using SAJGSideBar.Models;

namespace SAJGSideBar.Services;

public sealed class BookmarkStore
{
    private const int FileRetryCount = 8;
    private static readonly TimeSpan FileRetryDelay = TimeSpan.FromMilliseconds(120);
    private readonly string _filePath;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public BookmarkStore()
    {
        _filePath = AppPaths.GetAppDataPath("bookmarks.json");
    }

    public async Task<IList<SidebarBookmark>> LoadAsync()
    {
        if (!File.Exists(_filePath))
        {
            var defaults = new List<SidebarBookmark>
            {
                Create("Copilot", "https://copilot.microsoft.com"),
                Create("Outlook", "https://outlook.live.com"),
                Create("Microsoft To Do", "https://to-do.office.com")
            };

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
                    return new List<SidebarBookmark>();
                }

                return await JsonSerializer.DeserializeAsync<IList<SidebarBookmark>>(stream, JsonOptions)
                       ?? new List<SidebarBookmark>();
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

        return new List<SidebarBookmark>();
    }

    public async Task SaveAsync(IList<SidebarBookmark> bookmarks)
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
            await JsonSerializer.SerializeAsync(stream, bookmarks, JsonOptions);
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

    public static SidebarBookmark Create(string title, string url, string iconUrl = "")
    {
        var normalized = NormalizeUrl(url);
        var host = new Uri(normalized).Host;

        return new SidebarBookmark
        {
            Title = string.IsNullOrWhiteSpace(title) ? host : title.Trim(),
            Url = normalized,
            CurrentUrl = normalized,
            IconUrl = string.IsNullOrWhiteSpace(iconUrl)
                ? $"https://www.google.com/s2/favicons?domain={Uri.EscapeDataString(host)}&sz=64"
                : iconUrl
        };
    }

    public static string NormalizeUrl(string url)
    {
        var trimmed = url.Trim();
        return trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : $"https://{trimmed}";
    }
}
