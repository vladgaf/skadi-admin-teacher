using System.Windows;
using Microsoft.EntityFrameworkCore;
using SkadiAdminTeacher.Data;

namespace SkadiAdminTeacher;

/// <summary>
/// Теневая корзина машины: список удалённых файлов (метаданные с агента),
/// команды «восстановить» и «удалить безвозвратно». Агент выполняет их
/// локально при следующей вытягивании конфига.
/// </summary>
public partial class VaultWindow : Window
{
    private readonly string _machineId;

    private class VaultRow
    {
        public string ItemId { get; set; } = "";
        public string FileName { get; set; } = "";
        public string OriginalPath { get; set; } = "";
        public string SizeText { get; set; } = "";
        public string DeletedAtText { get; set; } = "";
    }

    public VaultWindow(string machineId, string displayName)
    {
        InitializeComponent();
        _machineId = machineId;
        TitleText.Text = $"Корзина: {displayName}";
        RefreshItems();
    }

    private void RefreshItems()
    {
        using var db = new SkadiDb();
        var items = db.VaultItems
            .Where(v => v.MachineId == _machineId)
            .OrderByDescending(v => v.DeletedAt)
            .ToList();

        ItemsGrid.ItemsSource = items.Select(v => new VaultRow
        {
            ItemId = v.ItemId,
            FileName = v.FileName,
            OriginalPath = v.OriginalPath,
            SizeText = FormatSize(v.Size),
            DeletedAtText = v.DeletedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
        }).ToList();

        EmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Подтверждённые, но ещё не выполненные команды — для подсказки.
        var pending = db.RestoreCommands
            .Where(c => c.MachineId == _machineId)
            .Select(c => c.ItemId).ToHashSet();
        InfoText.Text = pending.Count > 0
            ? $"Ожидает выполнения на машине: {pending.Count}"
            : $"Записей: {items.Count}";
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshItems();

    private List<string> SelectedItemIds() =>
        ItemsGrid.SelectedItems.Cast<VaultRow>().Select(r => r.ItemId).ToList();

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        var ids = SelectedItemIds();
        if (ids.Count == 0) return;
        AddCommands(ids, "restore");
        System.Windows.MessageBox.Show(this,
            "Команда восстановления отправлена. Файл появится на машине после " +
            "следующего обращения агента к серверу.",
            "Skadi Teacher", MessageBoxButton.OK, MessageBoxImage.Information);
        RefreshItems();
    }

    private void Purge_Click(object sender, RoutedEventArgs e)
    {
        var ids = SelectedItemIds();
        if (ids.Count == 0) return;
        if (System.Windows.MessageBox.Show(this,
                $"Удалить безвозвратно {ids.Count} записей? Копии на машине будут стёрты.",
                "Skadi Teacher", MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        AddCommands(ids, "purge");
        RefreshItems();
    }

    private void AddCommands(List<string> itemIds, string action)
    {
        using var db = new SkadiDb();
        var pending = db.RestoreCommands
            .Where(c => c.MachineId == _machineId && itemIds.Contains(c.ItemId))
            .Select(c => c.ItemId).ToHashSet();
        foreach (var itemId in itemIds.Where(id => !pending.Contains(id)))
        {
            db.RestoreCommands.Add(new RestoreCommand
            {
                MachineId = _machineId,
                CmdId = Guid.NewGuid().ToString("N"),
                ItemId = itemId,
                Action = action
            });
        }
        db.SaveChanges();
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} Б",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} КБ",
        < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.#} МБ",
        _ => $"{bytes / 1024.0 / 1024 / 1024:0.##} ГБ"
    };
}
