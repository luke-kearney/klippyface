using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Klippyface.Server.Data;
using Klippyface.Server.Models;
using Klippyface.Server.Services;
using Klippyface.Server.Services.Updates;
using Klippyface.Server.Services.Moonraker;

namespace Klippyface.Server.Api;

public static class NodesApi
{
    public static WebApplication MapNodesApi(this WebApplication app)
    {
        app.MapGet("/api/ws/node/{id}", async (HttpContext ctx, string id, NodeStatusService statusService,
            NodeStateRelay relay, IServiceScopeFactory scopeFactory, ILogger<NodeRegistry> log) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
                return Results.BadRequest("Expected a WebSocket request");
            // Nodes were just told the server is stopping: a quick reconnect would undo that
            if (app.Lifetime.ApplicationStopping.IsCancellationRequested)
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

            var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            await HandleNodeWebSocket(ws, id, statusService, relay, scopeFactory, log);
            return Results.Empty;
        });

        var nodes = app.MapGroup("/api/nodes");

        nodes.MapGet("/", async (KlippyfaceDbContext db, NodeStatusService statusService) =>
        {
            var list = await db.Nodes.OrderBy(n => n.FriendlyName).ToListAsync();
            foreach (var node in list) FillLive(node, statusService);
            return list;
        });

        nodes.MapPost("/", async (KlippyfaceDbContext db, NodeRegistry registry, Node node) =>
        {
            if (NodeRegistry.NormalizeMac(node.MacAddress) is not { } mac)
                return Results.BadRequest("Expected a MAC address like AA:BB:CC:DD:EE:FF");
            node.MacAddress = mac;

            var existing = await db.Nodes.Include(n => n.Displays).FirstOrDefaultAsync(n => n.MacAddress == mac);
            if (existing is { Status: NodeStatus.Pending })
            {
                // Adding a node that's already waiting accepts it
                if (!string.IsNullOrWhiteSpace(node.Description)) existing.Description = node.Description;
                await registry.AcceptAsync(existing, node.FriendlyName, DefaultPresetFor(existing));
                return Results.Ok(existing);
            }
            if (existing is not null)
                return Results.Conflict($"Node with MAC {mac} already exists");

            if (node.PrinterId == "") node.PrinterId = null;
            if (node.PrinterId is not null && !await db.Printers.AnyAsync(p => p.Id == node.PrinterId))
                return Results.BadRequest($"Unknown printer {node.PrinterId}");

            node.Id = Guid.NewGuid().ToString();
            node.Status = NodeStatus.Accepted;
            node.CreatedAt = DateTime.UtcNow;
            node.UpdatedAt = DateTime.UtcNow;
            db.Nodes.Add(node);
            await db.SaveChangesAsync();
            return Results.Created($"/api/nodes/{node.Id}", node);
        });

        nodes.MapGet("/{id}", async (KlippyfaceDbContext db, NodeStatusService statusService, ConfigExportService export,
            IOptions<JsonOptions> json, string id) =>
        {
            var node = await db.Nodes
                .Include(n => n.Displays.OrderBy(d => d.SortOrder))
                .Include(n => n.Assignments)
                .FirstOrDefaultAsync(n => n.Id == id);
            if (node is null) return Results.NotFound();
            FillLive(node, statusService);

            // How big the config it is sent comes to, and whether its board can take that
            if (await export.ExportNodeConfigAsync(node.MacAddress) is { } config)
            {
                node.ConfigBytes = JsonSerializer.SerializeToUtf8Bytes(config, json.Value.SerializerOptions).Length;
                node.ConfigWarning = ConfigSizeCheck.Check(node.ConfigBytes.Value, node.Board, node.Memory);
                node.ConfigLimitBytes = ConfigSizeCheck.Limit(node.Board, node.Memory);
            }
            return Results.Ok(node);
        });

