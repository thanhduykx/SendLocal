using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace SendLocal.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();
    private PhoneWindow? _phoneWindow;

    public MainWindow()
    {
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        DataContext = _viewModel;
        _viewModel.AttentionNeeded += FlashTaskbar;
        _viewModel.PhonePageRequested += ShowPhoneWindow;
        // Files dropped onto the exe icon in Explorer arrive as command-line arguments.
        _viewModel.AddPaths(Environment.GetCommandLineArgs().Skip(1).Where(System.IO.Path.Exists).Select(System.IO.Path.GetFullPath));
    }

    private void OnNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        e.Handled = true;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) _viewModel.AddPaths(paths);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_viewModel.HasActiveTransfers && MessageBox.Show(
                this, "Đang truyền hoặc chia sẻ file. Thoát sẽ dừng lại. Vẫn thoát?", "SendLocal",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            e.Cancel = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        // On a pool thread: the transfers being cancelled must not wait for this (blocked) UI thread.
        Task.Run(async () => await _viewModel.DisposeAsync()).Wait(TimeSpan.FromSeconds(5));
    }

    private void ShowPhoneWindow(PhoneViewModel phone)
    {
        _phoneWindow?.Close();
        _phoneWindow = new PhoneWindow(phone) { Owner = this };
        _phoneWindow.Show();
    }

    private void FlashTaskbar()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!IsActive) FlashWindow(new WindowInteropHelper(this).Handle, true);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindow(nint window, [MarshalAs(UnmanagedType.Bool)] bool invert);
}
