using System.Text.Json;
using System.Windows;
using Microsoft.EntityFrameworkCore;
using SkadiAdminTeacher.Data;

namespace SkadiAdminTeacher;

public partial class MachineRulesWindow : Window
{
    private class RuleRow
    {
        public string Name { get; set; } = "";
        public string Type { get; set; } = "";
        public string Target { get; set; } = "";
        public bool Enabled { get; set; } = true;
    }

    private readonly string _machineId;

    public MachineRulesWindow(string machineId)
    {
        InitializeComponent();
        _machineId = machineId;
        LoadRules();
    }

    private void LoadRules()
    {
        using var db = new SkadiDb();
        var machine = db.Machines.Include(m => m.Profile)
            .FirstOrDefault(m => m.MachineId == _machineId);
        if (machine == null)
        {
            Close();
            return;
        }

        TitleText.Text = machine.Hostname;
        var custom = machine.CustomRulesJson != null;
        ModeText.Text = custom
            ? $"пользовательский конфиг v{machine.CustomConfigVersion}"
            : $"профиль «{machine.Profile?.Name ?? "—"}»";
        ResetButton.IsEnabled = custom;

        var rulesJson = machine.CustomRulesJson
                        ?? machine.Profile?.RulesJson
                        ?? "{\"rules\":[]}";
        var rules = JsonDocument.Parse(rulesJson).RootElement
            .GetProperty("rules")
            .Deserialize<List<RuleRow>>(new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? new List<RuleRow>();

        RulesGrid.ItemsSource = rules;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var rules = RulesGrid.ItemsSource as List<RuleRow> ?? new List<RuleRow>();

        using var db = new SkadiDb();
        var machine = db.Machines.Include(m => m.Profile)
            .FirstOrDefault(m => m.MachineId == _machineId);
        if (machine == null) return;

        // Если набор правил совпал с профилем — это не пользовательский конфиг.
        var profileRules = ParseRules(machine.Profile?.RulesJson);
        if (Normalize(rules) == Normalize(profileRules))
        {
            machine.CustomRulesJson = null;
            db.Events.Add(new Event
            {
                MachineId = _machineId,
                Type = "custom_config_reset",
                PayloadJson = "{\"reason\":\"matches_profile\"}"
            });
            db.SaveChanges();
            DialogResult = true;
            Close();
            return;
        }

        machine.CustomRulesJson = JsonSerializer.Serialize(new { rules });
        machine.CustomConfigVersion++;
        db.Events.Add(new Event
        {
            MachineId = _machineId,
            Type = "custom_config",
            PayloadJson = $"{{\"version\":{machine.CustomConfigVersion}}}"
        });
        db.SaveChanges();

        DialogResult = true;
        Close();
    }

    private static List<RuleRow> ParseRules(string? rulesJson)
    {
        if (string.IsNullOrWhiteSpace(rulesJson)) return new List<RuleRow>();
        try
        {
            return JsonDocument.Parse(rulesJson).RootElement
                .GetProperty("rules")
                .Deserialize<List<RuleRow>>(new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                }) ?? new List<RuleRow>();
        }
        catch (JsonException)
        {
            return new List<RuleRow>();
        }
    }

    /// <summary>Каноническая форма набора правил для сравнения (порядок не важен).</summary>
    private static string Normalize(IEnumerable<RuleRow> rules) =>
        string.Join("\n", rules
            .OrderBy(r => r.Name).ThenBy(r => r.Type).ThenBy(r => r.Target)
            .Select(r => $"{r.Name}|{r.Type}|{r.Target}|{r.Enabled}"));

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        using var db = new SkadiDb();
        var machine = db.Machines.FirstOrDefault(m => m.MachineId == _machineId);
        if (machine == null) return;

        machine.CustomRulesJson = null;
        db.Events.Add(new Event
        {
            MachineId = _machineId,
            Type = "custom_config_reset",
            PayloadJson = "{}"
        });
        db.SaveChanges();

        DialogResult = true;
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