        nodes.MapPut("/{id}", async (KlippyfaceDbContext db, string id, NodeUpdate input, NodePublisher publisher,
            NodeStateRelay relay) =>
        {
            var node = await db.Nodes.FindAsync(id);
            if (node is null) return Results.NotFound();
            var printerId = input.PrinterId == "" ? null : input.PrinterId ?? node.PrinterId;
            if (printerId is not null && printerId != node.PrinterId && !await db.Printers.AnyAsync(p => p.Id == printerId))
                return Results.BadRequest($"Unknown printer {printerId}");
            if (input.SleepAfterSeconds is < 0 or > NodeUpdate.MaxSleepAfterSeconds)
                return Results.BadRequest($"sleep_after_seconds must be 0 (never) to {NodeUpdate.MaxSleepAfterSeconds}");
            if (input.Brightness is < 0 or > 100)
                return Results.BadRequest("brightness must be 0 to 100");
            if (input.SleepMode is { } mode && !SleepModes.IsValid(mode))
                return Results.BadRequest("sleep_mode must be \"off\" or \"dim\"");
            if (input.SleepBrightness is < 1 or > 100)
                return Results.BadRequest("sleep_brightness must be 1 to 100");

            node.FriendlyName = input.FriendlyName;
            node.Description = input.Description;
            node.UpdatedAt = DateTime.UtcNow;
            var sleepChanged = input.SleepAfterSeconds is { } sleep && sleep != node.SleepAfterSeconds;
            if (sleepChanged) node.SleepAfterSeconds = input.SleepAfterSeconds!.Value;
            var brightnessChanged = input.Brightness is { } brightness && brightness != node.Brightness;
            if (brightnessChanged) node.Brightness = input.Brightness!.Value;
            var sleepStyleChanged = (input.SleepMode is { } m && m != node.SleepMode)
                || (input.SleepBrightness is { } sb && sb != node.SleepBrightness);
            node.SleepMode = input.SleepMode ?? node.SleepMode;
            node.SleepBrightness = input.SleepBrightness ?? node.SleepBrightness;
            var printerChanged = printerId != node.PrinterId;
            node.PrinterId = printerId;
            await db.SaveChangesAsync();
            // The printer isn't part of the config: the node just gets the other printer's state
            if (printerChanged) await relay.ResyncAsync(node.MacAddress);
            // Sleep and brightness settings are part of the node's config; names aren't
            if (sleepChanged || brightnessChanged || sleepStyleChanged) await publisher.RefreshNodeAsync(id);
            return Results.Ok(node);
        });

        nodes.MapPost("/{id}/accept", async (KlippyfaceDbContext db, NodeRegistry registry, string id, NodeAccept input) =>
        {
            var node = await db.Nodes.Include(n => n.Displays).FirstOrDefaultAsync(n => n.Id == id);
            if (node is null) return Results.NotFound();
            if (node.Status != NodeStatus.Pending) return Results.Conflict("Node is already accepted");

            BoardPreset? preset;
            if (input.PresetId is null) preset = DefaultPresetFor(node);
            else if (input.PresetId == "") preset = null;
            else if (BoardPresets.Find(input.PresetId) is { } p) preset = p;
            else return Results.BadRequest($"Unknown board preset {input.PresetId}");

            if (!string.IsNullOrEmpty(input.PrinterId))
            {
                if (!await db.Printers.AnyAsync(p => p.Id == input.PrinterId))
                    return Results.BadRequest($"Unknown printer {input.PrinterId}");
                // Accepting sends refresh_config; the node's next hello picks up the printer
                node.PrinterId = input.PrinterId;
            }

            await registry.AcceptAsync(node, input.FriendlyName, preset);
            return Results.Ok(node);
        });

        // Rejecting a pending node is deleting it; one still powered on comes back as pending
        nodes.MapDelete("/{id}", async (KlippyfaceDbContext db, NodeRegistry registry, string id) =>
        {
            var node = await db.Nodes.FindAsync(id);
            if (node is null) return Results.NotFound();

            await registry.RemoveAsync(node);
            return Results.NoContent();
        });

        nodes.MapDelete("/pending", async (NodeRegistry registry) =>
            Results.Ok(new { Removed = await registry.ClearPendingAsync() }));

        var displays = nodes.MapGroup("/{nodeId}/displays");

        displays.MapGet("/", async (KlippyfaceDbContext db, string nodeId) =>
        {
            var node = await db.Nodes.FindAsync(nodeId);
            if (node is null) return Results.NotFound("Node not found");

            var result = await db.NodeDisplays
                .Where(d => d.NodeId == nodeId)
                .OrderBy(d => d.SortOrder)
                .ToListAsync();
            return Results.Ok(result);
        });

