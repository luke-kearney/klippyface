using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Klippyface.Server.Data;
using Klippyface.Server.Models;
using Klippyface.Server.Services;
using Klippyface.Server.Services.Moonraker;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Klippyface.Server.Tests.Moonraker;

/// <summary>
/// What nodes are sent: only the keys their faces bind to, from the printer they
/// follow, and display commands by name or by printer.
/// </summary>
public class NodeStateRelayTests : IAsyncLifetime
{
    private const string Desk = "AA:AA:AA:AA:AA:01";
    private const string Shelf = "AA:AA:AA:AA:AA:02";
    private const string Garage = "AA:AA:AA:AA:AA:03";

    // Desk and Shelf follow the default printer (A); Garage picked B
    private const string PrinterA = "printer-a";
    private const string PrinterB = "printer-b";

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly TestDirectory _printers = new();
    private readonly PrinterStateStore _store;
    private readonly PrinterStateStore _storeB;
    private readonly NodeStatusService _nodes = new(NullLogger<NodeStatusService>.Instance);
    private readonly Dictionary<string, RecordingSocket> _sockets = new();
    private ServiceProvider _services = null!;
    private NodeStateRelay _relay = null!;

    public NodeStateRelayTests()
    {
        _store = _printers.Add(PrinterA);
        _storeB = _printers.Add(PrinterB);
    }

    public async ValueTask InitializeAsync()
    {
        await _connection.OpenAsync();
        _services = new ServiceCollection()
            .AddDbContext<KlippyfaceDbContext>(o => o.UseSqlite(_connection))
            .BuildServiceProvider();

        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KlippyfaceDbContext>();
            await db.Database.EnsureCreatedAsync();
            AddGroup(db, "idle", "heater_bed.temperature");
            AddGroup(db, "printing", "extruder.temperature", "print_stats.progress");
            AddGroup(db, "unused", "extruder1.target");
            AddNode(db, Desk, "Desk", defaultGroup: "idle", triggers: """{"state:printing":"printing"}""");
            AddNode(db, Shelf, "Shelf", defaultGroup: "idle", triggers: "{}");
            db.Printers.Add(new Printer { Id = PrinterA, Name = "A" });
            db.Printers.Add(new Printer { Id = PrinterB, Name = "B" });
            AddNode(db, Garage, "Garage", defaultGroup: "idle", triggers: """{"state:printing":"printing"}""", PrinterB);
            await db.SaveChangesAsync();
        }

        _relay = new NodeStateRelay(_nodes, _printers, _services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<NodeStateRelay>.Instance);

        _store.Replace(JsonNode.Parse("""
            {"print_stats": {"state": "printing"}, "display_status": {"progress": 0.5},
             "extruder": {"temperature": 210.0}, "extruder1": {"target": 0.0},
             "heater_bed": {"temperature": 60.0}}
            """)!.AsObject());
        _storeB.Replace(JsonNode.Parse("""
            {"print_stats": {"state": "standby"}, "extruder": {"temperature": 25.0}, "heater_bed": {"temperature": 22.0}}
            """)!.AsObject());

        foreach (var mac in new[] { Desk, Shelf, Garage })
        {
            _sockets[mac] = new RecordingSocket();
            _nodes.Register(mac, _sockets[mac], 1);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _nodes.Dispose();
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Hello_sends_status_and_a_snapshot_of_bound_keys()
    {
        await _relay.OnNodeHelloAsync(Desk);

        var sent = _sockets[Desk].Messages;
        Assert.Equal("moonraker_status", sent[0]["type"]!.GetValue<string>());
        Assert.False(sent[0]["connected"]!.GetValue<bool>());

        Assert.Equal("state", sent[1]["type"]!.GetValue<string>());
        Assert.True(sent[1]["full"]!.GetValue<bool>());
        Assert.Equal(
            ["extruder.temperature", "heater_bed.temperature", "klippyface.active", "klippyface.state", "print_stats.progress"],
            sent[1]["values"]!.AsObject().Select(v => v.Key).Order());
    }

    [Fact]
    public async Task Changes_go_only_to_nodes_that_bind_them()
    {
        await _relay.OnNodeHelloAsync(Desk);
        await _relay.OnNodeHelloAsync(Shelf);
        _sockets[Desk].Messages.Clear();
        _sockets[Shelf].Messages.Clear();

        await _relay.OnStateChangedAsync(PrinterA, _store.Apply(JsonNode.Parse("""{"extruder1": {"target": 200.0}}""")!.AsObject()));
        await _relay.OnStateChangedAsync(PrinterA, _store.Apply(JsonNode.Parse("""{"extruder": {"temperature": 211.0}}""")!.AsObject()));

        var desk = Assert.Single(_sockets[Desk].Messages);
        Assert.False(desk["full"]!.GetValue<bool>());
        Assert.Equal(211.0, desk["values"]!["extruder.temperature"]!.GetValue<double>());
        Assert.Empty(_sockets[Shelf].Messages);
    }

    [Fact]
    public async Task Keys_that_colour_elements_are_sent_too()
    {
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KlippyfaceDbContext>();
            var frame = await db.Frames.FirstAsync(f => f.Set.GroupId == "idle");
            db.FrameElements.Add(new FrameElement { FrameId = frame.Id, Type = "sprite", Value = "spool", ColorKey = "spool.color" });
            await db.SaveChangesAsync();
        }
        _store.ReplaceSource("spool", new JsonObject { ["color"] = "#FF6A13", ["vendor"] = "eSun" });

        await _relay.OnNodeHelloAsync(Shelf);

        var values = _sockets[Shelf].Messages[1]["values"]!.AsObject();
        Assert.Equal("#FF6A13", values["spool.color"]!.GetValue<string>());
        Assert.False(values.ContainsKey("spool.vendor"));
    }

