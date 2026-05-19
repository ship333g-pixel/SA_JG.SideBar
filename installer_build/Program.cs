using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace SAJGSidebarInstaller;

internal static class Program
{
    private const string AppProcessName = "SA JG-SideBar";
    private const string LaunchPipeName = "SA JG-SideBar.Launch";
    private const string InstalledExeName = "SA JG-SideBar.exe";

    [STAThread]
    private static int Main()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "SAJGSidebarInstaller_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            ExtractPayload(tempDir);

            var installDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs",
                "SA JG-SideBar");
            Directory.CreateDirectory(installDir);

            StopRunningSidebar();
            EnsureWebView2Runtime(tempDir);
            CopyPayload(tempDir, installDir);
            RemoveLegacyItems();
            CreateShortcuts(installDir);

            Process.Start(new ProcessStartInfo(Path.Combine(installDir, InstalledExeName))
            {
                UseShellExecute = true,
                WorkingDirectory = installDir
            });

            return 0;
        }
        catch (Exception ex)
        {
            MessageBox(IntPtr.Zero, ex.Message, "SA JG-SideBar Installer", 0x00000010);
            return 1;
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    private static void ExtractPayload(string tempDir)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("SAJGSidebarPayload.zip")
            ?? throw new InvalidOperationException("Installer payload is missing.");
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        archive.ExtractToDirectory(tempDir, overwriteFiles: true);
    }

    private static void EnsureWebView2Runtime(string tempDir)
    {
        if (IsWebView2RuntimeInstalled())
        {
            return;
        }

        var installerPath = Path.Combine(tempDir, "MicrosoftEdgeWebview2Setup.exe");
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("MicrosoftEdgeWebview2Setup.exe")
            ?? throw new InvalidOperationException("WebView2 runtime installer is missing."))
        using (var fileStream = File.Create(installerPath))
        {
            stream.CopyTo(fileStream);
        }

        using var process = Process.Start(new ProcessStartInfo(installerPath)
        {
            Arguments = "/silent /install",
            UseShellExecute = true,
            WorkingDirectory = tempDir
        });

        process?.WaitForExit();
        if (!IsWebView2RuntimeInstalled())
        {
            throw new InvalidOperationException("Microsoft Edge WebView2 Runtime could not be installed. Check the internet connection and try again.");
        }
    }

    private static bool IsWebView2RuntimeInstalled()
    {
        const string runtimeGuid = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        var registryPaths = new[]
        {
            $@"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{runtimeGuid}",
            $@"SOFTWARE\Microsoft\EdgeUpdate\Clients\{runtimeGuid}"
        };

        foreach (var path in registryPaths)
        {
            if (HasValidWebView2Version(Registry.LocalMachine, path) ||
                HasValidWebView2Version(Registry.CurrentUser, path))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasValidWebView2Version(RegistryKey root, string path)
    {
        using var key = root.OpenSubKey(path);
        var version = key?.GetValue("pv") as string;
        return !string.IsNullOrWhiteSpace(version) && version != "0.0.0.0";
    }

    private static void StopRunningSidebar()
    {
        SendExitSignal();
        foreach (var processName in new[] { AppProcessName, "SAJGSideBar", "EdgeStandaloneSidebar" })
        {
            foreach (var process in Process.GetProcessesByName(processName))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(1500);
                }
                catch
                {
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
    }

    private static void SendExitSignal()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", LaunchPipeName, PipeDirection.Out);
            client.Connect(800);
            var payload = Encoding.UTF8.GetBytes("exit");
            client.Write(payload, 0, payload.Length);
            client.Flush();
            Thread.Sleep(1200);
        }
        catch
        {
        }
    }

    private static void CopyPayload(string tempDir, string installDir)
    {
        foreach (var filePath in Directory.EnumerateFiles(tempDir, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(tempDir, filePath);
            var targetPath = Path.Combine(installDir, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            File.Copy(filePath, targetPath, overwrite: true);
        }
    }

    private static void RemoveLegacyItems()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var startup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        TryDeleteFile(Path.Combine(desktop, "Edge Standalone Sidebar.lnk"));
        TryDeleteFile(Path.Combine(startup, "Edge Standalone Sidebar.lnk"));
        TryDeleteDirectory(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "EdgeStandaloneSidebar"));
    }

    private static void CreateShortcuts(string installDir)
    {
        var installedExe = Path.Combine(installDir, InstalledExeName);
        CreateShortcut(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "SA JG-SideBar.lnk"),
            installedExe,
            installDir);
        CreateShortcut(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "SA JG-SideBar.lnk"),
            installedExe,
            installDir);
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string workingDirectory)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("Windows Script Host is not available.");
        var shell = Activator.CreateInstance(shellType)
            ?? throw new InvalidOperationException("Could not create shortcut service.");
        try
        {
            dynamic shortcut = shellType.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                null,
                shell,
                new object[] { shortcutPath })!;
            shortcut.TargetPath = targetPath;
            shortcut.WorkingDirectory = workingDirectory;
            shortcut.Description = "SA JG-SideBar";
            shortcut.Save();
        }
        finally
        {
            if (Marshal.IsComObject(shell))
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);
}
