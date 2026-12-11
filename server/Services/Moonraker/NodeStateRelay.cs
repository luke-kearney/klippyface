using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Klippyface.Server.Data;
using Klippyface.Server.Models;

namespace Klippyface.Server.Services.Moonraker;

/// <summary>
/// Passes printer state from each printer's <see cref="MoonrakerService"/> to the
/// nodes that follow it, over their WebSocket. Each node gets only the keys its
/// faces bind to (plus the print state that drives triggers): a full snapshot on
/// hello, then changes.
/// </summary>
public sealed class NodeStateRelay(
    NodeStatusService nodes,
    IPrinterDirectory printers,
    IServiceScopeFactory scopes,
    ILogger<NodeStateRelay> log) : IPrinterEvents
{
    /// <summary>Drives the node's state:* triggers, so every node gets it.</summary>
    public const string PrintStateKey = PrinterStateStore.DisplayStateKey;

    // Keys each node binds to, and the printer it follows ("" for none), by MAC;
    // reloaded on every hello (nodes re-announce after applying a config) and resync
    private readonly ConcurrentDictionary<string, IReadOnlySet<string>> _keys = new();
    private readonly ConcurrentDictionary<string, string> _printerOf = new();
    // One publish at a time, so a hello's full snapshot can't overtake (or be overtaken by) a change
    private readonly SemaphoreSlim _publish = new(1, 1);
    private readonly ConcurrentDictionary<string, bool> _connected = new();

    public async Task OnNodeHelloAsync(string mac)
    {
        // The node is read inside the lock too: a hello that read it before its printer
        // changed can't then finish after the resync that follows the change
        await _publish.WaitAsync();
        try
        {
            var (keys, printerId) = await LoadNodeAsync(mac);
            var printer = printers.Resolve(printerId);
            _keys[mac] = keys;
            _printerOf[mac] = printer ?? "";

            var store = printer is null ? null : printers.Store(printer);
            var connected = printer is not null && _connected.GetValueOrDefault(printer);
            await nodes.SendToNodeAsync(mac, StatusMessage(connected));
            await nodes.SendToNodeAsync(mac, StateMessage(full: true, store?.Snapshot(keys) ?? []));
        }
        finally
        {
            _publish.Release();
        }
    }

    /// <summary>
    /// Send a node (or every connected node) its printer's status and a full state
    /// again, after it moved to another printer or printers were added or removed.
    /// </summary>
    public async Task ResyncAsync(string? mac = null)
    {
        var targets = ConnectedNodes().Where(m => mac is null || m == mac).ToList();
        foreach (var target in targets)
        {
            // A node whose socket just died mustn't keep the rest from being told
            try
            {
                await OnNodeHelloAsync(target);
            }
            catch (Exception e)
            {
                log.LogWarning("Couldn't resend printer state to {Node}: {Message}", target, e.Message);
            }
        }
    }

    public Task OnPrintersChangedAsync() => ResyncAsync();

    public async Task OnStatusChangedAsync(string printerId, MoonrakerStatus status)
    {
        if (printers.Store(printerId) is null) return;   // removed
        if (_connected.GetValueOrDefault(printerId) == status.Connected) return;
        _connected[printerId] = status.Connected;

        await _publish.WaitAsync();
        try
        {
            await Task.WhenAll(NodesOf(printerId).Select(mac => nodes.SendToNodeAsync(mac, StatusMessage(status.Connected))));
        }
        finally
        {
            _publish.Release();
        }
    }

    public async Task OnStateChangedAsync(string printerId, IReadOnlyDictionary<string, JsonNode?> changes)
    {
        if (printers.Store(printerId) is null) return;
        await _publish.WaitAsync();
        try
        {
            var sends = new List<Task>();
            foreach (var mac in NodesOf(printerId))
            {
                if (!_keys.TryGetValue(mac, out var keys)) continue;
                var values = changes.Where(c => keys.Contains(c.Key)).ToDictionary(c => c.Key, c => c.Value);
                if (values.Count > 0)
                    sends.Add(nodes.SendToNodeAsync(mac, StateMessage(full: false, values)));
            }
            await Task.WhenAll(sends);
        }
        finally
        {
            _publish.Release();
        }
    }

    /// <summary>
    /// A display: line goes to the node named by node= (whatever printer it follows),
    /// or else to every node following the printer that printed it.
    /// </summary>
    public async Task OnGcodeResponseAsync(string printerId, string line)
    {
        if (DisplayCommand.TryParse(line) is not { } command) return;

        var targets = command.Node is null ? NodesOf(printerId).ToList() : await FindNodesAsync(command.Node);
        log.LogInformation("Display command group={Group} set={Set} for {Targets}",
            command.Group, command.Set, targets.Count == 0 ? "no connected node" : string.Join(", ", targets));

        var message = new JsonObject { ["type"] = "display_cmd", ["group"] = command.Group };
        if (command.Set is not null) message["set"] = command.Set;
        if (command.Loop is not null) message["loop"] = command.Loop;

        await Task.WhenAll(targets.Select(mac => nodes.SendToNodeAsync(mac, (JsonObject)message.DeepClone())));
    }

    /// <summary>Connected nodes that follow this printer.</summary>
    private IEnumerable<string> NodesOf(string printerId) =>
        ConnectedNodes().Where(mac => _printerOf.TryGetValue(mac, out var p) && p == printerId);

    private IEnumerable<string> ConnectedNodes() => nodes.GetConnectedNodeIds();

    /// <summary>Connected nodes whose name, MAC or id matches <c>node=</c>.</summary>
    private async Task<List<string>> FindNodesAsync(string name)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KlippyfaceDbContext>();
        var all = await db.Nodes.Select(n => new { n.Id, n.MacAddress, n.FriendlyName }).ToListAsync();
        var connected = ConnectedNodes().ToHashSet();
        return all
            .Where(n => connected.Contains(n.MacAddress)
                        && (string.Equals(n.FriendlyName, name, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(n.MacAddress, name, StringComparison.OrdinalIgnoreCase)
                            || n.Id == name))
            .Select(n => n.MacAddress)
            .ToList();
    }

    /// <summary>
    /// The printer the node picked (null: the default), and the data keys bound by
    /// datavalue and bar elements, or colouring elements, in any group its displays can show.
    /// </summary>
    private async Task<(IReadOnlySet<string> Keys, string? PrinterId)> LoadNodeAsync(string mac)
    {
        var keys = new HashSet<string> { PrintStateKey, PrinterStateStore.ActiveKey };
        string? printerId = null;
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<KlippyfaceDbContext>();
            printerId = await db.Nodes.Where(n => n.MacAddress == mac).Select(n => n.PrinterId).FirstOrDefaultAsync();
            var assignments = await db.Assignments
                .Where(a => a.Node.MacAddress == mac)
                .Select(a => new { a.DefaultGroup, a.TriggersJson })
                .ToListAsync();

            var groupIds = new HashSet<string>();
            foreach (var a in assignments)
            {
                if (!string.IsNullOrEmpty(a.DefaultGroup)) groupIds.Add(a.DefaultGroup);
                if (JsonNode.Parse(string.IsNullOrEmpty(a.TriggersJson) ? "{}" : a.TriggersJson) is JsonObject triggers)
                {
                    foreach (var (_, group) in triggers)
                    {
                        if (group is JsonValue v && v.TryGetValue<string>(out var id) && id.Length > 0)
                            groupIds.Add(id);
                    }
                }
            }

            keys.UnionWith(await db.FrameElements
                .Where(e => (e.Type == "datavalue" || e.Type == FrameElement.BarType) && groupIds.Contains(e.Frame.Set.GroupId))
                .Select(e => e.Value)
                .Distinct()
                .ToListAsync());
            // Elements coloured by a key (e.g. the filament colour)
            keys.UnionWith(await db.FrameElements
                .Where(e => e.ColorKey != "" && groupIds.Contains(e.Frame.Set.GroupId))
                .Select(e => e.ColorKey)
                .Distinct()
                .ToListAsync());
            // Keys the firmware puts together itself ("heater_bed.temps") need their parts sent
            keys.UnionWith(keys.SelectMany(DataKeyCatalog.Parts).ToList());
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Couldn't work out data keys for {Node}; sending print state only", mac);
        }
        return (keys, printerId);
    }

    private static JsonObject StatusMessage(bool connected) =>
        new() { ["type"] = "moonraker_status", ["connected"] = connected };

    private static JsonObject StateMessage(bool full, IReadOnlyDictionary<string, JsonNode?> values) => new()
    {
        ["type"] = "state",
        ["full"] = full,
        ["values"] = new JsonObject(values.Select(v => KeyValuePair.Create(v.Key, v.Value?.DeepClone()))),
    };
}
