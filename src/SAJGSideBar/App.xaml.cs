using System.IO;
using System.IO.Pipes;
using System.Diagnostics;
using System.Text;
using System.Windows;
using SAJGSideBar.Services;

namespace SAJGSideBar;

public partial class App : Application
{
    private const string SingleInstanceMutexName = "SA JG-SideBar.SingleInstance";
    private const string LaunchPipeName = "SA JG-SideBar.Launch";
    private const string ShowPipeMessage = "show";
    private const string ExitPipeMessage = "exit";
    private Mutex? _singleInstanceMutex;
    private CancellationTokenSource? _pipeServerCancellation;
    private MainWindow? _mainWindow;
    private bool _ownsSingleInstanceMutex;

    private async void Application_Startup(object sender, StartupEventArgs e)
    {
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var isFirstInstance);
        _ownsSingleInstanceMutex = isFirstInstance;
        if (!isFirstInstance)
        {
            if (await SignalExistingInstanceAsync(ShowPipeMessage))
            {
                Shutdown();
                Environment.Exit(0);
                return;
            }

            TerminateStaleInstances();
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out isFirstInstance);
            _ownsSingleInstanceMutex = isFirstInstance;
            if (!isFirstInstance)
            {
                Shutdown();
                Environment.Exit(0);
                return;
            }
        }

        _pipeServerCancellation = new CancellationTokenSource();
        _mainWindow = new MainWindow();
        MainWindow = _mainWindow;
        _mainWindow.Show();
        _ = ListenForLaunchSignalsAsync(_pipeServerCancellation.Token);
    }

    private void Application_Exit(object sender, ExitEventArgs e)
    {
        _pipeServerCancellation?.Cancel();
        _pipeServerCancellation?.Dispose();
        if (_ownsSingleInstanceMutex)
        {
            _singleInstanceMutex?.ReleaseMutex();
        }

        _singleInstanceMutex?.Dispose();
    }

    private static async Task<bool> SignalExistingInstanceAsync(string message)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                await using var client = new NamedPipeClientStream(".", LaunchPipeName, PipeDirection.Out);
                await client.ConnectAsync(220);
                var payload = Encoding.UTF8.GetBytes(message);
                await client.WriteAsync(payload);
                await client.FlushAsync();
                return true;
            }
            catch (IOException)
            {
                await Task.Delay(120);
            }
            catch (TimeoutException)
            {
                await Task.Delay(120);
            }
        }

        return false;
    }

    private static void TerminateStaleInstances()
    {
        var currentProcessId = Environment.ProcessId;
        foreach (var processName in new[] { AppPaths.AppProcessName, "SAJGSideBar", "EdgeStandaloneSidebar" })
        {
            foreach (var process in Process.GetProcessesByName(processName))
            {
                try
                {
                    if (process.Id == currentProcessId)
                    {
                        continue;
                    }

                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(1200);
                }
                catch (InvalidOperationException)
                {
                }
                catch (System.ComponentModel.Win32Exception)
                {
                }
            }
        }
    }

    private async Task ListenForLaunchSignalsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    LaunchPipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(cancellationToken);
                var buffer = new byte[32];
                var bytesRead = await server.ReadAsync(buffer, cancellationToken);
                var message = Encoding.UTF8.GetString(buffer, 0, bytesRead).Trim();
                Dispatcher.Invoke(() =>
                {
                    if (string.Equals(message, ExitPipeMessage, StringComparison.OrdinalIgnoreCase))
                    {
                        _mainWindow?.Close();
                        Shutdown();
                        return;
                    }

                    _mainWindow?.RevealFromExternalLaunch();
                });
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
            }
        }
    }
}
