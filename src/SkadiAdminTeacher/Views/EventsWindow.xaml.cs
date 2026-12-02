using System.Windows;

namespace SkadiAdminTeacher;

/// <summary>Полный журнал событий (последние 1000 записей).</summary>
public partial class EventsWindow : Window
{
    public EventsWindow()
    {
        InitializeComponent();
        LoadEvents();
    }

    private void LoadEvents()
    {
        using var db = new Data.SkadiDb();
        var names = db.Machines.ToDictionary(m => m.MachineId, m => m.Hostname);
        var events = db.Events.OrderByDescending(e => e.CreatedAt).Take(1000).ToList();
        EventsGrid.ItemsSource = events.Select(e => MainWindow.ToRow(e, names)).ToList();
        CountText.Text = $"показано {events.Count} записей";
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => LoadEvents();
}
