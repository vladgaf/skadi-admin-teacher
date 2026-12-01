using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using SkadiAdminTeacher.Data;

namespace SkadiAdminTeacher;

public partial class ProfilesWindow : Window
{
    public ProfilesWindow()
    {
        InitializeComponent();
        LoadProfiles();
    }

    private void LoadProfiles()
    {
        using var db = new SkadiDb();
        ProfilesList.ItemsSource = db.Profiles.OrderBy(p => p.Name).ToList();
    }

    private void ProfilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not Profile profile) return;
        NameBox.Text = profile.Name;
        try
        {
            RulesBox.Text = JsonSerializer.Serialize(
                JsonDocument.Parse(profile.RulesJson).RootElement,
                new JsonSerializerOptions { WriteIndented = true });
        }
        catch
        {
            RulesBox.Text = profile.RulesJson;
        }
    }

    private void NewProfile_Click(object sender, RoutedEventArgs e)
    {
        using var db = new SkadiDb();
        db.Profiles.Add(new Profile { Name = "Новый профиль" });
        db.SaveChanges();
        LoadProfiles();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not Profile selected) return;

        string rulesJson;
        try
        {
            rulesJson = JsonSerializer.Serialize(
                JsonDocument.Parse(RulesBox.Text).RootElement);
        }
        catch (JsonException ex)
        {
            System.Windows.MessageBox.Show(this, $"Ошибка в JSON: {ex.Message}",
                "Skadi Teacher", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return;
        }

        using var db = new SkadiDb();
        var profile = db.Profiles.Find(selected.Id);
        if (profile == null) return;
        profile.Name = NameBox.Text.Trim();
        profile.RulesJson = rulesJson;
        profile.Version++;
        db.SaveChanges();
        LoadProfiles();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
