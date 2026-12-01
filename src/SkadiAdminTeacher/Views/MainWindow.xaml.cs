using System.Windows;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using SkadiAdminTeacher.Data;

namespace SkadiAdminTeacher;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer;

    private class MachineTile
    {
        public string MachineId { get; set; } = "";
        public string Hostname { get; set; } = "";
        public bool Online { get; set; }
        public string ProfileName { get; set; } = "";
        public string VersionStatus { get; set; } = "";
        public bool ConfigOutdated { get; set; }
        public string UnlockStatus { get; set; } = "";
        public bool HasTransfer { get; set; }
        public double TransferPercent { get; set; }
        public string TransferStatus { get; set; } = "";
    }

    private class EventRow
    {
        public string Time { get; set; } = "";
        public string Machine { get; set; } = "";
        public string Type { get; set; } = "";
        public string Details { get; set; } = "";
    }

    public MainWindow()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Refresh();
    }

    private void Refresh()
    {
        using var db = new SkadiDb();

        var profiles = db.Profiles.OrderBy(p => p.Name).ToList();
        var selectedProfile = (ProfileCombo.SelectedItem as Profile)?.Id;
        ProfileCombo.ItemsSource = profiles;
        if (selectedProfile != null)
            ProfileCombo.SelectedItem = profiles.FirstOrDefault(p => p.Id == selectedProfile);
        else if (ProfileCombo.SelectedItem == null)
            ProfileCombo.SelectedIndex = profiles.Count > 0 ? 0 : -1;

        var machines = db.Machines.Include(m => m.Profile)
            .OrderBy(m => m.Hostname).ToList();
        var selected = MachinesList.SelectedItems.Cast<MachineTile>()
            .Select(r => r.MachineId).ToHashSet();

        var tiles = machines.Select(m =>
        {
            var online = (DateTime.UtcNow - m.LastSeen).TotalSeconds < 90;
            var unlocked = m.UnlockUntil.HasValue && m.UnlockUntil > DateTime.UtcNow;
            var custom = m.CustomRulesJson != null;
            var expectedVersion = custom ? m.CustomConfigVersion : m.Profile?.Version ?? 0;
            var hasConfig = custom || m.Profile != null;
            return new MachineTile
            {
                MachineId = m.MachineId,
                Hostname = m.Hostname,
                Online = online,
                ProfileName = custom ? "Пользовательский" : m.Profile?.Name ?? "без профиля",
                VersionStatus = !hasConfig ? ""
                    : m.CurrentVersion >= expectedVersion
                        ? $"конфиг v{m.CurrentVersion}"
                        : $"конфиг v{m.CurrentVersion} → v{expectedVersion}",
                ConfigOutdated = hasConfig && m.CurrentVersion < expectedVersion,
                UnlockStatus = unlocked
                    ? $"разблокирована до {m.UnlockUntil!.Value.ToLocalTime():HH:mm}"
                    : ""
            };
        }).ToList();

        // Прогресс файловой рассылки: последняя партия каждой машины (младше суток).
        var cutoff = DateTime.UtcNow.AddHours(-24);
        var batches = db.FileBatches.Where(b => b.CreatedAt > cutoff)
            .OrderByDescending(b => b.CreatedAt).ToList();
        var progresses = db.FileProgresses.ToList()
            .GroupBy(p => (p.BatchId, p.MachineId))
            .ToDictionary(g => g.Key, g => g.First());

        foreach (var tile in tiles)
        {
            var batch = batches.FirstOrDefault(
                b => Server.FileTransfer.Targets(b).Contains(tile.MachineId));
            if (batch == null) continue;

            progresses.TryGetValue((batch.BatchId, tile.MachineId), out var p);
            tile.HasTransfer = true;
            if (p == null)
            {
                tile.TransferStatus = "файлы: в очереди…";
            }
            else if (p.State == "done")
            {
                tile.TransferPercent = 100;
                tile.TransferStatus = "файлы: отправлены ✓";
            }
            else if (p.State == "error")
            {
                tile.TransferStatus = "файлы: ошибка отправки";
            }
            else
            {
                tile.TransferPercent = p.BytesTotal > 0
                    ? 100.0 * p.BytesDone / p.BytesTotal : 0;
                tile.TransferStatus = $"файлы: {tile.TransferPercent:0}%";
            }
        }

        MachinesList.ItemsSource = tiles;
        foreach (var tile in tiles.Where(t => selected.Contains(t.MachineId)))
            MachinesList.SelectedItems.Add(tile);

        var events = db.Events.OrderByDescending(e => e.CreatedAt).Take(100).ToList();
        EventsGrid.ItemsSource = events.Select(e => new EventRow
        {
            Time = e.CreatedAt.ToLocalTime().ToString("dd.MM HH:mm:ss"),
            Machine = machines.FirstOrDefault(m => m.MachineId == e.MachineId)?.Hostname
                      ?? e.MachineId,
            Type = e.Type,
            Details = e.PayloadJson
        }).ToList();

        var onlineCount = machines.Count(m => (DateTime.UtcNow - m.LastSeen).TotalSeconds < 90);
        StatusText.Text = $"Машин: {machines.Count}, online: {onlineCount} · " +
                          $"сервер: порт {Server.TeacherServer.Port}";
    }

    private List<string> SelectedMachineIds() =>
        MachinesList.SelectedItems.Cast<MachineTile>()
            .Select(r => r.MachineId).ToList();

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshButton.IsEnabled = false;
        StatusText.Text = "Сканирование сети…";
        var found = await Server.Discovery.ScanAsync();
        Refresh();
        StatusText.Text += $" · найдено при сканировании: {found}";
        RefreshButton.IsEnabled = true;
    }

    private void ApplyProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileCombo.SelectedItem is not Profile profile) return;
        var ids = SelectedMachineIds();
        if (ids.Count == 0) return;

        using var db = new SkadiDb();
        foreach (var m in db.Machines.Where(m => ids.Contains(m.MachineId)))
        {
            m.ProfileId = profile.Id;
            db.Events.Add(new Event
            {
                MachineId = m.MachineId,
                Type = "profile_applied",
                PayloadJson = $"{{\"profile\":\"{profile.Name}\",\"version\":{profile.Version}}}"
            });
        }
        db.SaveChanges();
        Refresh();
    }

    private void Unlock_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(MinutesBox.Text, out var minutes) || minutes <= 0) return;
        var ids = SelectedMachineIds();
        if (ids.Count == 0) return;

        using var db = new SkadiDb();
        foreach (var m in db.Machines.Where(m => ids.Contains(m.MachineId)))
        {
            m.UnlockUntil = DateTime.UtcNow.AddMinutes(minutes);
            db.Events.Add(new Event
            {
                MachineId = m.MachineId,
                Type = "unlocked",
                PayloadJson = $"{{\"ttlMin\":{minutes}}}"
            });
        }
        db.SaveChanges();
        Refresh();
    }

    private void Lock_Click(object sender, RoutedEventArgs e)
    {
        var ids = SelectedMachineIds();
        if (ids.Count == 0) return;

        using var db = new SkadiDb();
        foreach (var m in db.Machines.Where(m => ids.Contains(m.MachineId)))
        {
            m.UnlockUntil = null;
            db.Events.Add(new Event
            {
                MachineId = m.MachineId,
                Type = "locked",
                PayloadJson = "{}"
            });
        }
        db.SaveChanges();
        Refresh();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        var tiles = MachinesList.SelectedItems.Cast<MachineTile>().ToList();
        if (tiles.Count == 0) return;

        var names = string.Join(", ", tiles.Select(t => t.Hostname));
        if (System.Windows.MessageBox.Show(this,
                $"Удалить из списка: {names}?\nМашине придётся зарегистрироваться заново.",
                "Skadi Teacher", System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning) != System.Windows.MessageBoxResult.Yes)
            return;

        var ids = tiles.Select(t => t.MachineId).ToList();
        using var db = new SkadiDb();
        db.Machines.RemoveRange(db.Machines.Where(m => ids.Contains(m.MachineId)));
        db.Events.RemoveRange(db.Events.Where(ev => ids.Contains(ev.MachineId)));
        db.SaveChanges();
        Refresh();
    }

    private void SendFiles_Click(object sender, RoutedEventArgs e)
    {
        if (new SendFilesWindow { Owner = this }.ShowDialog() == true)
            Refresh();
    }

    private void Profiles_Click(object sender, RoutedEventArgs e)
    {
        new ProfilesWindow { Owner = this }.ShowDialog();
        Refresh();
    }

    private void MachinesList_DoubleClick(object sender,
        System.Windows.Input.MouseButtonEventArgs e)
    {
        if (MachinesList.SelectedItem is not MachineTile tile) return;
        var window = new MachineRulesWindow(tile.MachineId) { Owner = this };
        if (window.ShowDialog() == true)
            Refresh();
    }

    private void Window_Closing(object? sender,
        System.ComponentModel.CancelEventArgs e)
    {
        // Закрытие окна — сворачивание в трей; выход через меню трея.
        e.Cancel = true;
        Hide();
    }
}
