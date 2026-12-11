using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Klippyface.Server.Data;
using Klippyface.Server.Models;

namespace Klippyface.Server.Services.Moonraker;

/// <summary>Which printer a node follows, and that printer's state. Implemented by <see cref="PrinterManager"/>.</summary>
public interface IPrinterDirectory
{
    /// <summary>
    /// The printer a node with this <see cref="Node.PrinterId"/> follows: that printer
    /// if it exists, else the default (oldest) one; null when there are no printers.
    /// </summary>
    string? Resolve(string? printerId);

    PrinterStateStore? Store(string printerId);
}

/// <summary>Told about everything every printer does, with the printer it came from (the node relay).</summary>
public interface IPrinterEvents
{
    Task OnStatusChangedAsync(string printerId, MoonrakerStatus status);
    Task OnStateChangedAsync(string printerId, IReadOnlyDictionary<string, JsonNode?> changes);
    Task OnGcodeResponseAsync(string printerId, string line);

    /// <summary>A printer was added or removed, so the default and which printer nodes follow may have changed.</summary>
    Task OnPrintersChangedAsync();
}

/// <summary>One printer's connection and the state it keeps.</summary>
public sealed class PrinterConnection(string id, DateTime createdAt, PrinterStateStore store, MoonrakerService service)
{
    public string Id { get; } = id;
    public DateTime CreatedAt { get; } = createdAt;
    public PrinterStateStore Store { get; } = store;
    public MoonrakerService Service { get; } = service;
}

/// <summary>
/// Runs a <see cref="MoonrakerService"/> with its own <see cref="PrinterStateStore"/>
/// for every saved printer, and tells the relay (<see cref="IPrinterEvents"/>) what
/// each one does. The oldest printer is the default, followed by nodes that haven't
/// picked one.
/// </summary>
public sealed class PrinterManager(
    IServiceScopeFactory scopes,
    IServiceProvider services,
    MoonrakerServiceOptions options,
    ILoggerFactory loggers) : IHostedService, IPrinterDirectory
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, PrinterConnection> _connections = new();
    // Resolved on first use: the relay depends on this class through IPrinterDirectory
    private IPrinterEvents Events => services.GetRequiredService<IPrinterEvents>();

    /// <summary>Every printer's connection, oldest (the default) first.</summary>
    public IReadOnlyList<PrinterConnection> All
    {
        get
        {
            lock (_lock)
                return _connections.Values.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
        }
    }

    public string? DefaultId => All.FirstOrDefault()?.Id;

    public PrinterConnection? Get(string id)
    {
        lock (_lock)
            return _connections.GetValueOrDefault(id);
    }

    public string? Resolve(string? printerId) =>
        printerId is not null && Get(printerId) is not null ? printerId : DefaultId;

    public PrinterStateStore? Store(string printerId) => Get(printerId)?.Store;

    public async Task StartAsync(CancellationToken ct)
    {
        List<Printer> printers;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KlippyfaceDbContext>();
            printers = await db.Printers.AsNoTracking().ToListAsync(ct);
        }
        foreach (var printer in printers)
            await StartConnectionAsync(printer.Id, printer.CreatedAt);
    }

    public async Task StopAsync(CancellationToken ct)
    {
        List<PrinterConnection> connections;
        lock (_lock)
        {
            connections = _connections.Values.ToList();
            _connections.Clear();
        }
        await Task.WhenAll(connections.Select(c => StopConnectionAsync(c, ct)));
    }

    /// <summary>Connect to a newly saved printer.</summary>
    public async Task AddAsync(Printer printer)
    {
        await StartConnectionAsync(printer.Id, printer.CreatedAt);
        await Events.OnPrintersChangedAsync();
    }

    /// <summary>Drop a printer's connection and start again with its saved settings.</summary>
    public void Reconnect(string id) => Get(id)?.Service.Reconnect();

    /// <summary>Disconnect a deleted printer; its nodes move to the default.</summary>
    public async Task RemoveAsync(string id)
    {
        PrinterConnection? connection;
        lock (_lock)
        {
            if (_connections.Remove(id, out connection) is false) return;
        }
        await StopConnectionAsync(connection, CancellationToken.None);
        await Events.OnPrintersChangedAsync();
    }

    private async Task StartConnectionAsync(string id, DateTime createdAt)
    {
        var store = new PrinterStateStore();
        var service = new MoonrakerService(
            new DbMoonrakerSettingsProvider(id, scopes), store, new Listener(id, () => Events), options,
            loggers.CreateLogger<MoonrakerService>());
        var connection = new PrinterConnection(id, createdAt, store, service);
        lock (_lock)
        {
            if (!_connections.TryAdd(id, connection))
            {
                service.Dispose();
                return;
            }
        }
        await service.StartAsync(CancellationToken.None);
    }

    private static async Task StopConnectionAsync(PrinterConnection connection, CancellationToken ct)
    {
        await connection.Service.StopAsync(ct);
        connection.Service.Dispose();
    }

    /// <summary>Tags one connection's events with its printer.</summary>
    private sealed class Listener(string printerId, Func<IPrinterEvents> events) : IPrinterStateListener
    {
        public Task OnStatusChangedAsync(MoonrakerStatus status) => events().OnStatusChangedAsync(printerId, status);

        public Task OnStateChangedAsync(IReadOnlyDictionary<string, JsonNode?> changes) =>
            events().OnStateChangedAsync(printerId, changes);

        public Task OnGcodeResponseAsync(string line) => events().OnGcodeResponseAsync(printerId, line);
    }
}