        displays.MapPost("/", async (KlippyfaceDbContext db, string nodeId, NodeDisplay display, NodePublisher publisher, NodeRegistry registry) =>
        {
            var node = await db.Nodes.FindAsync(nodeId);
            if (node is null) return Results.NotFound("Node not found");

            display.NodeId = nodeId;
            display.Brightness = Math.Clamp(display.Brightness, 0, 100);
            await registry.AddDisplayAsync(display);
            await db.SaveChangesAsync();
            await publisher.RefreshNodeAsync(nodeId);
            return Results.Created($"/api/nodes/{nodeId}/displays/{display.Id}", display);
        });

        // Re-point a display at the starter faces sized for it (importing them if
        // needed). Replaces default group and triggers; keeps the active preset.
        displays.MapPost("/{displayId}/starter-faces", async (KlippyfaceDbContext db, string nodeId, string displayId,
            NodePublisher publisher, StarterPackService starterPack) =>
        {
            var display = await db.NodeDisplays.FirstOrDefaultAsync(d => d.Id == displayId && d.NodeId == nodeId);
            if (display is null) return Results.NotFound();

            var template = await starterPack.DefaultAssignmentAsync(nodeId, display);
            var assignment = await db.Assignments.FirstOrDefaultAsync(a => a.NodeId == nodeId && a.DisplayId == displayId);
            if (assignment is null)
            {
                db.Assignments.Add(template);
                assignment = template;
            }
            else
            {
                assignment.DefaultGroup = template.DefaultGroup;
                assignment.TriggersJson = template.TriggersJson;
            }
            await db.SaveChangesAsync();
            await publisher.RefreshNodeAsync(nodeId);
            return Results.Ok(assignment);
        });

        // Brightness has its own endpoint (below), so saving the display dialog can't reset it
        displays.MapPut("/{displayId}", async (KlippyfaceDbContext db, string nodeId, string displayId, NodeDisplay input, NodePublisher publisher) =>
        {
            var display = await db.NodeDisplays
                .FirstOrDefaultAsync(d => d.Id == displayId && d.NodeId == nodeId);
            if (display is null) return Results.NotFound();

            display.Label = input.Label;
            display.DriverType = input.DriverType;
            display.BusType = input.BusType;
            display.BusConfig = input.BusConfig;
            display.Width = input.Width;
            display.Height = input.Height;
            display.Rotation = input.Rotation;
            display.SortOrder = input.SortOrder;
            await db.SaveChangesAsync();
            await publisher.RefreshNodeAsync(nodeId);
            return Results.Ok(display);
        });

        displays.MapPut("/{displayId}/brightness", async (KlippyfaceDbContext db, string nodeId, string displayId, BrightnessUpdate input, NodePublisher publisher) =>
        {
            if (input.Brightness is < 0 or > 100) return Results.BadRequest("brightness must be 0 to 100");
            var display = await db.NodeDisplays
                .FirstOrDefaultAsync(d => d.Id == displayId && d.NodeId == nodeId);
            if (display is null) return Results.NotFound();

            if (display.Brightness != input.Brightness)
            {
                display.Brightness = input.Brightness;
                await db.SaveChangesAsync();
                await publisher.RefreshNodeAsync(nodeId);
            }
            return Results.Ok(display);
        });

        displays.MapDelete("/{displayId}", async (KlippyfaceDbContext db, string nodeId, string displayId, NodePublisher publisher) =>
        {
            var display = await db.NodeDisplays
                .FirstOrDefaultAsync(d => d.Id == displayId && d.NodeId == nodeId);
            if (display is null) return Results.NotFound();

            db.NodeDisplays.Remove(display);
            await db.SaveChangesAsync();
            await publisher.RefreshNodeAsync(nodeId);
            return Results.NoContent();
        });

        displays.MapPut("/{displayId}/assignment", async (KlippyfaceDbContext db, string nodeId, string displayId, Assignment input, NodePublisher publisher) =>
        {
            var display = await db.NodeDisplays
                .FirstOrDefaultAsync(d => d.Id == displayId && d.NodeId == nodeId);
            if (display is null) return Results.NotFound("Display not found");

            var existing = await db.Assignments
                .FirstOrDefaultAsync(a => a.NodeId == nodeId && a.DisplayId == displayId);

            if (existing is null)
            {
                input.Id = Guid.NewGuid().ToString();
                input.NodeId = nodeId;
                input.DisplayId = displayId;
                db.Assignments.Add(input);
            }
            else
            {
                existing.DefaultGroup = input.DefaultGroup;
                existing.TriggersJson = input.TriggersJson;
                existing.ActivePreset = input.ActivePreset;
            }

            await db.SaveChangesAsync();
            await publisher.RefreshNodeAsync(nodeId);
            var result = await db.Assignments
                .FirstOrDefaultAsync(a => a.NodeId == nodeId && a.DisplayId == displayId);
            return Results.Ok(result);
        });

