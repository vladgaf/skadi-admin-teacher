namespace SkadiAdminTeacher.Data;

public class Machine
{
    public int Id { get; set; }
    public string MachineId { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public DateTime LastSeen { get; set; } = DateTime.MinValue;
    public int CurrentVersion { get; set; }
    public string AgentVersion { get; set; } = "";

    public int? ProfileId { get; set; }
    public Profile? Profile { get; set; }

    /// <summary>Временная разблокировка («снять на N минут»).</summary>
    public DateTime? UnlockUntil { get; set; }

    /// <summary>Персональные правила машины («Пользовательский» конфиг). null — идут правила профиля.</summary>
    public string? CustomRulesJson { get; set; }

    /// <summary>Версия пользовательского конфига (инкремент при каждом сохранении).</summary>
    public int CustomConfigVersion { get; set; }

    public bool HasCustomRules => CustomRulesJson != null;
}

public class Profile
{
    public int Id { get; set; }
    public string Name { get; set; } = "";

    /// <summary>JSON: {"rules":[{name,type,target,enabled}]}</summary>
    public string RulesJson { get; set; } = "{\"rules\":[]}";
    public int Version { get; set; } = 1;
}

public class Event
{
    public long Id { get; set; }
    public string MachineId { get; set; } = "";
    public string Type { get; set; } = "";
    public string PayloadJson { get; set; } = "{}";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
