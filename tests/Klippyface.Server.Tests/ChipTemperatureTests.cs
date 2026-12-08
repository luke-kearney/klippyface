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
    [InlineData("""{"type":"heartbeat","chip_temp_c":41.26}""", true, 41.3)]
    [InlineData("""{"type":"heartbeat","chip_temp_c":38}""", true, 38.0)]
    [InlineData("""{"type":"heartbeat","chip_temp_c":null}""", false, null)]
    [InlineData("""{"type":"heartbeat"}""", null, null)]
    [InlineData("""{"type":"heartbeat","chip_temp_c":"hot"}""", null, null)]
    [InlineData("""{"type":"heartbeat","chip_temp_c":-273}""", null, null)]
    [InlineData("""{"type":"heartbeat","chip_temp_c":900}""", null, null)]
    public void Heartbeat_chip_temperature_is_read_when_believable(string json, bool? supported, double? celsius) =>
        Assert.Equal(new ChipReading(supported, celsius), NodesApi.ReadChipTemperature(JsonNode.Parse(json)!.AsObject()));

    [Fact]
    public void Latest_heartbeat_value_is_kept_and_a_missing_one_clears_it()
    {
        Assert.Equal(ChipReading.Unknown, _status.GetChipReading(Mac));

        _status.Register(Mac, new RecordingSocket(), 1);
        Assert.Equal(ChipReading.Unknown, _status.GetChipReading(Mac));

        _status.Heartbeat(Mac, new ChipReading(true, 44.5));
        Assert.Equal(44.5, _status.GetChipReading(Mac).Celsius);

        _status.Heartbeat(Mac);
        Assert.Equal(ChipReading.Unknown, _status.GetChipReading(Mac));

        _status.Heartbeat(Mac, ChipReading.NotSupported);
        Assert.False(_status.GetChipReading(Mac).Supported);
    }

    [Fact]
    public void Value_goes_with_the_connection()
    {
        var socket = new RecordingSocket();
        _status.Register(Mac, socket, 1);
        _status.Heartbeat(Mac, new ChipReading(true, 44.5));

        _status.Unregister(Mac, socket);
        Assert.Equal(ChipReading.Unknown, _status.GetChipReading(Mac));
    }
}
