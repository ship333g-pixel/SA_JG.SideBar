using System.IO;

namespace SAJGSideBar.Services;

public static class AppPaths
{
    public const string AppDisplayName = "SA JG-SideBar";
    public const string AppProcessName = "SA JG-SideBar";
    public const string AppDataFolderName = "SA JG-SideBar";
    private const string LegacyAppDataFolderName = "EdgeStandaloneSidebar";

    public static string GetAppDataRoot()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var root = Path.Combine(appData, AppDataFolderName);
        var legacyRoot = Path.Combine(appData, LegacyAppDataFolderName);

        Directory.CreateDirectory(root);
        if (Directory.Exists(legacyRoot) && !Directory.EnumerateFileSystemEntries(root).Any())
        {
            CopyDirectoryBestEffort(legacyRoot, root);
        }

        return root;
    }

    public static string GetAppDataPath(params string[] parts)
    {
        return Path.Combine(new[] { GetAppDataRoot() }.Concat(parts).ToArray());
    }

    public static void CopyDirectoryBestEffort(string source, string destination)
    {
        Directory.CreateDirectory(destination);

        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            var targetDirectory = Path.Combine(destination, Path.GetRelativePath(source, directory));
            Directory.CreateDirectory(targetDirectory);
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var targetFile = Path.Combine(destination, Path.GetRelativePath(source, file));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
                File.Copy(file, targetFile, overwrite: false);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
