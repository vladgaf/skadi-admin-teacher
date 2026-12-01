using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using SkadiAdminTeacher.Data;

namespace SkadiAdminTeacher.Server;

/// <summary>
/// Сканирование подсети кабинета: стучимся в порт 5123 каждого хоста
/// запросом "SKADI-PROBE &lt;секрет&gt;". Отвечают только агенты Skadi —
/// заносим их в базу с последней кешированной версией конфига.
/// Агент при этом сам запоминает нас как сервер («кто первый постучался»).
/// </summary>
public static class Discovery
{
    public const int ProbePort = 5123;
    private const string Secret = "skadi-classroom";

    private static readonly object DbLock = new();

    public static async Task<int> ScanAsync(CancellationToken ct = default)
    {
        var targets = GetSubnetTargets();
        if (targets.Count == 0) return 0;

        var found = 0;
        using var sem = new SemaphoreSlim(64);
        await Task.WhenAll(targets.Select(async ip =>
        {
            await sem.WaitAsync(ct);
            try
            {
                var reply = await ProbeAsync(ip, ct);
                if (reply != null)
                {
                    Upsert(ip, reply.Value);
                    Interlocked.Increment(ref found);
                }
            }
            catch
            {
                // Хост не ответил или ответил мусором — не наш агент.
            }
            finally
            {
                sem.Release();
            }
        }));
        return found;
    }

    private static async Task<JsonElement?> ProbeAsync(IPAddress ip, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(800);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(ip, ProbePort, timeout.Token);
            var stream = client.GetStream();
            await stream.WriteAsync(
                Encoding.UTF8.GetBytes($"SKADI-PROBE {Secret}\n"), timeout.Token);
            var buffer = new byte[4096];
            var read = await stream.ReadAsync(buffer, timeout.Token);
            if (read == 0) return null;
            return JsonDocument.Parse(
                buffer.AsSpan(0, read).ToArray()).RootElement.Clone();
        }
        catch
        {
            return null;
        }
    }

    private static void Upsert(IPAddress ip, JsonElement reply)
    {
        var machineId = reply.TryGetProperty("machineId", out var m)
            ? m.GetString() ?? "" : "";
        if (machineId == "") return;

        lock (DbLock)
        {
            using var db = new SkadiDb();
            var machine = db.Machines.FirstOrDefault(x => x.MachineId == machineId);
            if (machine == null)
            {
                machine = new Machine { MachineId = machineId };
                db.Machines.Add(machine);
                db.Events.Add(new Event
                {
                    MachineId = machineId,
                    Type = "discovered",
                    PayloadJson = JsonSerializer.Serialize(new { ip = ip.ToString() })
                });
            }
            machine.Hostname = reply.TryGetProperty("hostname", out var h)
                ? h.GetString() ?? "" : "";
            machine.AgentVersion = reply.TryGetProperty("version", out var v)
                ? v.GetString() ?? "" : "";
            if (reply.TryGetProperty("configVersion", out var cv))
                machine.CurrentVersion = cv.GetInt32();
            machine.LastSeen = DateTime.UtcNow;
            db.SaveChanges();
        }
    }

    /// <summary>Все хосты локальных подсетей (не больше /22 на интерфейс).</summary>
    private static List<IPAddress> GetSubnetTargets()
    {
        var targets = new List<IPAddress>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            foreach (var addr in nic.GetIPProperties().UnicastAddresses)
            {
                if (addr.Address.AddressFamily != AddressFamily.InterNetwork ||
                    addr.IPv4Mask == null)
                    continue;

                var self = ToUInt(addr.Address.GetAddressBytes());
                var mask = ToUInt(addr.IPv4Mask.GetAddressBytes());
                var network = self & mask;
                var broadcast = network | ~mask;
                if (broadcast - network > 1022)
                    broadcast = network + 1022;

                for (var v = network + 1; v < broadcast; v++)
                    if (v != self)
                        targets.Add(new IPAddress(ToBytes(v)));
            }
        }
        return targets.Distinct().ToList();
    }

    private static uint ToUInt(byte[] b) =>
        ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];

    private static byte[] ToBytes(uint v) =>
        [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
}