        displays.MapGet("/{displayId}/assignment", async (KlippyfaceDbContext db, string nodeId, string displayId) =>
        {
            var assignment = await db.Assignments
                .FirstOrDefaultAsync(a => a.NodeId == nodeId && a.DisplayId == displayId);
            return assignment is null ? Results.NotFound() : Results.Ok(assignment);
        });

        return app;
    }

    /// <summary>A board with one display option starts with it, unless the node already has displays.</summary>
    private static BoardPreset? DefaultPresetFor(Node node) =>
        node.Displays.Count == 0 ? BoardPresets.DefaultFor(node.Board) : null;

    // Refusals repeat every few seconds while a node retries; warn at most this often
    private static readonly TimeSpan RefusalLogInterval = TimeSpan.FromMinutes(1);
    private static long _lastRefusalLogTicks;

    private static async Task HandleNodeWebSocket(WebSocket ws, string path, NodeStatusService statusService,
                                                  NodeStateRelay relay, IServiceScopeFactory scopeFactory, ILogger log)
    {
        var buffer = new byte[4096];

        if (NodeRegistry.NormalizeMac(path) is not { } macAddress)
        {
            await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Invalid MAC address", CancellationToken.None);
            return;
        }

        // Look up node by MAC to get the DB GUID Id; an unknown MAC is added as pending
        string dbNodeId;
        bool pending, created;
        using (var scope = scopeFactory.CreateScope())
        {
            var registry = scope.ServiceProvider.GetRequiredService<NodeRegistry>();
            var (nodeRecord, isNew) = await registry.ConnectAsync(macAddress);
            if (nodeRecord is null)
            {
                WarnRefused(log, macAddress);
                await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Too many pending nodes", CancellationToken.None);
                return;
            }
            dbNodeId = nodeRecord.Id;
            pending = nodeRecord.Status == NodeStatus.Pending;
            created = isNew;
            statusService.Register(macAddress, ws, nodeRecord.LastConfigVersion, pending);
        }

        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    statusService.Unregister(macAddress, ws);
                    // Already closed if the server started it (node deleted)
                    if (ws.State == WebSocketState.CloseReceived)
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", CancellationToken.None);
                    return;
                }

                if (result.MessageType != WebSocketMessageType.Text)
                    continue;

                var json = Encoding.UTF8.GetString(buffer, 0, result.Count);
                var msg = JsonNode.Parse(json) as JsonObject;
                if (msg is null) continue;

                var type = msg["type"]?.GetValue<string>();
                switch (type)
                {
                    case "hello":
                    {
                        // Read fresh: the node may have been accepted or reconfigured since it connected
                        var node = await PersistHelloAsync(scopeFactory, dbNodeId, msg, log);
                        if (node is null) break;

                        if (node.Status == NodeStatus.Pending)
                        {
                            if (created)
                            {
                                log.LogInformation("New node {Mac} ({Board}, firmware {Firmware}) is waiting to be accepted on the Nodes page",
                                    macAddress, node.Board is "" ? "unknown board" : node.Board,
                                    node.FirmwareVersion is "" ? "unknown" : node.FirmwareVersion);
                                created = false;
                            }
                            // Pending nodes get no config, refresh or printer state: only
                            // this, so their status screen can say what they're waiting for
                            await statusService.SendToNodeAsync(macAddress, new JsonObject
                            {
                                ["type"] = "node_status",
                                ["status"] = "pending",
                            });
                            break;
                        }
                        if (pending)
                        {
                            statusService.Accept(macAddress);
                            pending = false;
                        }

                        var configVersion = msg["config_version"]?.GetValue<uint>() ?? 0;
                        statusService.UpdateConfigVersion(macAddress, configVersion);

                        if (configVersion < node.LastConfigVersion || configVersion == 0)
                        {
                            await statusService.SendToNodeAsync(macAddress, new JsonObject
                            {
                                ["type"] = "refresh_config",
                            });
                        }
                        else
                        {
                            await statusService.SendToNodeAsync(macAddress, new JsonObject
                            {
                                ["type"] = "config_status",
                                ["up_to_date"] = true,
                            });
                        }

                        // Printer state for the faces this node shows; nodes re-announce
                        // after applying a config, so the key set follows config changes
                        await relay.OnNodeHelloAsync(macAddress);
                        break;
                    }
                    case "heartbeat":
                    {
                        statusService.Heartbeat(macAddress, ReadChipTemperature(msg), ReadMemory(msg),
                            msg["config_error"] is JsonValue reason && reason.TryGetValue<string>(out var why) && why.Length > 0 ? why : null);
                        await PersistLastSeenAsync(scopeFactory, dbNodeId);
                        break;
                    }
                }
            }
        }
        catch (WebSocketException)
        {
        }
        finally
        {
            statusService.Unregister(macAddress, ws);
        }
    }

    /// <summary>
    /// The heartbeat's <c>chip_temp_c</c>: a believable °C value, <c>null</c> for a chip
    /// without a usable sensor, or left out (older firmware, no reading yet).
    /// </summary>
    /// <summary>The memory figures of a heartbeat; null when it carries no heap_free.</summary>
    public static NodeMemory? ReadMemory(JsonObject heartbeat)
    {
        static long? Bytes(JsonObject o, string key) =>
            o.TryGetPropertyValue(key, out var v) && v is JsonValue n && n.TryGetValue<long>(out var b) && b >= 0 ? b : null;

        return Bytes(heartbeat, "heap_free") is { } free
            ? new NodeMemory(free, Bytes(heartbeat, "heap_total"), Bytes(heartbeat, "psram_free"), Bytes(heartbeat, "psram_total"))
            : null;
    }

    public static ChipReading ReadChipTemperature(JsonObject heartbeat)
    {
        if (!heartbeat.TryGetPropertyValue("chip_temp_c", out var value)) return ChipReading.Unknown;
        if (value is null) return ChipReading.NotSupported;
        return value is JsonValue v && v.TryGetValue<double>(out var c) && c is >= -40 and <= 150
            ? new ChipReading(true, Math.Round(c, 1))
            : ChipReading.Unknown;
    }

    private static void FillLive(Node node, NodeStatusService statusService)
    {
        var chip = statusService.GetChipReading(node.MacAddress);
        node.ChipTemperature = chip.Celsius;
        node.ChipTemperatureSupported = chip.Supported;
        node.Memory = statusService.GetMemory(node.MacAddress);
        node.ConfigError = statusService.GetConfigError(node.MacAddress);
        node.FirmwareUpdateAvailable = ReleaseVersion.IsNewer(ReleaseVersion.Current, node.FirmwareVersion);
    }

    private static void WarnRefused(ILogger log, string mac)
    {
        var now = DateTime.UtcNow.Ticks;
        var last = Interlocked.Read(ref _lastRefusalLogTicks);
        if (now - last < RefusalLogInterval.Ticks || Interlocked.CompareExchange(ref _lastRefusalLogTicks, now, last) != last)
            return;
        log.LogWarning("Refused new node {Mac}: {Max} nodes are already waiting to be accepted. Accept or clear them on the Nodes page",
            mac, NodeRegistry.MaxPending);
    }

    private static async Task<Node?> PersistHelloAsync(IServiceScopeFactory scopeFactory, string dbNodeId,
                                                       JsonObject hello, ILogger log)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var registry = scope.ServiceProvider.GetRequiredService<NodeRegistry>();
            return await registry.HelloAsync(dbNodeId, hello["board"]?.GetValue<string>(),
                hello["fw_version"]?.GetValue<string>(), hello["friendly_name"]?.GetValue<string>());
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Saving hello from node {Node} failed", dbNodeId);
            return null;
        }
    }
    private static async Task PersistLastSeenAsync(IServiceScopeFactory scopeFactory, string dbNodeId)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<KlippyfaceDbContext>();
            var node = await db.Nodes.FindAsync(dbNodeId);
            if (node is not null)
            {
                node.LastSeen = DateTime.UtcNow;
                await db.SaveChangesAsync();
            }
        }
        catch
        {
        }
    }
}
