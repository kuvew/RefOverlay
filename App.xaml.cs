using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace RefOverlay;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        // See-through windows are slow on the GPU path (about 200 ms per resize, measured on an RX 9070 XT),
        // where the control panel also came up blank. Software rendering fixes both.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        // An image path on the command line (e.g. "Open with" or drag onto the exe) is opened right away.
        var window = new MainWindow(e.Args.FirstOrDefault());
        MainWindow = window;
        window.Show();
    }

    static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Never take the overlay down in the middle of a drawing session.
        MessageBox.Show($"發生錯誤，但程式會繼續執行：\n{e.Exception.Message}",
            "繪圖參考疊圖", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
