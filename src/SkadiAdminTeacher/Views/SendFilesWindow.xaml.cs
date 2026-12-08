using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using SkadiAdminTeacher.Data;

namespace SkadiAdminTeacher;

/// <summary>
/// Диалог рассылки файлов: выбор машин получателей, файлы через
/// drag'n'drop или «Обзор», кнопка «Отправить» создаёт партию —
/// дальше прогресс виден на плитках главного окна.
/// </summary>
public partial class SendFilesWindow : Window
{
    private class MachineRow : INotifyPropertyChanged
    {
        private bool _isSelected = true;

        public string MachineId { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string Hostname { get; set; } = "";

        /// <summary>Понятное имя, а в скобках hostname, если отличается.</summary>
        public string Label =>
            string.IsNullOrWhiteSpace(DisplayName) ||
            string.Equals(DisplayName, Hostname, StringComparison.OrdinalIgnoreCase)
                ? (string.IsNullOrWhiteSpace(DisplayName) ? Hostname : DisplayName)
                : $"{DisplayName} ({Hostname})";

        public bool Online { get; set; }
        public string OfflineNote => Online ? "" : "(offline — получит при подключении)";

        public bool IsSelected
        {
            get => _isSelected;
            set { _isSelected = value; PropertyChanged?.Invoke(this,
                new PropertyChangedEventArgs(nameof(IsSelected))); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private class FileRow
    {
        public string Path { get; set; } = "";
        public bool IsFolder { get; set; }
        public string Name => System.IO.Path.GetFileName(Path.TrimEnd(
            System.IO.Path.DirectorySeparatorChar,
            System.IO.Path.AltDirectorySeparatorChar));
        public string SizeText
        {
            get
            {
                long size;
                string note;
                if (IsFolder)
                {
                    var files = Directory.EnumerateFiles(
                        Path, "*", SearchOption.AllDirectories).ToList();
                    size = files.Sum(f => new FileInfo(f).Length);
                    note = files.Count == 0
                        ? "папка, пусто"
                        : $"папка, {files.Count} файлов";
                }
                else
                {
                    size = new FileInfo(Path).Length;
                    note = "";
                }
                var sizeText = size >= 1024 * 1024
                    ? $"{size / 1024.0 / 1024:0.#} МБ"
                    : $"{size / 1024.0:0.#} КБ";
                return note == "" ? $"({sizeText})" : $"({note}, {sizeText})";
            }
        }
    }

    private readonly ObservableCollection<MachineRow> _machines = new();
    private readonly ObservableCollection<FileRow> _files = new();

    public SendFilesWindow()
    {
        InitializeComponent();
        MachinesList.ItemsSource = _machines;
        FilesList.ItemsSource = _files;

        using var db = new SkadiDb();
        foreach (var m in db.Machines.ToList()
                     .OrderBy(m => string.IsNullOrWhiteSpace(m.DisplayName)
                         ? m.Hostname : m.DisplayName))
        {
            _machines.Add(new MachineRow
            {
                MachineId = m.MachineId,
                DisplayName = m.DisplayName,
                Hostname = m.Hostname,
                Online = (DateTime.UtcNow - m.LastSeen).TotalSeconds < 90
            });
        }
        UpdateHint();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        var check = SelectAllBox.IsChecked == true;
        foreach (var m in _machines)
            m.IsSelected = check;
    }

    private void AddFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            var isFolder = Directory.Exists(path);
            if (!isFolder && !File.Exists(path))
                continue;
            if (_files.Any(f => f.Path == path))
                continue;
            _files.Add(new FileRow { Path = path, IsFolder = isFolder });
        }
        UpdateHint();
    }

    private void UpdateHint() =>
        FilesHint.Visibility = _files.Count == 0 ? Visibility.Visible : Visibility.Hidden;

    private void DropZone_DragEnter(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            e.Effects = System.Windows.DragDropEffects.Copy;
            DropZone.BorderBrush = (System.Windows.Media.Brush)FindResource("Accent");
        }
        e.Handled = true;
    }

    private void DropZone_DragLeave(object sender, System.Windows.DragEventArgs e) =>
        DropZone.BorderBrush = (System.Windows.Media.Brush)FindResource("BorderSubtle");

    private void DropZone_Drop(object sender, System.Windows.DragEventArgs e)
    {
        DropZone.BorderBrush = (System.Windows.Media.Brush)FindResource("BorderSubtle");
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths)
            AddFiles(paths);
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Title = "Материалы для отправки"
        };
        if (dialog.ShowDialog(this) == true)
            AddFiles(dialog.FileNames);
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Multiselect = true,
            Title = "Папки для отправки"
        };
        if (dialog.ShowDialog(this) == true)
            AddFiles(dialog.FolderNames);
    }

    private void RemoveSelected_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in FilesList.SelectedItems.Cast<FileRow>().ToList())
            _files.Remove(row);
        UpdateHint();
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        var targets = _machines.Where(m => m.IsSelected)
            .Select(m => m.MachineId).ToList();
        if (targets.Count == 0)
        {
            System.Windows.MessageBox.Show(this, "Выберите хотя бы один компьютер.",
                "Skadi Teacher", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_files.Count == 0)
        {
            System.Windows.MessageBox.Show(this, "Добавьте хотя бы один файл или папку.",
                "Skadi Teacher", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SendButton.IsEnabled = false;
        SendButton.Content = "Отправка…";
        try
        {
            await Server.FileTransfer.CreateBatchAsync(
                _files.Select(f => f.Path).ToList(), targets,
                KeepMaterialsBox.IsChecked == true);
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, $"Не удалось подготовить файлы: {ex.Message}",
                "Skadi Teacher", MessageBoxButton.OK, MessageBoxImage.Error);
            SendButton.IsEnabled = true;
            SendButton.Content = "Отправить";
        }
    }
}
