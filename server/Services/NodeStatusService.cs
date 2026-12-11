using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Klippyface.Server.Services;

public class NodeStatusService : IDisposable
{
    private readonly ConcurrentDictionary<string, NodeConnection> _connections = new();
    private readonly ConcurrentDictionary<string, RefreshState> _refreshes = new();
    private readonly ILogger<NodeStatusService> _logger;
    private readonly Timer _cleanupTimer;
    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromSeconds(30);

    // Each refresh_config makes the node download and apply its whole config, so
    // requests closer together than this collapse into one trailing send.
    private static readonly TimeSpan MinRefreshInterval = TimeSpan.FromSeconds(5);

    public NodeStatusService(ILogger<NodeStatusService> logger)
    {
        _logger = logger;
        _cleanupTimer = new Timer(_ => CleanupStaleConnections(), null, CleanupInterval, CleanupInterval);
    }

    /// <param name="pending">A node waiting to be accepted: online, but left out of <see cref="GetConnectedNodeIds"/>.</param>
    public void Register(string nodeId, WebSocket ws, uint configVersion, bool pending = false)
    {
        var conn = new NodeConnection(nodeId, ws, new SemaphoreSlim(1, 1), configVersion, DateTime.UtcNow, DateTime.UtcNow, pending);
        _connections[nodeId] = conn;
    }

    /// <summary>Lets an accepted node's connection receive printer state and commands.</summary>
    public void Accept(string nodeId)
    {
        if (_connections.TryGetValue(nodeId, out var conn))
            _connections[nodeId] = conn with { Pending = false };
    }

