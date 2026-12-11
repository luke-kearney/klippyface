using Klippyface.Server.Data;
using Klippyface.Server.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Klippyface.Server.Tests;

/// <summary>Starter groups are filed in a folder per display, so they don't land among the user's own.</summary>
public class StarterPackFolderTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private KlippyfaceDbContext _db = null!;

    public async ValueTask InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new KlippyfaceDbContext(new DbContextOptionsBuilder<KlippyfaceDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Starter_groups_get_a_folder_for_their_display()
    {
        await new StarterPackService(_db).ImportAsync(["round240"]);

        var groups = await _db.Groups.ToListAsync(TestContext.Current.CancellationToken);
        Assert.All(groups.Where(g => g.Profile == ""), g => Assert.Equal("Starter · OLED 128×64", g.Folder));
        Assert.All(groups.Where(g => g.Profile == "round240"), g => Assert.Equal("Starter · Round 240", g.Folder));
        Assert.Contains(groups, g => g.Profile == "round240");
        Assert.DoesNotContain(groups, g => g.Folder == "");
    }
}
