using System.Drawing;
using System.Windows;
using SkadiAdminTeacher.Data;
using SkadiAdminTeacher.Server;
using WinForms = System.Windows.Forms;

namespace SkadiAdminTeacher;

public partial class App : System.Windows.Application
{
    private readonly CancellationTokenSource _serverStop = new();
    private WinForms.NotifyIcon? _tray;
    private MainWindow? _main;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        SkadiDb.Initialize();
        FileTransfer.CleanupOldBatches();
        _ = Task.Run(() => TeacherServer.StartAsync(_serverStop.Token));

        _main = new MainWindow();
        _main.Show();

        var iconStream = GetResourceStream(
            new Uri("pack://application:,,,/Resources/icon.ico"))!.Stream;
        _tray = new WinForms.NotifyIcon
        {
            Icon = new Icon(iconStream),
            Text = "Skadi Teacher",
            Visible = true,
            ContextMenuStrip = new WinForms.ContextMenuStrip()
        };
        _tray.ContextMenuStrip.Items.Add("Открыть", null, (_, _) => ShowMain());
        _tray.ContextMenuStrip.Items.Add("Выход", null, (_, _) => ExitApp());
        _tray.DoubleClick += (_, _) => ShowMain();
    }

    public void ShowMain()
    {
        if (_main == null) return;
        _main.Show();
        _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    public void ExitApp()
    {
        if (_tray != null) _tray.Visible = false;
        _serverStop.Cancel();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        base.OnExit(e);
    }
}
