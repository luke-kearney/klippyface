using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Klippyface.Server.Data;
using Klippyface.Server.Models;
using Klippyface.Server.Services.Moonraker;

namespace Klippyface.Server.Api;

public static class PrintersApi
{
    /// <param name="ApiKey">null keeps the saved key, "" clears it.</param>
    public record PrinterInput(string Name, string Host, int Port, bool UseTls, string? ApiKey);

    public static WebApplication MapPrintersApi(this WebApplication app)
    {
        var printers = app.MapGroup("/api/printers");

        printers.MapGet("/", async (KlippyfaceDbContext db, PrinterManager manager) =>
        {
            var list = await db.Printers.AsNoTracking().ToListAsync();
            var nodeCounts = await db.Nodes
                .Where(n => n.Status == NodeStatus.Accepted && n.PrinterId != null)
                .GroupBy(n => n.PrinterId!)
                .Select(g => new { Id = g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Id, g => g.Count);
            var defaultId = manager.DefaultId;
            return list
                .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id, StringComparer.Ordinal)
                .Select(p => Describe(p, manager, defaultId, nodeCounts.GetValueOrDefault(p.Id)));
        });

        printers.MapPost("/", async (KlippyfaceDbContext db, PrinterManager manager, PrinterInput input) =>
        {
            if (Validate(input) is { } error) return Results.BadRequest(error);

            var printer = new Printer { CreatedAt = DateTime.UtcNow };
            Apply(printer, input);
            db.Printers.Add(printer);
            await db.SaveChangesAsync();

            await manager.AddAsync(printer);
            return Results.Created($"/api/printers/{printer.Id}", Describe(printer, manager, manager.DefaultId, 0));
        });

        printers.MapPut("/{id}", async (KlippyfaceDbContext db, PrinterManager manager, string id, PrinterInput input) =>
        {
            if (Validate(input) is { } error) return Results.BadRequest(error);

            var printer = await db.Printers.FindAsync(id);
            if (printer is null) return Results.NotFound();
            Apply(printer, input);
            await db.SaveChangesAsync();

            manager.Reconnect(id);
            var nodes = await db.Nodes.CountAsync(n => n.Status == NodeStatus.Accepted && n.PrinterId == id);
            return Results.Ok(Describe(printer, manager, manager.DefaultId, nodes));
        });

        // Nodes that picked it follow the default printer from then on
        printers.MapDelete("/{id}", async (KlippyfaceDbContext db, PrinterManager manager, string id) =>
        {
            if (await db.Printers.Where(p => p.Id == id).ExecuteDeleteAsync() == 0) return Results.NotFound();
            await manager.RemoveAsync(id);
            return Results.NoContent();
        });

        // Every value the server currently has for this printer, flattened to data keys
        printers.MapGet("/{id}/state", (PrinterManager manager, string id) =>
            manager.Get(id) is { } connection
                ? Results.Ok(new JsonObject(connection.Store.All()
                    .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => KeyValuePair.Create(kv.Key, kv.Value))))
                : Results.NotFound());

        // What the editor offers for data values: faces are shared, so every printer's keys
        printers.MapGet("/data-keys", (PrinterManager manager) =>
            Results.Ok(DataKeyCatalog.Merge(manager.All.Select(c =>
                DataKeyCatalog.Build(c.Service.Status.Objects, c.Store.All(), c.Service.SpoolmanAvailable)))));

        return app;
    }

    private static string? Validate(PrinterInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name))
            return "Name is required";
        var host = input.Host.Trim();
        if (host.Contains("://") || host.Contains('/'))
            return "Host is a name or IP address, without ws:// or a path";
        if (input.Port is < 1 or > 65535)
            return "Port must be 1–65535";
        return null;
    }

    private static void Apply(Printer printer, PrinterInput input)
    {
        printer.Name = input.Name.Trim();
        printer.Host = input.Host.Trim();
        printer.Port = input.Port;
        printer.UseTls = input.UseTls;
        if (input.ApiKey is not null) printer.ApiKey = input.ApiKey.Trim();
        printer.UpdatedAt = DateTime.UtcNow;
    }

    private static object Describe(Printer printer, PrinterManager manager, string? defaultId, int nodes)
    {
        var status = manager.Get(printer.Id)?.Service.Status ?? new MoonrakerStatus(MoonrakerState.NotConfigured, null, []);
        return new
        {
            printer.Id,
            printer.Name,
            printer.Host,
            printer.Port,
            printer.UseTls,
            HasApiKey = printer.ApiKey.Length > 0,
            IsDefault = printer.Id == defaultId,
            // Nodes that picked this printer; nodes following the default aren't counted
            Nodes = nodes,
            Status = new
            {
                State = status.State.ToString(),
                status.Detail,
                status.Connected,
                status.Objects,
            },
        };
    }
}
