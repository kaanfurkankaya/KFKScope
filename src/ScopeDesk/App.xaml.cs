using System.IO;
using System.Windows;
namespace ScopeDesk;
public partial class App : Application
{
    private void AppStartup(object sender, StartupEventArgs e)
    {
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => Theme.ApplyCaption((Window)sender)));
        DispatcherUnhandledException += (_, args) => { MessageBox.Show(args.Exception.Message, "KFKScope"); args.Handled = true; };
        var window = new MainWindow(); MainWindow = window; window.Show();
        if (e.Args.Contains("--demo")) window.Loaded += (_, _) => window.StartDemo();
        var testIndex = Array.IndexOf(e.Args, "--self-test");
        if (testIndex >= 0)
            window.Loaded += async (_, _) => {
                try { await window.SelfTest(e.Args.Length > testIndex + 1 ? e.Args[testIndex + 1] : Path.Combine(AppContext.BaseDirectory, "qa")); Shutdown(0); }
                catch (Exception ex) { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "self-test-error.txt"), ex.ToString()); Shutdown(1); }
            };
    }
}