    [Fact]
    public async Task A_combined_temperature_key_sends_the_temperature_and_the_target()
    {
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KlippyfaceDbContext>();
            var frame = await db.Frames.FirstAsync(f => f.Set.GroupId == "idle");
            db.FrameElements.Add(new FrameElement { FrameId = frame.Id, Type = "datavalue", Value = "extruder.temps" });
            await db.SaveChangesAsync();
        }
        _store.Apply(JsonNode.Parse("""{"extruder": {"target": 220.0}}""")!.AsObject());

        await _relay.OnNodeHelloAsync(Shelf);

        var values = _sockets[Shelf].Messages[1]["values"]!.AsObject();
        Assert.Equal(210.0, values["extruder.temperature"]!.GetValue<double>());
        Assert.Equal(220.0, values["extruder.target"]!.GetValue<double>());

        _sockets[Shelf].Messages.Clear();
        await _relay.OnStateChangedAsync(PrinterA, _store.Apply(JsonNode.Parse("""{"extruder": {"target": 0.0}}""")!.AsObject()));
        Assert.Equal(0.0, Assert.Single(_sockets[Shelf].Messages)["values"]!["extruder.target"]!.GetValue<double>());
    }

    [Fact]
    public async Task A_bars_key_is_sent_too()
    {
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KlippyfaceDbContext>();
            var frame = await db.Frames.FirstAsync(f => f.Set.GroupId == "idle");
            db.FrameElements.Add(new FrameElement { FrameId = frame.Id, Type = "bar", Value = "print_stats.progress" });
            await db.SaveChangesAsync();
        }

        await _relay.OnNodeHelloAsync(Shelf);

        Assert.Equal(0.5, _sockets[Shelf].Messages[1]["values"]!["print_stats.progress"]!.GetValue<double>());
    }

    [Fact]
    public async Task Connection_changes_go_to_the_printers_nodes()
    {
        await HelloAllAsync();

        await _relay.OnStatusChangedAsync(PrinterA, new MoonrakerStatus(MoonrakerState.Ready, null, []));

        foreach (var mac in new[] { Desk, Shelf })
        {
            var message = Assert.Single(_sockets[mac].Messages);
            Assert.Equal("moonraker_status", message["type"]!.GetValue<string>());
            Assert.True(message["connected"]!.GetValue<bool>());
        }
        Assert.Empty(_sockets[Garage].Messages);
    }

    [Fact]
    public async Task A_node_gets_the_state_of_the_printer_it_picked()
    {
        await _relay.OnStatusChangedAsync(PrinterB, new MoonrakerStatus(MoonrakerState.Ready, null, []));
        await _relay.OnNodeHelloAsync(Garage);

        var sent = _sockets[Garage].Messages;
        Assert.True(sent[0]["connected"]!.GetValue<bool>());
        Assert.Equal(25.0, sent[1]["values"]!["extruder.temperature"]!.GetValue<double>());
        Assert.Equal("idle", sent[1]["values"]!["klippyface.state"]!.GetValue<string>());
    }

    [Fact]
    public async Task Changes_go_only_to_nodes_following_that_printer()
    {
        await HelloAllAsync();

        await _relay.OnStateChangedAsync(PrinterB, _storeB.Apply(JsonNode.Parse("""{"extruder": {"temperature": 30.0}}""")!.AsObject()));

        var garage = Assert.Single(_sockets[Garage].Messages);
        Assert.Equal(30.0, garage["values"]!["extruder.temperature"]!.GetValue<double>());
        Assert.Empty(_sockets[Desk].Messages);
        Assert.Empty(_sockets[Shelf].Messages);
    }

    [Fact]
    public async Task Moving_a_node_sends_the_new_printers_status_and_state()
    {
        await HelloAllAsync();
        await SetPrinterAsync(Desk, PrinterB);

        await _relay.ResyncAsync(Desk);

        var sent = _sockets[Desk].Messages;
        Assert.Equal("moonraker_status", sent[0]["type"]!.GetValue<string>());
        Assert.True(sent[1]["full"]!.GetValue<bool>());
        Assert.Equal(25.0, sent[1]["values"]!["extruder.temperature"]!.GetValue<double>());
        Assert.False(sent[1]["values"]!.AsObject().ContainsKey("print_stats.progress"));
        Assert.All(_sockets.Where(s => s.Key != Desk), s => Assert.Empty(s.Value.Messages));

        sent.Clear();
        await _relay.OnStateChangedAsync(PrinterA, _store.Apply(JsonNode.Parse("""{"extruder": {"temperature": 212.0}}""")!.AsObject()));
        Assert.Empty(sent);
    }

    [Fact]
    public async Task A_hello_in_flight_cannot_undo_a_move()
    {
        await HelloAllAsync();

        // Desk re-announces, and its hello stalls after reading printer A
        using var stalled = _printers.StallNextResolve();
        var hello = Task.Run(() => _relay.OnNodeHelloAsync(Desk), TestContext.Current.CancellationToken);
        stalled.WaitUntilReached();

        await SetPrinterAsync(Desk, PrinterB);
        var resync = Task.Run(() => _relay.ResyncAsync(Desk), TestContext.Current.CancellationToken);
        await Task.WhenAny(resync, Task.Delay(200, TestContext.Current.CancellationToken));
        stalled.Release();
        await Task.WhenAll(hello, resync);

        var last = _sockets[Desk].Messages.Last(m => m["type"]!.GetValue<string>() == "state");
        Assert.Equal(25.0, last["values"]!["extruder.temperature"]!.GetValue<double>());

        _sockets[Desk].Messages.Clear();
        await _relay.OnStateChangedAsync(PrinterB, _storeB.Apply(JsonNode.Parse("""{"heater_bed": {"temperature": 30.0}}""")!.AsObject()));
        Assert.Single(_sockets[Desk].Messages);
    }

    [Fact]
    public async Task A_dead_socket_does_not_stop_a_resync()
    {
        await HelloAllAsync();
        _sockets[Desk].Broken = true;
        await SetPrinterAsync(Shelf, PrinterB);

        await _relay.ResyncAsync();

        var state = _sockets[Shelf].Messages.Single(m => m["type"]!.GetValue<string>() == "state");
        Assert.Equal(22.0, state["values"]!["heater_bed.temperature"]!.GetValue<double>());
        Assert.Single(_sockets[Garage].Messages, m => m["type"]!.GetValue<string>() == "state");
    }

    [Fact]
    public async Task Nodes_of_a_removed_printer_follow_the_default()
    {
        await HelloAllAsync();
        _printers.Remove(PrinterB);

        await _relay.OnPrintersChangedAsync();

        var state = _sockets[Garage].Messages.Single(m => m["type"]!.GetValue<string>() == "state");
        Assert.Equal(210.0, state["values"]!["extruder.temperature"]!.GetValue<double>());

        // Late events from the removed connection go nowhere
        _sockets[Garage].Messages.Clear();
        await _relay.OnStateChangedAsync(PrinterB, _storeB.Apply(JsonNode.Parse("""{"extruder": {"temperature": 40.0}}""")!.AsObject()));
        Assert.Empty(_sockets[Garage].Messages);
    }

    [Fact]
    public async Task With_no_printers_nodes_get_offline_and_an_empty_state()
    {
        _printers.Remove(PrinterA);
        _printers.Remove(PrinterB);

        await _relay.OnNodeHelloAsync(Desk);

        var sent = _sockets[Desk].Messages;
        Assert.False(sent[0]["connected"]!.GetValue<bool>());
        Assert.Empty(sent[1]["values"]!.AsObject());
    }

    [Fact]
    public async Task Display_command_with_a_node_name_goes_to_that_node()
    {
        await HelloAllAsync();

        await _relay.OnGcodeResponseAsync(PrinterB, "echo: display:node=shelf group=win set=party loop=2");

        Assert.Empty(_sockets[Desk].Messages);
        Assert.Empty(_sockets[Garage].Messages);
        var message = Assert.Single(_sockets[Shelf].Messages);
        Assert.Equal("display_cmd", message["type"]!.GetValue<string>());
        Assert.Equal("win", message["group"]!.GetValue<string>());
        Assert.Equal("party", message["set"]!.GetValue<string>());
        Assert.Equal(2, message["loop"]!.GetValue<int>());
    }

    [Fact]
    public async Task Display_command_without_a_node_goes_to_the_printers_nodes()
    {
        await HelloAllAsync();

        await _relay.OnGcodeResponseAsync(PrinterA, "echo: display:group=win");

        Assert.Single(_sockets[Desk].Messages);
        Assert.Single(_sockets[Shelf].Messages);
        Assert.Empty(_sockets[Garage].Messages);
    }

    [Fact]
    public async Task Other_console_lines_are_ignored()
    {
        await _relay.OnGcodeResponseAsync(PrinterA, "echo: Homing done");

        Assert.All(_sockets.Values, s => Assert.Empty(s.Messages));
    }

    /// <summary>Every node says hello; the replies are cleared so tests see only what follows.</summary>
    private async Task HelloAllAsync()
    {
        foreach (var (mac, socket) in _sockets)
        {
            await _relay.OnNodeHelloAsync(mac);
            socket.Messages.Clear();
        }
    }

    private async Task SetPrinterAsync(string mac, string? printerId)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KlippyfaceDbContext>();
        var node = await db.Nodes.FirstAsync(n => n.MacAddress == mac);
        node.PrinterId = printerId;
        await db.SaveChangesAsync();
    }

    private static void AddGroup(KlippyfaceDbContext db, string id, params string[] keys)
    {
        var frame = new Frame();
        foreach (var key in keys)
            frame.Elements.Add(new FrameElement { Type = "datavalue", Value = key });
        frame.Elements.Add(new FrameElement { Type = "text", Value = "not a key" });

        var set = new Set { GroupId = id };
        set.Frames.Add(frame);
        var group = new Group { Id = id, Label = id };
        group.Sets.Add(set);
        db.Groups.Add(group);
    }

    private static void AddNode(KlippyfaceDbContext db, string mac, string name, string defaultGroup, string triggers,
                                string? printerId = null)
    {
        var node = new Node { MacAddress = mac, FriendlyName = name, PrinterId = printerId };
        var display = new NodeDisplay { NodeId = node.Id, Label = "main", DriverType = "sh1106" };
        node.Displays.Add(display);
        node.Assignments.Add(new Assignment
        {
            NodeId = node.Id, DisplayId = display.Id, DefaultGroup = defaultGroup, TriggersJson = triggers,
        });
        db.Nodes.Add(node);
    }

    /// <summary>Printers by id, the first added being the default.</summary>
    private sealed class TestDirectory : IPrinterDirectory
    {
        private readonly List<(string Id, PrinterStateStore Store)> _printers = [];
        private Stall? _stall;

        public PrinterStateStore Add(string id)
        {
            var store = new PrinterStateStore();
            _printers.Add((id, store));
            return store;
        }

        public void Remove(string id) => _printers.RemoveAll(p => p.Id == id);

        public string? Resolve(string? printerId)
        {
            Interlocked.Exchange(ref _stall, null)?.Hold();
            return _printers.Any(p => p.Id == printerId) ? printerId : _printers.FirstOrDefault().Id;
        }

        /// <summary>The next <see cref="Resolve"/> waits until released, as a hello caught mid-way.</summary>
        public Stall StallNextResolve() => _stall = new Stall();

        public PrinterStateStore? Store(string printerId) => _printers.FirstOrDefault(p => p.Id == printerId).Store;
    }

    private sealed class Stall : IDisposable
    {
        private readonly ManualResetEventSlim _reached = new();
        private readonly ManualResetEventSlim _released = new();

        public void Hold()
        {
            _reached.Set();
            _released.Wait(TimeSpan.FromSeconds(10));
        }

        public void WaitUntilReached() => Assert.True(_reached.Wait(TimeSpan.FromSeconds(10)));
        public void Release() => _released.Set();
        public void Dispose() => _released.Set();
    }
}
