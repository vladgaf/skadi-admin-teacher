namespace SkadiAdminTeacher.Data;

public class Machine
{
    public int Id { get; set; }
    public string MachineId { get; set; } = "";
    public string Hostname { get; set; } = "";

    /// <summary>Понятное учителю имя компьютера; по умолчанию — MachineId.</summary>
    public string DisplayName { get; set; } = "";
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

/// <summary>Запись теневой корзины машины (метаданные; сами файлы — на агенте).</summary>
public class RecycleVaultItem
{
    public int Id { get; set; }
    public string MachineId { get; set; } = "";

    /// <summary>Идентификатор записи в хранилище агента (guid).</summary>
    public string ItemId { get; set; } = "";
    public string FileName { get; set; } = "";
    public string OriginalPath { get; set; } = "";
    public long Size { get; set; }
    public DateTime DeletedAt { get; set; }
}

/// <summary>Команда восстановления/очистки записи корзины; живёт до подтверждения агентом.</summary>
public class RestoreCommand
{
    public int Id { get; set; }
    public string MachineId { get; set; } = "";

    /// <summary>Публичный идентификатор команды (guid) — агент отвечает с ним в событии.</summary>
    public string CmdId { get; set; } = "";
    public string ItemId { get; set; } = "";

    /// <summary>restore | purge</summary>
    public string Action { get; set; } = "restore";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Партия файлов, разосланная на машины («Материалы» на рабочий стол).</summary>
public class FileBatch
{
    public int Id { get; set; }

    /// <summary>Публичный идентификатор (guid), имя папки в files-хранилище.</summary>
    public string BatchId { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>JSON-массив machineId получателей.</summary>
    public string TargetsJson { get; set; } = "[]";

    /// <summary>JSON: [{"name","size","sha256"}]</summary>
    public string FilesJson { get; set; } = "[]";

    /// <summary>true — агент не очищает «Материалы» перед приёмом партии.</summary>
    public bool KeepMaterials { get; set; }
}

/// <summary>Прогресс получения партии конкретной машиной (строка на пару batch+машина).</summary>
public class FileTransferProgress
{
    public int Id { get; set; }
    public string BatchId { get; set; } = "";
    public string MachineId { get; set; } = "";
    public long BytesDone { get; set; }
    public long BytesTotal { get; set; }

    /// <summary>downloading | done | error</summary>
    public string State { get; set; } = "downloading";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
