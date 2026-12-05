using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkadiAdminTeacher.Data;

namespace SkadiAdminTeacher.Server;

/// <summary>
/// Встроенный Kestrel: агентские эндпоинты (Bearer токен машины) и
/// админские (только с localhost — UI живёт в том же процессе).
/// </summary>
public static class TeacherServer
{
    public const int Port = 5123;

    /// <summary>Порт с учётом переопределения (SKADI_PORT — для отладки параллельно с основным).</summary>
    public static int EffectivePort =>
        int.TryParse(Environment.GetEnvironmentVariable("SKADI_PORT"), out var p) ? p : Port;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>Блокировки обработки отчётов по машине (защита уникальных индексов корзины).</summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ReportLocks = new();

    public static async Task StartAsync(CancellationToken stopToken)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddDbContext<SkadiDb>();
        builder.WebHost.UseUrls($"http://0.0.0.0:{EffectivePort}");

        var app = builder.Build();

        // Агентские запросы: Bearer токен машины.
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path;
            if (path.StartsWithSegments("/api/agents") &&
                !path.StartsWithSegments("/api/agents/register"))
            {
                var token = ExtractBearer(ctx);
                if (token == null || await FindMachineByTokenAsync(ctx, token) == null)
                {
                    ctx.Response.StatusCode = 401;
                    return;
                }
            }
            // Админские запросы — только с этого ПК.
            if (path.StartsWithSegments("/api/machines") ||
                path.StartsWithSegments("/api/profiles") ||
                path.StartsWithSegments("/api/override") ||
                path.StartsWithSegments("/api/discover") ||
                path.StartsWithSegments("/api/events"))
            {
                var remote = ctx.Connection.RemoteIpAddress;
                var isLocal = remote != null &&
                    (System.Net.IPAddress.IsLoopback(remote) ||
                     remote.Equals(ctx.Connection.LocalIpAddress));
                if (!isLocal)
                {
                    ctx.Response.StatusCode = 403;
                    return;
                }
            }
            try
            {
                await next();
            }
            catch (Exception ex) when (ex is InvalidOperationException or
                JsonException or DecoderFallbackException)
            {
                // Битый JSON или не-UTF-8 тело (напр. curl из консоли с ANSI):
                // отвечаем 400, а не роняем запрос с 500.
                ctx.Response.StatusCode = 400;
                if (!ctx.Response.HasStarted)
                    await ctx.Response.WriteAsync("Bad request: invalid JSON");
            }
        });

        MapAgentApi(app);
        MapAdminApi(app);

        await app.RunAsync(stopToken);
    }

    // ---------- Агентское API ----------

    private static void MapAgentApi(WebApplication app)
    {
        app.MapPost("/api/agents/register", async (HttpContext ctx, SkadiDb db) =>
        {
            var req = await ReadJsonAsync(ctx);
            var machineId = req.GetProperty("machineId").GetString() ?? "";
            var hostname = req.GetProperty("hostname").GetString() ?? "";
            var displayName = req.TryGetProperty("displayName", out var dn)
                ? dn.GetString()?.Trim() ?? "" : "";
            var version = req.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
            if (machineId == "") return Results.BadRequest();

            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            var hash = HashToken(token);

            var machine = await db.Machines.FirstOrDefaultAsync(m => m.MachineId == machineId);
            if (machine == null)
            {
                machine = new Machine
                {
                    MachineId = machineId,
                    DisplayName = string.IsNullOrWhiteSpace(displayName)
                        ? machineId
                        : displayName
                };
                db.Machines.Add(machine);
                db.Events.Add(new Event { MachineId = machineId, Type = "registered",
                    PayloadJson = JsonSerializer.Serialize(new { hostname }) });
            }
            else if (!string.IsNullOrWhiteSpace(displayName) &&
                     displayName != machine.DisplayName)
            {
                machine.DisplayName = displayName;
            }
            machine.Hostname = hostname;
            machine.AgentVersion = version;
            machine.TokenHash = hash;
            machine.LastSeen = DateTime.UtcNow;
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Гонка: другой запрос уже успел создать запись с этим machineId
                // (одновременная регистрация клонов). Перечитываем и обновляем её.
                db.ChangeTracker.Clear();
                machine = await db.Machines.FirstAsync(m => m.MachineId == machineId);
                machine.Hostname = hostname;
                machine.AgentVersion = version;
                machine.TokenHash = hash;
                machine.LastSeen = DateTime.UtcNow;
                await db.SaveChangesAsync();
            }

            return Results.Json(new { token }, Json);
        });

        app.MapGet("/api/agents/config", async (HttpContext ctx, SkadiDb db) =>
        {
            var machine = await CurrentMachineAsync(ctx, db);
            if (machine == null) return Results.Unauthorized();

            var profile = machine.ProfileId != null
                ? await db.Profiles.FindAsync(machine.ProfileId)
                : null;

            var unlocked = machine.UnlockUntil.HasValue && machine.UnlockUntil > DateTime.UtcNow;
            object? overrideInfo = unlocked
                ? new { action = "unlock", until = machine.UnlockUntil }
                : null;

            // Персональный конфиг важнее профиля.
            var rulesJson = machine.CustomRulesJson ?? profile?.RulesJson ?? "{\"rules\":[]}";
            var version = machine.CustomRulesJson != null
                ? machine.CustomConfigVersion
                : profile?.Version ?? 0;

            var rules = JsonDocument.Parse(rulesJson).RootElement.GetProperty("rules");

            // Неполученная партия файлов (самая старая из очереди машины).
            var batch = FileTransfer.PendingFor(db, machine.MachineId).FirstOrDefault();
            object? filesInfo = batch == null ? null : new
            {
                batchId = batch.BatchId,
                keepMaterials = batch.KeepMaterials,
                files = FileTransfer.Manifest(batch)
            };

            // Команды восстановления из теневой корзины (неподтверждённые).
            var restore = await db.RestoreCommands
                .Where(c => c.MachineId == machine.MachineId)
                .OrderBy(c => c.CreatedAt)
                .Select(c => new { id = c.CmdId, itemId = c.ItemId, action = c.Action })
                .ToListAsync();

            return Results.Json(new
            {
                version,
                profileId = machine.CustomRulesJson != null ? null : profile?.Id,
                rules,
                @override = overrideInfo,
                files = filesInfo,
                restore
            }, Json);
        });

        app.MapGet("/api/agents/files/{batchId}/{**name}", async (string batchId, string name, HttpContext ctx, SkadiDb db) =>
        {
            var machine = await CurrentMachineAsync(ctx, db);
            if (machine == null) return Results.Unauthorized();

            var batch = await db.FileBatches.FirstOrDefaultAsync(b => b.BatchId == batchId);
            if (batch == null || !FileTransfer.Targets(batch).Contains(machine.MachineId))
                return Results.NotFound();

            var path = FileTransfer.FilePath(batch, name);
            if (path == null) return Results.NotFound();

            return Results.Stream(File.OpenRead(path), "application/octet-stream",
                fileDownloadName: name);
        });

        app.MapPost("/api/agents/files/progress", async (HttpContext ctx, SkadiDb db) =>
        {
            var machine = await CurrentMachineAsync(ctx, db);
            if (machine == null) return Results.Unauthorized();

            var req = await ReadJsonAsync(ctx);
            var batchId = req.GetProperty("batchId").GetString() ?? "";
            var bytesDone = req.TryGetProperty("bytesDone", out var bd) ? bd.GetInt64() : 0;
            var bytesTotal = req.TryGetProperty("bytesTotal", out var bt) ? bt.GetInt64() : 0;
            var state = req.TryGetProperty("state", out var st) ? st.GetString() ?? "downloading" : "downloading";

            var progress = await db.FileProgresses.FirstOrDefaultAsync(
                p => p.BatchId == batchId && p.MachineId == machine.MachineId);
            var prevState = progress?.State;
            if (progress == null)
            {
                progress = new FileTransferProgress
                {
                    BatchId = batchId,
                    MachineId = machine.MachineId
                };
                db.FileProgresses.Add(progress);
            }
            progress.BytesDone = bytesDone;
            progress.BytesTotal = bytesTotal;
            progress.State = state;
            progress.UpdatedAt = DateTime.UtcNow;

            if (state != prevState && state is "done" or "error")
            {
                db.Events.Add(new Event
                {
                    MachineId = machine.MachineId,
                    Type = state == "done" ? "files_received" : "files_error",
                    PayloadJson = JsonSerializer.Serialize(new { batchId })
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        app.MapPost("/api/agents/heartbeat", async (HttpContext ctx, SkadiDb db) =>
        {
            var machine = await CurrentMachineAsync(ctx, db);
            if (machine == null) return Results.Unauthorized();

            var req = await ReadJsonAsync(ctx);
            // Клон с чужим токеном (из образа) не должен писать в чужую запись:
            // 401 → агент перерегистрируется со своим machineId.
            if (BodyMachineId(req) is { } hbId && hbId != machine.MachineId)
                return Results.Unauthorized();
            machine.LastSeen = DateTime.UtcNow;
            if (req.TryGetProperty("displayName", out var dn) &&
                dn.ValueKind == JsonValueKind.String)
            {
                var displayName = dn.GetString()?.Trim() ?? "";
                if (displayName.Length > 0 && displayName != machine.DisplayName)
                {
                    machine.DisplayName = displayName;
                    db.Events.Add(new Event
                    {
                        MachineId = machine.MachineId,
                        Type = "renamed",
                        PayloadJson = JsonSerializer.Serialize(new { displayName })
                    });
                }
            }
            if (req.TryGetProperty("currentVersion", out var cv))
                machine.CurrentVersion = cv.GetInt32();
            if (req.TryGetProperty("restartReason", out var rr) &&
                rr.ValueKind == JsonValueKind.String)
            {
                db.Events.Add(new Event
                {
                    MachineId = machine.MachineId,
                    Type = "restart",
                    PayloadJson = JsonSerializer.Serialize(new
                    {
                        reason = rr.GetString(),
                        cacheVersion = machine.CurrentVersion
                    })
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        app.MapPost("/api/agents/report", async (HttpContext ctx, SkadiDb db) =>
        {
            var machine = await CurrentMachineAsync(ctx, db);
            if (machine == null) return Results.Unauthorized();

            var req = await ReadJsonAsync(ctx);
            // См. heartbeat: клон с чужим токеном получает 401 и перерегистрируется.
            if (BodyMachineId(req) is { } repId && repId != machine.MachineId)
                return Results.Unauthorized();

            // Отчёты одной машины обрабатываем по одному: параллельные vault_sync
            // (напр. с клонов) иначе упираются в UNIQUE (MachineId, ItemId).
            var gate = ReportLocks.GetOrAdd(machine.MachineId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ctx.RequestAborted);
            try
            {
            if (req.TryGetProperty("events", out var events))
            {
                foreach (var ev in events.EnumerateArray())
                {
                    var type = ev.TryGetProperty("type", out var t) ? t.GetString() ?? "unknown" : "unknown";
                    var payload = ev.TryGetProperty("payload", out var p) ? p : JsonDocument.Parse("{}").RootElement;

                    // Служебные события корзины обрабатываются отдельно,
                    // vault_sync в журнал не пишем (слишком объёмное).
                    if (type == "vault_sync")
                    {
                        ApplyVaultSync(db, machine.MachineId, payload);
                        continue;
                    }
                    if (type is "restored" or "vault_purged")
                    {
                        var cmdId = payload.TryGetProperty("id", out var cid)
                            ? cid.GetString() ?? "" : "";
                        var itemId = payload.TryGetProperty("itemId", out var iid)
                            ? iid.GetString() ?? "" : "";
                        db.RestoreCommands.RemoveRange(
                            db.RestoreCommands.Where(c => c.CmdId == cmdId));
                        db.VaultItems.RemoveRange(db.VaultItems
                            .Where(v => v.MachineId == machine.MachineId && v.ItemId == itemId));
                    }
                    else if (type == "restore_error")
                    {
                        var cmdId = payload.TryGetProperty("id", out var cid)
                            ? cid.GetString() ?? "" : "";
                        db.RestoreCommands.RemoveRange(
                            db.RestoreCommands.Where(c => c.CmdId == cmdId));
                    }

                    db.Events.Add(new Event
                    {
                        MachineId = machine.MachineId,
                        Type = type,
                        PayloadJson = payload.GetRawText()
                    });
                }
                await db.SaveChangesAsync();
            }
            }
            finally
            {
                gate.Release();
            }
            return Results.Ok();
        });
    }

    // ---------- Админское API (localhost) ----------

    private static void MapAdminApi(WebApplication app)
    {
        app.MapGet("/api/machines", async (SkadiDb db) =>
        {
            var machines = await db.Machines.Include(m => m.Profile).ToListAsync();
            return Results.Json(machines.Select(m => new
            {
                m.MachineId,
                m.Hostname,
                displayName = string.IsNullOrEmpty(m.DisplayName) ? m.MachineId : m.DisplayName,
                m.AgentVersion,
                online = (DateTime.UtcNow - m.LastSeen).TotalSeconds < 90,
                m.CurrentVersion,
                profileId = m.ProfileId,
                profileName = m.CustomRulesJson != null ? "Пользовательский" : m.Profile?.Name,
                profileVersion = m.CustomRulesJson != null
                    ? m.CustomConfigVersion
                    : m.Profile?.Version ?? 0,
                configOutdated = m.CustomRulesJson != null
                    ? m.CurrentVersion < m.CustomConfigVersion
                    : m.Profile != null && m.CurrentVersion < m.Profile.Version,
                m.UnlockUntil
            }), Json);
        });

        app.MapGet("/api/profiles", async (SkadiDb db) =>
            Results.Json(await db.Profiles
                .Select(p => new { p.Id, p.Name, p.RulesJson, p.Version })
                .ToListAsync(), Json));

        app.MapPost("/api/profiles", async (HttpContext ctx, SkadiDb db) =>
        {
            var req = await ReadJsonAsync(ctx);
            var profile = new Profile
            {
                Name = req.GetProperty("name").GetString() ?? "Новый профиль",
                RulesJson = req.GetProperty("rulesJson").GetString() ?? "{\"rules\":[]}"
            };
            db.Profiles.Add(profile);
            await db.SaveChangesAsync();
            return Results.Json(new { profile.Id }, Json);
        });

        app.MapPut("/api/profiles/{id}", async (int id, HttpContext ctx, SkadiDb db) =>
        {
            var profile = await db.Profiles.FindAsync(id);
            if (profile == null) return Results.NotFound();
            var req = await ReadJsonAsync(ctx);
            profile.Name = req.GetProperty("name").GetString() ?? profile.Name;
            profile.RulesJson = req.GetProperty("rulesJson").GetString() ?? profile.RulesJson;
            profile.Version++;
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        app.MapPost("/api/profiles/{id}/apply", async (int id, HttpContext ctx, SkadiDb db) =>
        {
            var profile = await db.Profiles.FindAsync(id);
            if (profile == null) return Results.NotFound();
            var req = await ReadJsonAsync(ctx);
            var ids = req.GetProperty("machineIds").EnumerateArray()
                .Select(e => e.GetString() ?? "").ToList();

            var machines = await db.Machines
                .Where(m => ids.Contains(m.MachineId)).ToListAsync();
            foreach (var m in machines)
            {
                m.ProfileId = id;
                db.Events.Add(new Event
                {
                    MachineId = m.MachineId,
                    Type = "profile_applied",
                    PayloadJson = JsonSerializer.Serialize(new
                        { profile = profile.Name, version = profile.Version })
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        app.MapPost("/api/override", async (HttpContext ctx, SkadiDb db) =>
        {
            var req = await ReadJsonAsync(ctx);
            var action = req.GetProperty("action").GetString() ?? "unlock";
            var ttlSec = req.TryGetProperty("ttlSec", out var t) ? t.GetInt32() : 0;
            var ids = req.GetProperty("machineIds").EnumerateArray()
                .Select(e => e.GetString() ?? "").ToList();

            var machines = await db.Machines
                .Where(m => ids.Contains(m.MachineId)).ToListAsync();
            foreach (var m in machines)
            {
                m.UnlockUntil = action == "unlock"
                    ? DateTime.UtcNow.AddSeconds(ttlSec)
                    : null;
                db.Events.Add(new Event
                {
                    MachineId = m.MachineId,
                    Type = action == "unlock" ? "unlocked" : "locked",
                    PayloadJson = JsonSerializer.Serialize(new { ttlSec })
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        app.MapPut("/api/machines/{machineId}/rules", async (string machineId, HttpContext ctx, SkadiDb db) =>
        {
            var machine = await db.Machines.FirstOrDefaultAsync(m => m.MachineId == machineId);
            if (machine == null) return Results.NotFound();
            var req = await ReadJsonAsync(ctx);
            machine.CustomRulesJson = req.GetProperty("rulesJson").GetString() ?? "{\"rules\":[]}";
            machine.CustomConfigVersion++;
            db.Events.Add(new Event
            {
                MachineId = machineId,
                Type = "custom_config",
                PayloadJson = JsonSerializer.Serialize(new { version = machine.CustomConfigVersion })
            });
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        app.MapDelete("/api/machines/{machineId}/rules", async (string machineId, SkadiDb db) =>
        {
            var machine = await db.Machines.FirstOrDefaultAsync(m => m.MachineId == machineId);
            if (machine == null) return Results.NotFound();
            machine.CustomRulesJson = null;
            db.Events.Add(new Event
            {
                MachineId = machineId,
                Type = "custom_config_reset",
                PayloadJson = "{}"
            });
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        app.MapPost("/api/discover/scan", async () =>
        {
            var found = await Discovery.ScanAsync();
            return Results.Json(new { found }, Json);
        });

        app.MapGet("/api/events", async (HttpContext ctx, SkadiDb db) =>
        {
            var machineId = ctx.Request.Query["machineId"].ToString();
            var query = db.Events.AsQueryable();
            if (!string.IsNullOrEmpty(machineId))
                query = query.Where(e => e.MachineId == machineId);
            var events = await query.OrderByDescending(e => e.CreatedAt).Take(200).ToListAsync();
            return Results.Json(events.Select(e => new
            {
                e.MachineId, e.Type, e.PayloadJson, e.CreatedAt
            }), Json);
        });

        // ---------- Теневая корзина ----------

        app.MapGet("/api/machines/{machineId}/vault", async (string machineId, SkadiDb db) =>
        {
            var items = await db.VaultItems
                .Where(v => v.MachineId == machineId)
                .OrderByDescending(v => v.DeletedAt)
                .ToListAsync();
            return Results.Json(items.Select(v => new
            {
                v.ItemId, v.FileName, v.OriginalPath, v.Size, v.DeletedAt
            }), Json);
        });

        app.MapPost("/api/machines/{machineId}/vault/restore",
            async (string machineId, HttpContext ctx, SkadiDb db) =>
            {
                await AddVaultCommands(db, ctx, machineId, "restore");
                return Results.Ok();
            });

        app.MapPost("/api/machines/{machineId}/vault/purge",
            async (string machineId, HttpContext ctx, SkadiDb db) =>
            {
                await AddVaultCommands(db, ctx, machineId, "purge");
                return Results.Ok();
            });
    }

    /// <summary>Ставит в очередь команды restore/purge для выбранных записей корзины.</summary>
    private static async Task AddVaultCommands(
        SkadiDb db, HttpContext ctx, string machineId, string action)
    {
        var req = await ReadJsonAsync(ctx);
        var itemIds = req.GetProperty("itemIds").EnumerateArray()
            .Select(e => e.GetString() ?? "").Where(s => s.Length > 0).ToList();

        // Не дублируем команды на те же записи.
        var pending = db.RestoreCommands
            .Where(c => c.MachineId == machineId && itemIds.Contains(c.ItemId))
            .Select(c => c.ItemId).ToHashSet();

        foreach (var itemId in itemIds.Where(id => !pending.Contains(id)))
        {
            db.RestoreCommands.Add(new RestoreCommand
            {
                MachineId = machineId,
                CmdId = Guid.NewGuid().ToString("N"),
                ItemId = itemId,
                Action = action
            });
        }
        await db.SaveChangesAsync();
    }

    /// <summary>Полный снапшот теневой корзины агента: upsert + удаление пропавших записей.</summary>
    private static void ApplyVaultSync(SkadiDb db, string machineId, JsonElement payload)
    {
        if (!payload.TryGetProperty("items", out var items) ||
            items.ValueKind != JsonValueKind.Array)
            return;

        var existing = db.VaultItems.Where(v => v.MachineId == machineId).ToList();
        var byItemId = existing.ToDictionary(v => v.ItemId);
        var seen = new HashSet<string>();

        foreach (var el in items.EnumerateArray())
        {
            var itemId = el.TryGetProperty("itemId", out var iid)
                ? iid.GetString() ?? "" : "";
            if (itemId.Length == 0) continue;
            seen.Add(itemId);

            var fileName = el.TryGetProperty("fileName", out var fn)
                ? fn.GetString() ?? "" : "";
            var originalPath = el.TryGetProperty("originalPath", out var op)
                ? op.GetString() ?? "" : "";
            var size = el.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0;
            var deletedAt = el.TryGetProperty("deletedAt", out var da) &&
                            DateTime.TryParse(da.GetString(), out var parsed)
                ? parsed.ToUniversalTime() : DateTime.UtcNow;

            if (byItemId.TryGetValue(itemId, out var row))
            {
                row.FileName = fileName;
                row.OriginalPath = originalPath;
                row.Size = size;
                row.DeletedAt = deletedAt;
            }
            else
            {
                // Дубль itemId внутри одного снапшота обновит только что созданную
                // запись, а не добавит вторую (UNIQUE по MachineId+ItemId).
                var added = new RecycleVaultItem
                {
                    MachineId = machineId,
                    ItemId = itemId,
                    FileName = fileName,
                    OriginalPath = originalPath,
                    Size = size,
                    DeletedAt = deletedAt
                };
                db.VaultItems.Add(added);
                byItemId[itemId] = added;
            }
        }

        // Записи, пропавшие из снапшота (восстановлены или вытеснены), убираем.
        var gone = existing.Where(v => !seen.Contains(v.ItemId)).ToList();
        db.VaultItems.RemoveRange(gone);
    }

    // ---------- helpers ----------

    private static string? ExtractBearer(HttpContext ctx)
    {
        var header = ctx.Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ") ? header["Bearer ".Length..] : null;
    }

    private static async Task<Machine?> FindMachineByTokenAsync(HttpContext ctx, string token)
    {
        var db = ctx.RequestServices.GetRequiredService<SkadiDb>();
        var hash = HashToken(token);
        return await db.Machines.FirstOrDefaultAsync(m => m.TokenHash == hash);
    }

    private static async Task<Machine?> CurrentMachineAsync(HttpContext ctx, SkadiDb db)
    {
        var token = ExtractBearer(ctx);
        if (token == null) return null;
        var hash = HashToken(token);
        return await db.Machines.FirstOrDefaultAsync(m => m.TokenHash == hash);
    }

    /// <summary>machineId из тела запроса, если агент его прислал.</summary>
    private static string? BodyMachineId(JsonElement req) =>
        req.TryGetProperty("machineId", out var mid) &&
        mid.ValueKind == JsonValueKind.String
            ? mid.GetString()
            : null;

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static async Task<JsonElement> ReadJsonAsync(HttpContext ctx) =>
        (await JsonDocument.ParseAsync(ctx.Request.Body)).RootElement;
}
