using System.Text.Json.Nodes;
using Klippyface.Server.Data;
using Klippyface.Server.Models;
using Klippyface.Server.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Klippyface.Server.Tests;

/// <summary>Image sprites: their data, and what a node's config says about them.</summary>
public class SpriteImageTests : IAsyncLifetime
{
    private const string Mac = "AA:AA:AA:AA:AA:01";
    private const ushort White = 0xFFFF;
    private const ushort Black = 0x0000;

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private KlippyfaceDbContext _db = null!;

    // 2×2: white, black / white (see-through), black
    private static readonly byte[] Picture = [.. Pixels(White, Black, White, Black), 0b1000_0000, 0b0100_0000];

    public async ValueTask InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new KlippyfaceDbContext(new DbContextOptionsBuilder<KlippyfaceDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();

        _db.Sprites.Add(new Sprite { Id = "photo", Width = 2, Height = 2, Format = SpriteImage.Format, DataBase64 = Convert.ToBase64String(Picture) });
        _db.Sprites.Add(new Sprite { Id = "dot", Width = 1, Height = 1, DataBase64 = "gA==" });

        var frame = new Frame();
        frame.Elements.Add(new FrameElement { SortOrder = 0, Type = "sprite", Value = "photo" });
        frame.Elements.Add(new FrameElement { SortOrder = 1, Type = "sprite", Value = "dot" });
        var set = new Set { GroupId = "idle" };
        set.Frames.Add(frame);
        var group = new Group { Id = "idle", Label = "Idle" };
        group.Sets.Add(set);
        _db.Groups.Add(group);

        var node = new Node { MacAddress = Mac, FriendlyName = "Desk", Status = NodeStatus.Accepted };
        var display = new NodeDisplay { NodeId = node.Id, Label = "main", DriverType = "gc9a01" };
        node.Displays.Add(display);
        node.Assignments.Add(new Assignment { NodeId = node.Id, DisplayId = display.Id, DefaultGroup = "idle" });
        _db.Nodes.Add(node);
        await _db.SaveChangesAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task A_node_is_told_where_an_image_is_not_sent_it()
    {
        var photo = await SpriteAsync("photo", ConfigExportService.ImageContract);

        Assert.Equal("rgb565", photo["format"]!.GetValue<string>());
        Assert.Equal(Picture.Length, photo["bytes"]!.GetValue<int>());
        Assert.Equal(SpriteImage.Version(Picture), photo["version"]!.GetValue<uint>());
        Assert.False(photo.ContainsKey("data"));
    }

    [Fact]
    public async Task Older_firmware_gets_the_image_as_a_one_bit_sprite()
    {
        var photo = await SpriteAsync("photo", ConfigExportService.BarContract);

        Assert.False(photo.ContainsKey("format"));
        // Top-left is white and drawn; bottom-left is white but see-through; the blacks stay off
        Assert.Equal([0b1000_0000, 0b0000_0000], Convert.FromBase64String(photo["data"]!.GetValue<string>()));
    }

    [Fact]
    public async Task One_bit_sprites_are_sent_as_before()
    {
        var dot = await SpriteAsync("dot", ConfigExportService.ImageContract);

        Assert.Equal("gA==", dot["data"]!.GetValue<string>());
        Assert.False(dot.ContainsKey("format"));
    }

    [Fact]
    public async Task A_sprite_given_a_size_is_sent_with_it()
    {
        var element = await _db.FrameElements.FirstAsync(e => e.Value == "photo", TestContext.Current.CancellationToken);
        element.Width = 50;
        element.Height = 40;
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var config = await new ConfigExportService(_db).ExportNodeConfigAsync(Mac);
        var elements = JsonNode.Parse(config!.ToJsonString())!["library"]!["groups"]!["idle"]!["sets"]![0]!["frames"]![0]!["elements"]!.AsArray();

        var photo = elements.Single(e => e!["value"]!.GetValue<string>() == "photo")!.AsObject();
        Assert.Equal(50, photo["w"]!.GetValue<int>());
        Assert.Equal(40, photo["h"]!.GetValue<int>());
        // Left at its own size: nothing sent
        Assert.False(elements.Single(e => e!["value"]!.GetValue<string>() == "dot")!.AsObject().ContainsKey("w"));
    }

    [Fact]
    public void The_version_follows_the_pixels()
    {
        var changed = (byte[])Picture.Clone();
        changed[0] ^= 1;

        Assert.Equal(SpriteImage.Version(Picture), SpriteImage.Version(Picture));
        Assert.NotEqual(SpriteImage.Version(Picture), SpriteImage.Version(changed));
        Assert.NotEqual(0u, SpriteImage.Version([]));
    }

    [Theory]
    [InlineData(2, 2, 8, true)]     // pixels only
    [InlineData(2, 2, 10, true)]    // pixels and a mask
    [InlineData(2, 2, 9, false)]
    [InlineData(2, 3, 8, false)]
    [InlineData(0, 2, 0, false)]
    [InlineData(481, 1, 962, false)]
    public void Data_has_to_be_a_whole_image_of_its_size(int width, int height, int bytes, bool valid)
    {
        var sprite = new Sprite { Width = width, Height = height, Format = SpriteImage.Format, DataBase64 = Convert.ToBase64String(new byte[bytes]) };

        Assert.Equal(valid, SpriteImage.Decode(sprite) is not null);
    }

    [Fact]
    public void Mid_grey_dithers_to_a_pattern()
    {
        // 50% grey lights half of each 4×4 block
        var grey = Pixels([.. Enumerable.Repeat((ushort)0x8410, 16)]);

        var bits = SpriteImage.ToOneBit(grey, 4, 4);

        Assert.Equal(8, bits.Sum(b => System.Numerics.BitOperations.PopCount(b)));
    }

    private async Task<JsonObject> SpriteAsync(string id, int contract)
    {
        var config = await new ConfigExportService(_db).ExportNodeConfigAsync(Mac, contract);
        return JsonNode.Parse(config!.ToJsonString())!["library"]!["sprites"]![id]!.AsObject();
    }

    private static byte[] Pixels(params ushort[] values) =>
        [.. values.SelectMany(v => new[] { (byte)(v & 0xFF), (byte)(v >> 8) })];
}
