using System.Windows;

namespace SkadiAdminTeacher;

public partial class UnlockWindow : Window
{
    public int Minutes { get; private set; }

    public UnlockWindow(int machineCount)
    {
        InitializeComponent();
        TitleText.Text = machineCount > 1
            ? $"Снять блокировку ({machineCount} устройств)"
            : "Снять блокировку";
        MinutesBox.Focus();
        MinutesBox.SelectAll();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(MinutesBox.Text, out var minutes) || minutes <= 0)
        {
            System.Windows.MessageBox.Show(this, "Введите число минут больше нуля.",
                "Skadi Teacher", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Minutes = minutes;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
