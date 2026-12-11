using Microsoft.EntityFrameworkCore;
using Klippyface.Server.Data;
using Klippyface.Server.Models;

namespace Klippyface.Server.Services.Moonraker;

/// <summary>Reads one printer's saved settings; a printer that's gone reads as not configured.</summary>
public sealed class DbMoonrakerSettingsProvider(string printerId, IServiceScopeFactory scopes) : IMoonrakerSettingsProvider
{
    public async Task<Printer> GetAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KlippyfaceDbContext>();
        return await db.Printers.AsNoTracking().FirstOrDefaultAsync(p => p.Id == printerId, ct)
               ?? new Printer { Id = printerId };
    }
}
