using System.Text.Json.Nodes;
using Klippyface.Server.Data;
using Klippyface.Server.Models;
using Klippyface.Server.Services;
using Klippyface.Server.Services.Moonraker;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Klippyface.Server.Tests;

/// <summary>Time formats on data values in a node's config, and firmware too old for the time keys.</summary>
public class ConfigExportTimeTests : IAsyncLifetime
{
    private const string Mac = "AA:AA:AA:AA:AA:02";

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private KlippyfaceDbContext _db = null!;

    public async ValueTask InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new KlippyfaceDbContext(new DbContextOptionsBuilder<KlippyfaceDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();

        var frame = new Frame();
        frame.Elements.Add(new FrameElement { SortOrder = 0, Type = "datavalue", Value = "print_stats.progress" });
        frame.Elements.Add(new FrameElement
        {
            SortOrder = 1, Type = "datavalue", Value = PrinterStateStore.RemainingSlicerKey, Format = "duration_long",
        });
        frame.Elements.Add(new FrameElement { SortOrder = 2, Type = "datavalue", Value = PrinterStateStore.FinishKey });
        frame.Elements.Add(new FrameElement
        {
            SortOrder = 3, Type = "datavalue", Value = "print_stats.print_duration", Format = "duration_clock",
        });
        var set = new Set { GroupId = "printing" };
        set.Frames.Add(frame);
        var group = new Group { Id = "printing", Label = "Printing" };
        group.Sets.Add(set);
        _db.Groups.Add(group);

        var node = new Node { MacAddress = Mac, FriendlyName = "Desk", Status = NodeStatus.Accepted };
        var display = new NodeDisplay { NodeId = node.Id, Label = "main", DriverType = "gc9a01" };
        node.Displays.Add(display);
        node.Assignments.Add(new Assignment { NodeId = node.Id, DisplayId = display.Id, DefaultGroup = "printing" });
        _db.Nodes.Add(node);
        await _db.SaveChangesAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task A_format_is_sent_when_set()
    {
        var elements = await ElementsAsync(ConfigExportService.TimeContract);

        Assert.Equal(4, elements.Count);
        Assert.Equal("duration_long", Find(elements, PrinterStateStore.RemainingSlicerKey)["format"]!.GetValue<string>());
        Assert.False(Find(elements, PrinterStateStore.FinishKey).AsObject().ContainsKey("format"));
    }

    [Fact]
    public async Task Firmware_that_would_show_a_bare_number_of_seconds_isnt_sent_the_time_keys()
    {
        var elements = await ElementsAsync(ConfigExportService.ImageContract);

        // Elapsed time was always there as a number; only the new keys go
        Assert.Equal(["print_stats.progress", "print_stats.print_duration"],
            elements.Select(e => e["value"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData("duration_short", "duration_short")]
    [InlineData("time_12h", "time_12h")]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("hours", "")]
    public void Only_known_formats_are_kept(string? format, string kept)
    {
        Assert.Equal(kept, FrameElement.CleanFormat(format));
    }

    private static JsonNode Find(List<JsonNode> elements, string key) =>
        elements.Single(e => e["value"]!.GetValue<string>() == key);

    private async Task<List<JsonNode>> ElementsAsync(int contract)
    {
        var config = await new ConfigExportService(_db).ExportNodeConfigAsync(Mac, contract);
        return Elements(JsonNode.Parse(config!.ToJsonString())!).ToList();
    }

    private static IEnumerable<JsonNode> Elements(JsonNode node) => node switch
    {
        JsonObject o when o.ContainsKey("elements") => o["elements"]!.AsArray().Select(e => e!),
        JsonObject o => o.Select(p => p.Value).OfType<JsonNode>().SelectMany(Elements),
        JsonArray a => a.OfType<JsonNode>().SelectMany(Elements),
        _ => [],
    };
}
