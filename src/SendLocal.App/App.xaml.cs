using System.Windows;

namespace SendLocal.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "SendLocal gặp lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = MainWindow is { IsLoaded: true };
        };
        base.OnStartup(e);
    }
}