    /// <summary>
    /// Drops the node's connection and asks it to close, e.g. when its record is
    /// deleted. The node reconnects on its own.
    /// </summary>
    public async Task DisconnectAsync(string nodeId, string reason)
    {
        if (!_connections.TryRemove(nodeId, out var conn) || conn.Socket.State != WebSocketState.Open) return;

        await conn.SendLock.WaitAsync();
        try
        {
            await conn.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, reason, CancellationToken.None);
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException)
        {
        }
        finally
        {
            conn.SendLock.Release();
        }
    }

    public void UpdateConfigVersion(string nodeId, uint configVersion)
    {
        if (_connections.TryGetValue(nodeId, out var conn))
        {
            conn = conn with { ConfigVersion = configVersion };
            _connections[nodeId] = conn;
        }
    }

    /// <summary>
    /// Removes the node's entry only if it still belongs to <paramref name="ws"/>. A
    /// rebooted node reconnects before the server notices its old socket is dead;
    /// when that old socket finally errors, it must not unregister the new one.
    /// </summary>
    public void Unregister(string nodeId, WebSocket ws)
    {
        if (_connections.TryGetValue(nodeId, out var conn) && ReferenceEquals(conn.Socket, ws))
            _connections.TryRemove(new KeyValuePair<string, NodeConnection>(nodeId, conn));
    }

    /// <param name="chip">The chip temperature the heartbeat carried; <see cref="ChipReading.Unknown"/> if none.</param>
    /// <param name="memory">The free memory it carried; null if none.</param>
    /// <param name="configError">Why its last config couldn't be loaded; null when it loaded.</param>
    public bool Heartbeat(string nodeId, ChipReading? chip = null, NodeMemory? memory = null, string? configError = null)
    {
        if (_connections.TryGetValue(nodeId, out var conn))
        {
            conn = conn with { LastHeartbeat = DateTime.UtcNow, Chip = chip ?? ChipReading.Unknown, Memory = memory, ConfigError = configError };
            _connections[nodeId] = conn;
            return true;
        }
        return false;
    }

    public bool IsOnline(string nodeId)
    {
        return _connections.TryGetValue(nodeId, out var conn)
            && (DateTime.UtcNow - conn.LastHeartbeat) < HeartbeatTimeout;
    }

    /// <summary>
    /// The chip temperature from the node's last heartbeat; <see cref="ChipReading.Unknown"/>
    /// while it's offline or before its first heartbeat.
    /// </summary>
    /// <summary>
    /// Why the node couldn't load its last config ("parse: InvalidInput", "too large: 134000 bytes"),
    /// from its last heartbeat; null when it loaded, or while the node is offline.
    /// </summary>
    public string? GetConfigError(string nodeId) =>
        IsOnline(nodeId) && _connections.TryGetValue(nodeId, out var conn) ? conn.ConfigError : null;

    /// <summary>The free memory from the node's last heartbeat; null while it's offline or its firmware doesn't say.</summary>
    public NodeMemory? GetMemory(string nodeId) =>
        IsOnline(nodeId) && _connections.TryGetValue(nodeId, out var conn) ? conn.Memory : null;

    public ChipReading GetChipReading(string nodeId) =>
        IsOnline(nodeId) && _connections.TryGetValue(nodeId, out var conn) ? conn.Chip : ChipReading.Unknown;

    /// <summary>Connected nodes that have been accepted; pending ones get no printer state or commands.</summary>
    public IEnumerable<string> GetConnectedNodeIds()
    {
        return _connections.Where(c => !c.Value.Pending).Select(c => c.Key);
    }

    public bool TryGetSocket(string nodeId, out WebSocket? ws)
    {
        if (_connections.TryGetValue(nodeId, out var conn))
        {
            ws = conn.Socket;
            return true;
        }
        ws = null;
        return false;
    }

    public async Task SendToNodeAsync(string nodeId, JsonObject message)
    {
        if (!_connections.TryGetValue(nodeId, out var conn) || conn.Socket.State != WebSocketState.Open)
        {
            _logger.LogDebug("Not sending {Type} to {Node}: {State}", message["type"], nodeId,
                conn is null ? "not connected" : conn.Socket.State);
            return;
        }

        // WebSocket allows only one outstanding SendAsync; saves and the hello reply can overlap.
        await conn.SendLock.WaitAsync();
        try
        {
            await SendToSocketAsync(conn.Socket, message);
            _logger.LogDebug("Sent {Type} to {Node}", message["type"], nodeId);
        }
        finally
        {
            conn.SendLock.Release();
        }
    }

    /// <summary>
    /// Tells every connected node the server is stopping on purpose, then closes its
    /// socket. Nodes turn their screens off instead of reporting a lost server.
    /// Never throws: a node that misses this just sees the connection drop.
    /// </summary>
    public async Task NotifyShutdownAsync()
    {
        var nodes = _connections.Keys.ToList();
        await Task.WhenAll(nodes.Select(async nodeId =>
        {
            try
            {
                await SendToNodeAsync(nodeId, new JsonObject { ["type"] = "server_shutdown" });
                await DisconnectAsync(nodeId, "Server shutting down");
            }
            catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException)
            {
                _logger.LogDebug(ex, "server_shutdown to {Node} failed", nodeId);
            }
        }));
        if (nodes.Count > 0)
            _logger.LogInformation("Told {Count} node(s) the server is shutting down", nodes.Count);
    }

    /// <summary>
    /// Asks the node to re-fetch its config, at most once per <see cref="MinRefreshInterval"/>.
    /// Never throws and never blocks the caller on the socket; the config version must
    /// already be saved, so a node that misses this still catches up on its next hello.
    /// </summary>
    public void RequestRefresh(string nodeId)
    {
        var state = _refreshes.GetOrAdd(nodeId, _ => new RefreshState());
        TimeSpan delay;
        lock (state)
        {
            if (state.Scheduled)
            {
                _logger.LogDebug("Refresh for {Node} already scheduled", nodeId);
                return;
            }
            state.Scheduled = true;
            var since = DateTime.UtcNow - state.LastSent;
            delay = since >= MinRefreshInterval ? TimeSpan.Zero : MinRefreshInterval - since;
        }

        _ = Task.Run(async () =>
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay);
            lock (state)
            {
                state.Scheduled = false;
                state.LastSent = DateTime.UtcNow;
            }
            try
            {
                await SendToNodeAsync(nodeId, new JsonObject { ["type"] = "refresh_config" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "refresh_config to {Node} failed", nodeId);
            }
        });
    }

    private void CleanupStaleConnections()
    {
        var cutoff = DateTime.UtcNow - HeartbeatTimeout;
        foreach (var kvp in _connections)
        {
            if (kvp.Value.LastHeartbeat < cutoff)
            {
                _connections.TryRemove(kvp.Key, out _);
            }
        }
    }

    private static async Task SendToSocketAsync(WebSocket ws, JsonObject message)
    {
        if (ws.State != WebSocketState.Open) return;
        var json = message.ToJsonString();
        var bytes = Encoding.UTF8.GetBytes(json);
        await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
    }

    public void Dispose()
    {
        _cleanupTimer.Dispose();
    }

    private class RefreshState
    {
        public bool Scheduled;
        public DateTime LastSent = DateTime.MinValue;
    }

    private record NodeConnection(
        string NodeId,
        WebSocket Socket,
        SemaphoreSlim SendLock,
        uint ConfigVersion,
        DateTime ConnectedAt,
        DateTime LastHeartbeat,
        bool Pending
    )
    {
        public ChipReading Chip { get; init; } = ChipReading.Unknown;
        public NodeMemory? Memory { get; init; }
        public string? ConfigError { get; init; }
    }
}

/// <summary>
/// A node's chip temperature. <paramref name="Supported"/> is false when the node says
/// its chip has no usable sensor, null when it hasn't said (older firmware, no
/// heartbeat yet, offline).
/// </summary>
public readonly record struct ChipReading(bool? Supported, double? Celsius)
{
    public static readonly ChipReading Unknown = new(null, null);
    public static readonly ChipReading NotSupported = new(false, null);
}

/// <summary>
/// A node's memory, in bytes, as its heartbeat reports it. The heap is the chip's
/// own RAM. PSRAM is the extra RAM some boards have, where long animations and
/// images live; null on boards without it, and totals are null on older firmware.
/// </summary>
public sealed record NodeMemory(long HeapFree, long? HeapTotal, long? PsramFree, long? PsramTotal);
