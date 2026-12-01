using System.IO;
using Microsoft.EntityFrameworkCore;

namespace SkadiAdminTeacher.Data;

public class SkadiDb : DbContext
{
    public DbSet<Machine> Machines => Set<Machine>();
    public DbSet<Profile> Profiles => Set<Profile>();
    public DbSet<Event> Events => Set<Event>();
    public DbSet<FileBatch> FileBatches => Set<FileBatch>();
    public DbSet<FileTransferProgress> FileProgresses => Set<FileTransferProgress>();

    public static readonly string DataDir =
        Environment.GetEnvironmentVariable("SKADI_DATA_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SkadiServer");

    private static readonly string DbPath = Path.Combine(DataDir, "skadi.db");

    protected override void OnConfiguring(DbContextOptionsBuilder options)
        => options.UseSqlite($"Data Source={DbPath}");

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Machine>().HasIndex(m => m.MachineId).IsUnique();
        model.Entity<Event>().HasIndex(e => e.MachineId);
        model.Entity<Event>().HasIndex(e => e.CreatedAt);
        model.Entity<FileBatch>().HasIndex(b => b.BatchId).IsUnique();
        model.Entity<FileTransferProgress>()
            .HasIndex(p => new { p.BatchId, p.MachineId }).IsUnique();
    }

    public static void Initialize()
    {
        Directory.CreateDirectory(DataDir);
        using var db = new SkadiDb();
        db.Database.EnsureCreated();
        // Добавляем колонки персонального конфига в уже существующие базы.
        foreach (var sql in new[]
        {
            "ALTER TABLE Machines ADD COLUMN CustomRulesJson TEXT NULL",
            "ALTER TABLE Machines ADD COLUMN CustomConfigVersion INTEGER NOT NULL DEFAULT 0"
        })
        {
            try { db.Database.ExecuteSqlRaw(sql); }
            catch { /* колонка уже есть */ }
        }
        // Таблицы файловой рассылки для баз, созданных до их появления.
        foreach (var sql in new[]
        {
            """
            CREATE TABLE IF NOT EXISTS "FileBatches" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_FileBatches" PRIMARY KEY AUTOINCREMENT,
                "BatchId" TEXT NOT NULL,
                "CreatedAt" TEXT NOT NULL,
                "TargetsJson" TEXT NOT NULL,
                "FilesJson" TEXT NOT NULL
            )
            """,
            """
            CREATE TABLE IF NOT EXISTS "FileProgresses" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_FileProgresses" PRIMARY KEY AUTOINCREMENT,
                "BatchId" TEXT NOT NULL,
                "MachineId" TEXT NOT NULL,
                "BytesDone" INTEGER NOT NULL,
                "BytesTotal" INTEGER NOT NULL,
                "State" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL
            )
            """,
            """CREATE UNIQUE INDEX IF NOT EXISTS "IX_FileBatches_BatchId" ON "FileBatches" ("BatchId")""",
            """CREATE UNIQUE INDEX IF NOT EXISTS "IX_FileProgresses_BatchId_MachineId" ON "FileProgresses" ("BatchId", "MachineId")"""
        })
        {
            db.Database.ExecuteSqlRaw(sql);
        }
        if (!db.Profiles.Any())
        {
            db.Profiles.AddRange(DefaultProfiles.Junior(), DefaultProfiles.Senior());
            db.SaveChanges();
        }
    }
}

public static class DefaultProfiles
{
    public static Profile Junior() => new()
    {
        Name = "Младшие",
        RulesJson = """
        {"rules":[
          {"name":"Ограничение интернета (локальная сеть доступна)","type":"Wifi","target":"","enabled":true},
          {"name":"Запрет установщиков (.msi)","type":"Extension","target":".msi","enabled":true},
          {"name":"Запрет удаления/перемещения файлов в Проводнике","type":"ExplorerFileOps","target":"","enabled":true},
          {"name":"Запрет смены фона рабочего стола","type":"Wallpaper","target":"","enabled":true},
          {"name":"Запрет Roblox","type":"ExeName","target":"RobloxInstaller.exe;RobloxPlayer.exe;RobloxPlayerBeta.exe;RobloxPlayerLauncher.exe;RobloxStudio.exe;RobloxStudioLauncherBeta.exe;Roblox.exe;RobloxApp.exe;RobloxStudioBeta.exe","enabled":true},
          {"name":"Запрет Minecraft / TLauncher","type":"ExeName","target":"TLauncher.exe;Minecraft.exe;MinecraftLauncher.exe","enabled":true},
          {"name":"Запрет World of Tanks","type":"ExeName","target":"WorldOfTanks.exe","enabled":true},
          {"name":"Запрет War Thunder","type":"ExeName","target":"aces.exe;aces_BE.exe;aces-min-cpu.exe;launcher.exe;wt_launcher.exe;eac_wt_mlauncher.exe","enabled":true}
        ]}
        """
    };

    public static Profile Senior() => new()
    {
        Name = "Старшие",
        RulesJson = "{\"rules\":[]}"
    };
}
