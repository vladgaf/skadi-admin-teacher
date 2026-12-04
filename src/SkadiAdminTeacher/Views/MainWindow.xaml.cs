using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using SkadiAdminTeacher.Data;

namespace SkadiAdminTeacher;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer;

    /// <summary>Все карточки из последнего опроса БД; фильтры/поиск режут копию.</summary>
    private List<MachineTile> _tiles = new();
    private List<Profile> _profiles = new();

    /// <summary>(Id последнего события, число записей) — чтобы не перерисовывать журнал без изменений.</summary>
    private (long Id, int Count) _lastEventsStamp = (-1, -1);

    /// <summary>Сколько показывать завершённую/ошибочную рассылку на карточке.</summary>
    private static readonly TimeSpan TransferDoneTtl = TimeSpan.FromMinutes(1);

    /// <summary>Окно, за которое считаем заблокированные действия на карточке.</summary>
    private static readonly TimeSpan BlockedWindow = TimeSpan.FromHours(24);

    private class MachineTile
    {
        public string MachineId { get; set; } = "";
        public string Hostname { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public bool Online { get; set; }
        public int? ProfileId { get; set; }
        public bool Custom { get; set; }
        public string ProfileName { get; set; } = "";
        public string VersionStatus { get; set; } = "";
        public bool ConfigOutdated { get; set; }
        public string UnlockStatus { get; set; } = "";
        public string VaultStatus { get; set; } = "";
        public bool HasTransfer { get; set; }
        public double TransferPercent { get; set; }
        public string TransferStatus { get; set; } = "";
        public bool HasBlocked { get; set; }
        public int BlockedCount { get; set; }
        public string BlockedInfo { get; set; } = "";
    }

    internal class EventRow
    {
        public string Time { get; set; } = "";
        public string Machine { get; set; } = "";
        public string Type { get; set; } = "";
        public string TypeText { get; set; } = "";
        public string Details { get; set; } = "";
    }

    public MainWindow()
    {
        InitializeComponent();
        PortText.Text = $"Порт: {Server.TeacherServer.Port}";
        VersionText.Text = "v" + ((System.Reflection.Assembly
                .GetExecutingAssembly()
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute)
            ?.InformationalVersion.Split('+')[0] ?? "");

        // Вписываемся в экран: на 1366x768 окно 920px не помещается целиком.
        var workArea = SystemParameters.WorkArea;
        if (Height > workArea.Height - 20)
            Height = Math.Max(MinHeight, workArea.Height - 20);
        if (Width > workArea.Width - 20)
            Width = Math.Max(MinWidth, workArea.Width - 20);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Refresh();
    }

    private void Refresh()
    {
        using var db = new SkadiDb();

        var profiles = db.Profiles.OrderBy(p => p.Name).ToList();
        _profiles = profiles;
        var selectedProfile = (ProfileCombo.SelectedItem as Profile)?.Id;
        ProfileCombo.ItemsSource = profiles;
        if (selectedProfile != null)
            ProfileCombo.SelectedItem = profiles.FirstOrDefault(p => p.Id == selectedProfile);
        else if (ProfileCombo.SelectedItem == null)
            ProfileCombo.SelectedIndex = profiles.Count > 0 ? 0 : -1;

        var machines = db.Machines.Include(m => m.Profile).ToList()
            .OrderBy(m => string.IsNullOrEmpty(m.DisplayName) ? m.Hostname : m.DisplayName)
            .ToList();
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
                DisplayName = string.IsNullOrEmpty(m.DisplayName) ? m.Hostname : m.DisplayName,
                Online = online,
                ProfileId = m.ProfileId,
                Custom = custom,
                ProfileName = custom ? "Пользовательский" : m.Profile?.Name ?? "без профиля",
                VersionStatus = !hasConfig ? "конфиг не задан"
                    : m.CurrentVersion >= expectedVersion
                        ? $"Конфиг v{m.CurrentVersion}"
                        : $"Конфиг v{m.CurrentVersion} → v{expectedVersion}",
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

        // Заблокированные действия пользователей (события "blocked" за сутки).
        var blockedCutoff = DateTime.UtcNow - BlockedWindow;
        var blockedByMachine = db.Events
            .Where(e => e.Type == "blocked" && e.CreatedAt > blockedCutoff)
            .ToList()
            .GroupBy(e => e.MachineId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Записи теневых корзин по машинам (бейдж на плитке).
        var vaultCounts = db.VaultItems
            .GroupBy(v => v.MachineId)
            .ToDictionary(g => g.Key, g => g.Count());

        foreach (var tile in tiles)
        {
            if (vaultCounts.TryGetValue(tile.MachineId, out var vaultCount) && vaultCount > 0)
                tile.VaultStatus = $"корзина: {Plural(vaultCount, "файл", "файла", "файлов")}";

            if (blockedByMachine.TryGetValue(tile.MachineId, out var blocked))
            {
                tile.HasBlocked = true;
                tile.BlockedCount = blocked.Count;
                var top = blocked
                    .Select(e => ExtractProcess(e.PayloadJson))
                    .Where(s => s.Length > 0)
                    .GroupBy(s => s)
                    .OrderByDescending(g => g.Count())
                    .Take(5)
                    .Select(g => $"• {g.Key} (×{g.Count()})");
                tile.BlockedInfo = "Заблокировано за сутки:\n" + string.Join("\n", top);
            }

            var batch = batches.FirstOrDefault(
                b => Server.FileTransfer.Targets(b).Contains(tile.MachineId));
            if (batch == null) continue;

            progresses.TryGetValue((batch.BatchId, tile.MachineId), out var p);
            if (p == null)
            {
                tile.HasTransfer = true;
                tile.TransferStatus = "файлы: в очереди…";
            }
            else if (p.State == "done")
            {
                // Успех недолговечен: статус пропадает через TransferDoneTtl.
                if (p.UpdatedAt > DateTime.UtcNow - TransferDoneTtl)
                {
                    tile.HasTransfer = true;
                    tile.TransferPercent = 100;
                    tile.TransferStatus = "файлы: отправлены ✓";
                }
            }
            else if (p.State == "error")
            {
                if (p.UpdatedAt > DateTime.UtcNow - TransferDoneTtl)
                {
                    tile.HasTransfer = true;
                    tile.TransferStatus = "файлы: ошибка отправки";
                }
            }
            else
            {
                tile.HasTransfer = true;
                tile.TransferPercent = p.BytesTotal > 0
                    ? 100.0 * p.BytesDone / p.BytesTotal : 0;
                tile.TransferStatus = $"файлы: {tile.TransferPercent:0}%";
            }
        }

        _tiles = tiles;
        ApplyView(selected);

        var events = db.Events.OrderByDescending(e => e.CreatedAt).Take(100).ToList();
        // Пропускаем обновление сетки, если события не изменились, —
        // иначе при каждом тике таймера перемер вызывает мерцание скроллбара.
        var stamp = events.Count > 0 ? (events[0].Id, events.Count) : (0, 0);
        if (stamp == _lastEventsStamp)
            return;
        _lastEventsStamp = stamp;

        var names = machines.ToDictionary(m => m.MachineId,
            m => string.IsNullOrEmpty(m.DisplayName) ? m.Hostname : m.DisplayName);
        EventsGrid.ItemsSource = events.Select(e => ToRow(e, names)).ToList();
    }

    /// <summary>Применяет вкладку-фильтр и строку поиска к кэшу карточек.</summary>
    private void ApplyView(HashSet<string>? previouslySelected = null)
    {
        var online = _tiles.Count(t => t.Online);
        TabAllText.Text = $"Все ({_tiles.Count})";
        TabOnlineText.Text = $"Онлайн ({online})";
        TabOfflineText.Text = $"Офлайн ({_tiles.Count - online})";

        IEnumerable<MachineTile> view = _tiles;
        if (TabOnline.IsChecked == true) view = view.Where(t => t.Online);
        else if (TabOffline.IsChecked == true) view = view.Where(t => !t.Online);

        var query = SearchBox.Text.Trim();
        if (query.Length > 0)
            view = view.Where(t =>
                t.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Hostname.Contains(query, StringComparison.OrdinalIgnoreCase));

        var list = view.ToList();
        MachinesList.ItemsSource = list;
        foreach (var tile in list.Where(t =>
                     previouslySelected?.Contains(t.MachineId) == true))
            MachinesList.SelectedItems.Add(tile);

        UpdateSelectionText();
    }

    private void UpdateSelectionText()
    {
        var n = MachinesList.SelectedItems.Count;
        SelectionText.Text = $"Выбрано: {Plural(n, "компьютер", "компьютера", "компьютеров")}";
        SelectionSubText.Text = Plural(n, "устройство", "устройства", "устройств") + " выбрано";
    }

    private static string Plural(int n, string one, string few, string many)
    {
        var form = n % 10 == 1 && n % 100 != 11 ? one
            : n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14 ? few : many;
        return $"{n} {form}";
    }

    private static string ExtractProcess(string payloadJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            return doc.RootElement.TryGetProperty("process", out var p)
                ? p.GetString() ?? "" : "";
        }
        catch (JsonException)
        {
            return "";
        }
    }

    internal static EventRow ToRow(Event e, Dictionary<string, string> names) => new()
    {
        Time = e.CreatedAt.ToLocalTime().ToString("dd.MM HH:mm:ss"),
        Machine = names.GetValueOrDefault(e.MachineId, e.MachineId),
        Type = e.Type,
        TypeText = TypeText(e.Type),
        Details = FormatDetails(e.Type, e.PayloadJson)
    };

    private static string TypeText(string type) => type switch
    {
        "files_sent" => "Файлы отправлены",
        "files_received" => "Получены файлы",
        "files_error" => "Ошибка получения файлов",
        "blocked" => "Процесс заблокирован",
        "registered" => "Машина зарегистрирована",
        "renamed" => "Переименована",
        "discovered" => "Обнаружена в сети",
        "restart" => "Перезапуск агента",
        "profile_applied" => "Профиль применён",
        "custom_config" => "Пользовательский конфиг",
        "custom_config_reset" => "Сброс к профилю",
        "unlocked" => "Разблокирована",
        "locked" => "Заблокирована",
        "recycle_emptied" => "Корзина очищена (в обход)",
        "restored" => "Файл восстановлен",
        "restore_error" => "Ошибка восстановления",
        "vault_purged" => "Удалён безвозвратно (корзина)",
        "vault_skipped" => "Пропущен большой файл (корзина)",
        _ => type
    };

    private static string FormatDetails(string type, string payloadJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            var r = doc.RootElement;
            return type switch
            {
                "files_sent" when r.TryGetProperty("files", out var f)
                    => $"Файлов: {f.GetInt32()}",
                "discovered" when r.TryGetProperty("ip", out var ip)
                    => $"IP: {ip.GetString()}",
                "renamed" when r.TryGetProperty("displayName", out var dn)
                    => $"Имя: {dn.GetString()}",
                "recycle_emptied" or "vault_skipped"
                    when r.TryGetProperty("fileName", out var vf)
                    => $"Файл: {vf.GetString()}",
                "restored" when r.TryGetProperty("targetPath", out var tp)
                    => $"Восстановлен: {tp.GetString()}",
                "restore_error" when r.TryGetProperty("error", out var re)
                    => $"{re.GetString()}",
                "profile_applied" when r.TryGetProperty("profile", out var p)
                    => $"Профиль «{p.GetString()}»",
                "unlocked" when r.TryGetProperty("ttlMin", out var t)
                    => $"на {t.GetInt32()} мин",
                "unlocked" when r.TryGetProperty("ttlSec", out var ts)
                    => $"на {ts.GetInt32() / 60} мин",
                "files_received" or "files_error"
                    when r.TryGetProperty("batchId", out var b)
                    => $"Партия {b.GetString()?[..8]}",
                "restart" when r.TryGetProperty("reason", out var reason)
                    => $"Причина: {reason.GetString()}",
                _ when r.TryGetProperty("process", out var proc)
                    => r.TryGetProperty("rule", out var rule)
                        ? $"{proc.GetString()} · {rule.GetString()}"
                        : proc.GetString() ?? payloadJson,
                _ => payloadJson == "{}" ? "" : payloadJson
            };
        }
        catch (JsonException)
        {
            return payloadJson;
        }
    }

    private List<string> SelectedMachineIds() =>
        MachinesList.SelectedItems.Cast<MachineTile>()
            .Select(r => r.MachineId).ToList();

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        // Checked срабатывает и при загрузке XAML, до инициализации всех полей.
        if (IsLoaded) ApplyView();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) ApplyView();
    }

    private void MachinesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateSelectionText();
        HighlightSelectedProfile();
    }

    /// <summary>Если у всех выбранных машин один и тот же сохранённый профиль —
    /// подсвечиваем его в выпадающем списке.</summary>
    private void HighlightSelectedProfile()
    {
        var sel = MachinesList.SelectedItems.Cast<MachineTile>().ToList();
        if (sel.Count == 0 || sel.Any(t => t.Custom || t.ProfileId == null)) return;
        if (sel.Select(t => t.ProfileId).Distinct().Count() != 1) return;

        var profile = _profiles.FirstOrDefault(p => p.Id == sel[0].ProfileId);
        if (profile != null) ProfileCombo.SelectedItem = profile;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshButton.IsEnabled = false;
        var found = await Server.Discovery.ScanAsync();
        Refresh();
        RefreshButton.IsEnabled = true;
    }

    private void ApplyProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileCombo.SelectedItem is not Profile profile)
        {
            System.Windows.MessageBox.Show(this, "Выберите профиль в списке рядом с кнопкой.",
                "Skadi Teacher", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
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

    private void MoreActions_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var lockItem = new MenuItem { Header = "Заблокировать" };
        lockItem.Click += Lock_Click;
        var unlock = new MenuItem { Header = "Разблокировать на N минут…" };
        unlock.Click += Unlock_Click;
        var delete = new MenuItem
        {
            Header = "Удалить из списка…",
            Foreground = (System.Windows.Media.Brush)FindResource("Danger")
        };
        delete.Click += Delete_Click;
        menu.Items.Add(lockItem);
        menu.Items.Add(unlock);
        menu.Items.Add(delete);
        menu.PlacementTarget = (System.Windows.Controls.Button)sender;
        menu.IsOpen = true;
    }

    private void Unlock_Click(object sender, RoutedEventArgs e)
    {
        var ids = SelectedMachineIds();
        if (ids.Count == 0) return;
        var dialog = new UnlockWindow(ids.Count) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        UnlockMachines(ids, dialog.Minutes);
    }

    private void UnlockMachines(List<string> ids, int minutes)
    {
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
        LockMachines(ids);
    }

    private void LockMachines(List<string> ids)
    {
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
        DeleteMachines(tiles);
    }

    private void DeleteMachines(List<MachineTile> tiles)
    {
        var names = string.Join(", ", tiles.Select(t => t.DisplayName));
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

    // --- Контекстное меню карточки (одна машина) ---

    private static MachineTile? TileOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as MachineTile;

    private void CardRules_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is not { } tile) return;
        OpenRules(tile);
    }

    private void CardUnlock_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is not { } tile) return;
        var dialog = new UnlockWindow(1) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        UnlockMachines(new List<string> { tile.MachineId }, dialog.Minutes);
    }

    private void CardLock_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is not { } tile) return;
        LockMachines(new List<string> { tile.MachineId });
    }

    private void CardDelete_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is not { } tile) return;
        DeleteMachines(new List<MachineTile> { tile });
    }

    private void CardVault_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is not { } tile) return;
        new VaultWindow(tile.MachineId, tile.DisplayName) { Owner = this }.ShowDialog();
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

    private void AllEvents_Click(object sender, RoutedEventArgs e)
    {
        new EventsWindow { Owner = this }.ShowDialog();
    }

    private void OpenRules(MachineTile tile)
    {
        var window = new MachineRulesWindow(tile.MachineId) { Owner = this };
        if (window.ShowDialog() == true)
            Refresh();
    }

    private void MachinesList_DoubleClick(object sender,
        System.Windows.Input.MouseButtonEventArgs e)
    {
        if (MachinesList.SelectedItem is not MachineTile tile) return;
        OpenRules(tile);
    }

    private void Window_Closing(object? sender,
        System.ComponentModel.CancelEventArgs e)
    {
        // Закрытие окна — сворачивание в трей; выход через меню трея.
        e.Cancel = true;
        Hide();
    }
}
