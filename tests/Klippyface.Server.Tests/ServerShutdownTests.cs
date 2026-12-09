using Klippyface.Server.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Klippyface.Server.Tests;

/// <summary>A deliberate server stop tells every node, so their screens go off instead of reporting a lost server.</summary>
public class ServerShutdownTests : IDisposable
{
    private readonly NodeStatusService _status = new(NullLogger<NodeStatusService>.Instance);

    public void Dispose() => _status.Dispose();

    [Fact]
    public async Task Every_connected_node_is_told_and_then_closed()
    {
        var accepted = new RecordingSocket();
        var pending = new RecordingSocket();
        _status.Register("AA:AA:AA:AA:AA:01", accepted, 1);
        _status.Register("AA:AA:AA:AA:AA:02", pending, 0, pending: true);

        await _status.NotifyShutdownAsync();

        foreach (var socket in new[] { accepted, pending })
        {
            Assert.Equal("server_shutdown", Assert.Single(socket.Messages)["type"]!.GetValue<string>());
            Assert.Equal("Server shutting down", socket.ClosedWith);
        }
        Assert.False(_status.IsOnline("AA:AA:AA:AA:AA:01"));
    }

    [Fact]
    public async Task No_nodes_connected_is_fine() => await _status.NotifyShutdownAsync();
}
