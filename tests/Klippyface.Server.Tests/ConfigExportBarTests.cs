using System.Text.Json.Nodes;
using Klippyface.Server.Data;
using Klippyface.Server.Models;
using Klippyface.Server.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Klippyface.Server.Tests;

/// <summary>Bar elements in a node's config: their shape, and firmware too old to draw them.</summary>
public class ConfigExportBarTests : IAsyncLifetime
{
    private const string Mac = "AA:AA:AA:AA:AA:01";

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
            SortOrder = 1, Type = "bar", Value = "print_stats.progress", X = 120, Y = 120,
            BarConfig = """{"shape":"arc","radius":117,"thickness":6,"start":0,"end":360,"bg":"#222222"}""",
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
    public async Task A_bar_is_sent_with_its_shape()
    {
        var bar = (await ElementsAsync(ConfigExportService.BarContract)).Single(e => e["type"]!.GetValue<string>() == "bar");

        Assert.Equal("print_stats.progress", bar["value"]!.GetValue<string>());
        Assert.Equal("arc", bar["bar"]!["shape"]!.GetValue<string>());
        Assert.Equal(117, bar["bar"]!["radius"]!.GetValue<int>());
        Assert.Equal("#222222", bar["bar"]!["bg"]!.GetValue<string>());
    }

    [Fact]
    public async Task Firmware_that_would_draw_a_bar_as_text_isnt_sent_it()
    {
        var elements = await ElementsAsync(contract: 1);

        Assert.Equal("datavalue", Assert.Single(elements)["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task Other_elements_carry_no_bar()
    {
        var value = (await ElementsAsync(ConfigExportService.BarContract)).Single(e => e["type"]!.GetValue<string>() == "datavalue");

        Assert.False(value.AsObject().ContainsKey("bar"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    public void A_bar_config_that_isnt_an_object_reads_as_empty(string? json)
    {
        Assert.Empty(FrameElement.ParseBarConfig(json));
    }

    private async Task<List<JsonNode>> ElementsAsync(int contract)
    {
        var config = await new ConfigExportService(_db).ExportNodeConfigAsync(Mac, contract);
        return config!.ToJsonString() is { } json
            ? Elements(JsonNode.Parse(json)!).ToList()
            : [];
    }

    /// <summary>Every element in the config, wherever its groups sit.</summary>
    private static IEnumerable<JsonNode> Elements(JsonNode node) => node switch
    {
        JsonObject o when o.ContainsKey("elements") => o["elements"]!.AsArray().Select(e => e!),
        JsonObject o => o.Select(p => p.Value).OfType<JsonNode>().SelectMany(Elements),
        JsonArray a => a.OfType<JsonNode>().SelectMany(Elements),
        _ => [],
    };
}
