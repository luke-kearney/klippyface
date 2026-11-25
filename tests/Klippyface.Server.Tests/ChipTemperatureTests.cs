using System.Text.Json.Nodes;
using Klippyface.Server.Api;
using Klippyface.Server.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Klippyface.Server.Tests;

/// <summary>Nodes report their chip temperature in the heartbeat; the server keeps the latest per live connection.</summary>
public class ChipTemperatureTests : IDisposable
{
    private const string Mac = "AA:AA:AA:AA:AA:01";
    private readonly NodeStatusService _status = new(NullLogger<NodeStatusService>.Instance);

    public void Dispose() => _status.Dispose();

    [Theory]
    [InlineData("""{"type":"heartbeat","chip_temp_c":41.26}""", 41.3)]
    [InlineData("""{"type":"heartbeat","chip_temp_c":38}""", 38.0)]
    [InlineData("""{"type":"heartbeat"}""", null)]
    [InlineData("""{"type":"heartbeat","chip_temp_c":"hot"}""", null)]
    [InlineData("""{"type":"heartbeat","chip_temp_c":null}""", null)]
    [InlineData("""{"type":"heartbeat","chip_temp_c":-273}""", null)]
    [InlineData("""{"type":"heartbeat","chip_temp_c":900}""", null)]
    public void Heartbeat_chip_temperature_is_read_when_believable(string json, double? expected) =>
        Assert.Equal(expected, NodesApi.ReadChipTemperature(JsonNode.Parse(json)!.AsObject()));

    [Fact]
    public void Latest_heartbeat_value_is_kept_and_a_missing_one_clears_it()
    {
        Assert.Null(_status.GetChipTemperature(Mac));

        _status.Register(Mac, new RecordingSocket(), 1);
        Assert.Null(_status.GetChipTemperature(Mac));

        _status.Heartbeat(Mac, 44.5);
        Assert.Equal(44.5, _status.GetChipTemperature(Mac));

        _status.Heartbeat(Mac, null);
        Assert.Null(_status.GetChipTemperature(Mac));
    }

    [Fact]
    public void Value_goes_with_the_connection()
    {
        var socket = new RecordingSocket();
        _status.Register(Mac, socket, 1);
        _status.Heartbeat(Mac, 44.5);

        _status.Unregister(Mac, socket);
        Assert.Null(_status.GetChipTemperature(Mac));
    }
}
