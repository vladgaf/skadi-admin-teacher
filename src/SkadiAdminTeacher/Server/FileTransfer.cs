using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using SkadiAdminTeacher.Data;

namespace SkadiAdminTeacher.Server;

/// <summary>
/// Хранилище и логика файловой рассылки: партии в %ProgramData%\SkadiServer\files\&lt;batchId&gt;\,
/// манифест и получатели — в SQLite. Агенты забирают файлы сами (pull через /api/agents/files).
/// </summary>
public static class FileTransfer
{
    public static readonly string FilesRoot = Path.Combine(SkadiDb.DataDir, "files");

    private static readonly TimeSpan BatchTtl = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public record FileEntry(string Name, long Size, string Sha256);

    /// <summary>Копирует файлы в хранилище и создаёт партию. Возвращает BatchId.</summary>
    public static async Task<string> CreateBatchAsync(
        IReadOnlyList<string> sourcePaths, IReadOnlyList<string> machineIds)
    {
        var batchId = Guid.NewGuid().ToString("N");
        var dir = Path.Combine(FilesRoot, batchId);
        Directory.CreateDirectory(dir);

        var manifest = new List<FileEntry>();
        try
        {
            foreach (var src in sourcePaths)
            {
                var name = Path.GetFileName(src);
                var dest = Path.Combine(dir, name);
                await Task.Run(() => File.Copy(src, dest, overwrite: true));

                using var stream = File.OpenRead(dest);
                var hash = await SHA256.HashDataAsync(stream);
                manifest.Add(new FileEntry(name, stream.Length, Convert.ToHexString(hash)));
            }
        }
        catch
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* чистим за собой */ }
            throw;
        }

        using var db = new SkadiDb();
        db.FileBatches.Add(new FileBatch
        {
            BatchId = batchId,
            TargetsJson = JsonSerializer.Serialize(machineIds, Json),
            FilesJson = JsonSerializer.Serialize(manifest, Json)
        });
        foreach (var id in machineIds)
        {
            db.Events.Add(new Event
            {
                MachineId = id,
                Type = "files_sent",
                PayloadJson = JsonSerializer.Serialize(new
                    { batchId, files = manifest.Count })
            });
        }
        await db.SaveChangesAsync();
        return batchId;
    }

    /// <summary>Партии, которые машина ещё не получила до конца (от старых к новым).</summary>
    public static List<FileBatch> PendingFor(SkadiDb db, string machineId)
    {
        var batches = db.FileBatches.OrderBy(b => b.CreatedAt).AsEnumerable()
            .Where(b => Targets(b).Contains(machineId))
            .ToList();
        var done = db.FileProgresses
            .Where(p => p.MachineId == machineId && p.State == "done")
            .Select(p => p.BatchId).ToHashSet();
        return batches.Where(b => !done.Contains(b.BatchId)).ToList();
    }

    public static List<string> Targets(FileBatch batch) =>
        JsonSerializer.Deserialize<List<string>>(batch.TargetsJson, Json) ?? new();

    public static List<FileEntry> Manifest(FileBatch batch) =>
        JsonSerializer.Deserialize<List<FileEntry>>(batch.FilesJson, Json) ?? new();

    public static string? FilePath(FileBatch batch, string name)
    {
        // Только имена из манифеста — защита от обхода пути.
        if (Manifest(batch).All(f => f.Name != name)) return null;
        var path = Path.Combine(FilesRoot, batch.BatchId, name);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Удаляет партии старше TTL вместе с файлами и прогрессом.</summary>
    public static void CleanupOldBatches()
    {
        using var db = new SkadiDb();
        var cutoff = DateTime.UtcNow - BatchTtl;
        var old = db.FileBatches.Where(b => b.CreatedAt < cutoff).ToList();
        foreach (var batch in old)
        {
            db.FileProgresses.RemoveRange(
                db.FileProgresses.Where(p => p.BatchId == batch.BatchId));
            try
            {
                Directory.Delete(Path.Combine(FilesRoot, batch.BatchId), recursive: true);
            }
            catch { /* папки может не быть */ }
        }
        db.FileBatches.RemoveRange(old);
        db.SaveChanges();
    }
}
