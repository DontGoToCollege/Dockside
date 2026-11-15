using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Dockside.Core;

namespace Dockside;

public partial class App : Application
{
    Mutex? single;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Contains("--selftest"))
        {
            Shutdown(await SelfTest.Run(e.Args.Contains("full")));
            return;
        }

        if (e.Args.Contains("--background"))
        {
            // Sign-in: switch the engine on (apps set to keep running come back by themselves) and leave no window behind.
            try
            {
                if (await Engine.GetState() == EngineState.Stopped) await Engine.Start();
            }
            catch { /* nobody is watching; opening Dockside will show what's wrong */ }
            Shutdown();
            return;
        }

        single = new Mutex(true, "Dockside-SingleInstance", out var first);
        if (!first)
        {
            var me = Environment.ProcessId;
            foreach (var other in Process.GetProcessesByName("Dockside").Where(p => p.Id != me && p.MainWindowHandle != IntPtr.Zero))
            {
                ShowWindow(other.MainWindowHandle, 9); // 9 = restore if minimised
                SetForegroundWindow(other.MainWindowHandle);
            }
            Shutdown();
            return;
        }

        // Something unexpected should say so and let the person carry on, never make the window vanish.
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "Dockside ran into a problem", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };

        Theme.Apply(Resources);
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int command);
}
