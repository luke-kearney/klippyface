using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Klippyface.Server.Data;
using Klippyface.Server.Models;
using Klippyface.Server.Services.Moonraker;
using Klippyface.Server.Tests.FakeMoonraker;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Klippyface.Server.Tests.Moonraker;

/// <summary>A connection per saved printer, each with its own state, against two fake Moonrakers.</summary>
public class PrinterManagerTests : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly RecordingEvents _events = new();
    private FakeMoonrakerHost _single = null!;
    private FakeMoonrakerHost _quad = null!;
    private ServiceProvider _services = null!;
    private PrinterManager _manager = null!;
    private Printer _first = null!;
    private Printer _second = null!;

    public async ValueTask InitializeAsync()
    {
        _single = await FakeMoonrakerHost.StartAsync("single");
        _quad = await FakeMoonrakerHost.StartAsync("quad");

        await _connection.OpenAsync();
        _services = new ServiceCollection()
            .AddDbContext<KlippyfaceDbContext>(o => o.UseSqlite(_connection))
            .AddSingleton<IPrinterEvents>(_events)
            .BuildServiceProvider();

        _first = new Printer { Name = "Single", Host = _single.WebSocketUrl.Host, Port = _single.WebSocketUrl.Port,
                               CreatedAt = DateTime.UtcNow.AddMinutes(-1) };
        _second = new Printer { Name = "Quad", Host = _quad.WebSocketUrl.Host, Port = _quad.WebSocketUrl.Port };
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KlippyfaceDbContext>();
            await db.Database.EnsureCreatedAsync();
            db.Printers.AddRange(_second, _first);
            await db.SaveChangesAsync();
        }

        _manager = new PrinterManager(_services.GetRequiredService<IServiceScopeFactory>(), _services,
            new MoonrakerServiceOptions { RetryDelays = [TimeSpan.FromMilliseconds(100)] }, NullLoggerFactory.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        await _manager.StopAsync(CancellationToken.None);
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
        await _single.DisposeAsync();
        await _quad.DisposeAsync();
    }

    [Fact]
    public async Task Every_printer_connects_with_its_own_state()
    {
        await _manager.StartAsync(CancellationToken.None);

        await _events.WaitForReadyAsync(_first.Id);
        await _events.WaitForReadyAsync(_second.Id);

        Assert.Equal([_first.Id, _second.Id], _manager.All.Select(c => c.Id));
        Assert.False(_manager.Get(_first.Id)!.Store.Snapshot(["extruder1.temperature"]).ContainsKey("extruder1.temperature"));
        Assert.True(_manager.Get(_second.Id)!.Store.Snapshot(["extruder1.temperature"]).ContainsKey("extruder1.temperature"));
    }

    [Fact]
    public async Task The_oldest_printer_is_the_default()
    {
        await _manager.StartAsync(CancellationToken.None);

        Assert.Equal(_first.Id, _manager.DefaultId);
        Assert.Equal(_first.Id, _manager.Resolve(null));
        Assert.Equal(_second.Id, _manager.Resolve(_second.Id));
        Assert.Equal(_first.Id, _manager.Resolve("gone"));
    }

    [Fact]
    public async Task Removing_a_printer_disconnects_it_and_moves_the_default()
    {
        await _manager.StartAsync(CancellationToken.None);
        await _events.WaitForReadyAsync(_first.Id);

        await _manager.RemoveAsync(_first.Id);

        Assert.Null(_manager.Get(_first.Id));
        Assert.Equal(_second.Id, _manager.DefaultId);
        Assert.Equal(1, _events.PrintersChanged);
    }

    [Fact]
    public async Task An_added_printer_connects()
    {
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KlippyfaceDbContext>();
            db.Printers.Remove(await db.Printers.FirstAsync(p => p.Id == _second.Id));
            await db.SaveChangesAsync();
        }
        await _manager.StartAsync(CancellationToken.None);
        Assert.Null(_manager.Get(_second.Id));

        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KlippyfaceDbContext>();
            db.Printers.Add(new Printer { Id = _second.Id, Name = "Quad", Host = _second.Host, Port = _second.Port });
            await db.SaveChangesAsync();
        }
        await _manager.AddAsync(_second);

        await _events.WaitForReadyAsync(_second.Id);
        Assert.Equal(1, _events.PrintersChanged);
    }

    /// <summary>What the manager tells the relay, by printer.</summary>
    private sealed class RecordingEvents : IPrinterEvents
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _ready = new();
        private int _printersChanged;

        public int PrintersChanged => _printersChanged;

        public Task OnStatusChangedAsync(string printerId, MoonrakerStatus status)
        {
            if (status.State == MoonrakerState.Ready) Ready(printerId).TrySetResult();
            return Task.CompletedTask;
        }

        public Task OnStateChangedAsync(string printerId, IReadOnlyDictionary<string, JsonNode?> changes) => Task.CompletedTask;
        public Task OnGcodeResponseAsync(string printerId, string line) => Task.CompletedTask;

        public Task OnPrintersChangedAsync()
        {
            Interlocked.Increment(ref _printersChanged);
            return Task.CompletedTask;
        }

        public Task WaitForReadyAsync(string printerId) => Ready(printerId).Task.WaitAsync(Wait);

        private TaskCompletionSource Ready(string printerId) =>
            _ready.GetOrAdd(printerId, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }
}
