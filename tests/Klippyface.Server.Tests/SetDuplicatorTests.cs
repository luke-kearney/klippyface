using Klippyface.Server.Data;
using Klippyface.Server.Models;
using Klippyface.Server.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Klippyface.Server.Tests;

/// <summary>Duplicating a set: everything in it is copied, next to the original, under a new name.</summary>
public class SetDuplicatorTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private KlippyfaceDbContext _db = null!;
    private string _blink = "";

    public async ValueTask InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new KlippyfaceDbContext(new DbContextOptionsBuilder<KlippyfaceDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();

        var group = new Group { Id = "idle", Label = "Idle" };
        var blink = new Set { GroupId = "idle", Label = "Blink", Description = "Eyes shut", SortOrder = 0, LoopCount = 3, FrameTime = 400 };
        var open = new Frame { SortOrder = 0, DurationMs = 900, BgColor = "#101010" };
        open.Elements.Add(new FrameElement { SortOrder = 0, Type = "sprite", Value = "face", X = 4, Y = 5, Size = 2, Width = 60, Height = 30, Color = "#00FF00", ColorKey = "spool.color" });
        open.Elements.Add(new FrameElement { SortOrder = 1, Type = "bar", Value = "print_stats.progress", BarConfig = """{"shape":"arc","radius":50}""" });
        blink.Frames.Add(open);
        blink.Frames.Add(new Frame { SortOrder = 1, DurationMs = 100 });
        group.Sets.Add(blink);
        group.Sets.Add(new Set { GroupId = "idle", Label = "Yawn", SortOrder = 1 });
        _db.Groups.Add(group);
        await _db.SaveChangesAsync();
        _blink = blink.Id;
        _db.ChangeTracker.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task The_copy_has_every_frame_and_element()
    {
        var copy = await SetDuplicator.DuplicateAsync(_db, _blink);
        _db.ChangeTracker.Clear();

        var saved = await _db.Sets
            .Include(s => s.Frames.OrderBy(f => f.SortOrder))
            .ThenInclude(f => f.Elements.OrderBy(e => e.SortOrder))
            .SingleAsync(s => s.Id == copy!.Id, TestContext.Current.CancellationToken);
        Assert.NotEqual(_blink, saved.Id);
        Assert.Equal(("Eyes shut", 3, 400), (saved.Description, saved.LoopCount, saved.FrameTime));
        Assert.Equal([900, 100], saved.Frames.Select(f => f.DurationMs));
        Assert.Equal("#101010", saved.Frames.First().BgColor);

        var face = saved.Frames.First().Elements.First();
        Assert.Equal(("sprite", "face", 4, 5, 2, 60, 30, "#00FF00", "spool.color"),
            (face.Type, face.Value, face.X, face.Y, face.Size, face.Width, face.Height, face.Color, face.ColorKey));
        Assert.Contains("\"radius\":50", saved.Frames.First().Elements.Last().BarConfig);
    }

    [Fact]
    public async Task The_original_is_left_alone()
    {
        await SetDuplicator.DuplicateAsync(_db, _blink);
        _db.ChangeTracker.Clear();

        var original = await _db.Sets.Include(s => s.Frames).ThenInclude(f => f.Elements).SingleAsync(s => s.Id == _blink, TestContext.Current.CancellationToken);
        Assert.Equal(2, original.Frames.Count);
        Assert.Equal(2, original.Frames.Sum(f => f.Elements.Count));
    }

    [Fact]
    public async Task The_copy_sits_straight_after_the_original()
    {
        await SetDuplicator.DuplicateAsync(_db, _blink);
        _db.ChangeTracker.Clear();

        var labels = await _db.Sets.OrderBy(s => s.SortOrder).Select(s => s.Label).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["Blink", "Blink copy", "Yawn"], labels);
    }

    [Fact]
    public async Task A_missing_set_copies_nothing()
    {
        Assert.Null(await SetDuplicator.DuplicateAsync(_db, "nope"));
        Assert.Equal(2, await _db.Sets.CountAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("Blink", new string[0], "Blink copy")]
    [InlineData("Blink", new[] { "Blink copy" }, "Blink copy 2")]
    [InlineData("Blink copy", new[] { "Blink copy" }, "Blink copy 2")]
    [InlineData("Blink copy 2", new[] { "Blink copy", "Blink copy 2" }, "Blink copy 3")]
    [InlineData("", new string[0], "Untitled set copy")]
    [InlineData("Photocopy room", new string[0], "Photocopy room copy")]
    public void Copies_are_numbered_not_stacked(string label, string[] taken, string expected)
    {
        Assert.Equal(expected, SetDuplicator.CopyLabel(label, taken));
    }
}
