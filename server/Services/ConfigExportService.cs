using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Klippyface.Server.Data;
using Klippyface.Server.Models;
using Klippyface.Server.Services.Moonraker;

namespace Klippyface.Server.Services;

public class ConfigExportService
{
    private readonly KlippyfaceDbContext _db;

    public ConfigExportService(KlippyfaceDbContext db)
    {
        _db = db;
    }

    /// <summary>The first config contract with bar elements (see <see cref="ExportNodeConfigAsync"/>).</summary>
    public const int BarContract = 2;

    /// <summary>The first contract where image sprites are a reference the node fetches, not 1-bit data.</summary>
    public const int ImageContract = 3;

    /// <summary>
    /// The first contract with time formats on data values, and the time-left and
    /// done-at keys, which older firmware would show as a bare number of seconds.
    /// </summary>
    public const int TimeContract = 4;

    /// <summary>The newest contract; what a caller that isn't firmware gets.</summary>
    public const int LatestContract = TimeContract;

    /// <summary>Keys only firmware from <see cref="TimeContract"/> can show.</summary>
    private static bool IsTimeKey(string key) =>
        key.StartsWith(PrinterStateStore.RemainingKey, StringComparison.Ordinal)
        || key.StartsWith(PrinterStateStore.FinishKey, StringComparison.Ordinal);

    /// <param name="contract">
    /// The newest config the asking firmware reads, from its request. Elements added
    /// since are left out: firmware draws an element type it doesn't know as text.
    /// Firmware that sends none is contract 1.
    /// </param>
    public async Task<JsonObject?> ExportNodeConfigAsync(string macAddress, int contract = LatestContract)
    {
        var node = await _db.Nodes
            .Include(n => n.Displays.OrderBy(d => d.SortOrder))
            .Include(n => n.Assignments)
            .FirstOrDefaultAsync(n => n.MacAddress == macAddress && n.Status == NodeStatus.Accepted);

        if (node is null) return null;

        var groupIds = new HashSet<string>();
        foreach (var assignment in node.Assignments)
        {
            if (!string.IsNullOrEmpty(assignment.DefaultGroup))
                groupIds.Add(assignment.DefaultGroup);

            if (!string.IsNullOrEmpty(assignment.TriggersJson))
            {
                var triggers = JsonNode.Parse(assignment.TriggersJson) as JsonObject;
                if (triggers is not null)
                {
                    foreach (var kvp in triggers)
                    {
                        if (kvp.Value is not null)
                            groupIds.Add(kvp.Value.GetValue<string>());
                    }
                }
            }
        }

        var groups = await _db.Groups
            .Where(g => groupIds.Contains(g.Id))
            .Include(g => g.Sets.OrderBy(s => s.SortOrder))
                .ThenInclude(s => s.Frames.OrderBy(f => f.SortOrder))
                    .ThenInclude(f => f.Elements.OrderBy(e => e.SortOrder))
            .ToListAsync();

        var spriteIds = new HashSet<string>();
        foreach (var group in groups)
        {
            foreach (var set in group.Sets)
            {
                foreach (var frame in set.Frames)
                {
                    foreach (var element in frame.Elements)
                    {
                        if (element.Type == "sprite" && !string.IsNullOrEmpty(element.Value))
                            spriteIds.Add(element.Value);
                    }
                }
            }
        }

        var sprites = await _db.Sprites
            .Where(s => spriteIds.Contains(s.Id))
            .ToListAsync();

        var groupsJson = new JsonObject();
        foreach (var group in groups)
        {
            var setsJson = new JsonArray();
            foreach (var set in group.Sets)
            {
                var framesJson = new JsonArray();
                foreach (var frame in set.Frames)
                {
                    var elementsJson = new JsonArray();
                    foreach (var element in frame.Elements)
                    {
                        var elementJson = new JsonObject
                        {
                            ["type"] = element.Type,
                            ["value"] = element.Value,
                            ["label"] = element.Label,
                            ["color"] = element.Color,
                            ["x"] = element.X,
                            ["y"] = element.Y,
                            ["size"] = element.Size,
                        };
                        if (element.ColorKey != "") elementJson["color_key"] = element.ColorKey;
                        if (element.Width > 0 && element.Height > 0)
                        {
                            elementJson["w"] = element.Width;
                            elementJson["h"] = element.Height;
                        }
                        if (element.Type == FrameElement.BarType)
                        {
                            // Firmware before contract 2 draws an element it doesn't know as text
                            if (contract < BarContract) continue;
                            elementJson["bar"] = FrameElement.ParseBarConfig(element.BarConfig);
                        }
                        if (contract < TimeContract && IsTimeKey(element.Value)) continue;
                        if (element.Format != "") elementJson["format"] = element.Format;
                        elementsJson.Add(elementJson);
                    }

                    framesJson.Add(new JsonObject
                    {
                        ["duration_ms"] = frame.DurationMs,
                        ["bg_color"] = frame.BgColor,
                        ["elements"] = elementsJson,
                    });
                }

                setsJson.Add(new JsonObject
                {
                    ["id"] = set.Id,
                    ["label"] = set.Label,
                    ["loop_count"] = set.LoopCount,
                    ["frame_time"] = set.FrameTime,
                    ["frames"] = framesJson,
                });
            }

            groupsJson[group.Id] = new JsonObject
            {
                ["label"] = group.Label,
                ["sets"] = setsJson,
            };
        }

        var spritesJson = new JsonObject();
        foreach (var sprite in sprites)
        {
            var spriteJson = new JsonObject
            {
                ["width"] = sprite.Width,
                ["height"] = sprite.Height,
            };
            if (SpriteImage.IsImage(sprite) && SpriteImage.Decode(sprite) is { } image)
            {
                if (contract >= ImageContract)
                {
                    // Only a reference: the node fetches the pixels when a face needs them
                    spriteJson["format"] = SpriteImage.Format;
                    spriteJson["bytes"] = image.Length;
                    spriteJson["version"] = SpriteImage.Version(image);
                }
                else
                {
                    // Firmware that only knows 1-bit sprites gets the picture dithered down to one
                    spriteJson["data"] = Convert.ToBase64String(SpriteImage.ToOneBit(image, sprite.Width, sprite.Height));
                }
            }
            else
            {
                spriteJson["data"] = sprite.DataBase64;
            }
            spritesJson[sprite.Id] = spriteJson;
        }

        var displaysJson = new JsonArray();
        foreach (var display in node.Displays)
        {
            var busConfig = JsonNode.Parse(display.BusConfig) as JsonObject ?? new JsonObject();
            busConfig["type"] = display.BusType;
            displaysJson.Add(new JsonObject
            {
                ["id"] = display.Id,
                ["label"] = display.Label,
                ["driver_type"] = display.DriverType,
                ["bus"] = busConfig,
                ["width"] = display.Width,
                ["height"] = display.Height,
                ["rotation"] = display.Rotation,
                ["brightness"] = NodeDisplay.EffectiveBrightness(node.Brightness, display.Brightness, node.Displays.Count),
            });
        }

        var assignmentsJson = new JsonArray();
        foreach (var assignment in node.Assignments)
        {
            var triggers = JsonNode.Parse(assignment.TriggersJson) as JsonObject;
            assignmentsJson.Add(new JsonObject
            {
                ["display_id"] = assignment.DisplayId,
                ["default_group"] = assignment.DefaultGroup,
                ["triggers"] = triggers ?? new JsonObject(),
            });
        }

        return new JsonObject
        {
            ["config_version"] = node.LastConfigVersion,
            ["node"] = new JsonObject
            {
                ["id"] = node.Id,
                ["friendly_name"] = node.FriendlyName,
                ["sleep_after_s"] = node.SleepAfterSeconds,
                ["sleep_mode"] = node.SleepMode,
                ["sleep_brightness"] = node.SleepBrightness,
                ["displays"] = displaysJson,
                ["assignments"] = assignmentsJson,
            },
            ["library"] = new JsonObject
            {
                ["groups"] = groupsJson,
                ["sprites"] = spritesJson,
            },
        };
    }

    public async Task<string?> GetNodeMacByIdAsync(string nodeId)
    {
        var mac = await _db.Nodes
            .Where(n => n.Id == nodeId)
            .Select(n => n.MacAddress)
            .FirstOrDefaultAsync();
        return mac;
    }

    public async Task<uint> GetConfigVersionAsync(string macAddress)
    {
        var version = await _db.Nodes
            .Where(n => n.MacAddress == macAddress)
            .Select(n => (uint?)n.LastConfigVersion)
            .FirstOrDefaultAsync();
        return version ?? 0;
    }

    public async Task<JsonObject> ExportLibraryAsync()
    {
        var groups = await _db.Groups
            .Include(g => g.Sets.OrderBy(s => s.SortOrder))
                .ThenInclude(s => s.Frames.OrderBy(f => f.SortOrder))
                    .ThenInclude(f => f.Elements.OrderBy(e => e.SortOrder))
            .OrderBy(g => g.SortOrder)
            .ToListAsync();

        var sprites = await _db.Sprites.OrderBy(s => s.Label).ToListAsync();

        var groupsJson = new JsonObject();
        foreach (var group in groups)
        {
            var setsJson = new JsonArray();
            foreach (var set in group.Sets)
            {
                var framesJson = new JsonArray();
                foreach (var frame in set.Frames)
                {
                    var elementsJson = new JsonArray();
                    foreach (var element in frame.Elements)
                    {
                        var elementJson = new JsonObject
                        {
                            ["type"] = element.Type,
                            ["value"] = element.Value,
                            ["label"] = element.Label,
                            ["color"] = element.Color,
                            ["x"] = element.X,
                            ["y"] = element.Y,
                            ["size"] = element.Size,
                        };
                        if (element.ColorKey != "") elementJson["color_key"] = element.ColorKey;
                        if (element.Width > 0 && element.Height > 0)
                        {
                            elementJson["w"] = element.Width;
                            elementJson["h"] = element.Height;
                        }
                        if (element.Type == FrameElement.BarType)
                            elementJson["bar"] = FrameElement.ParseBarConfig(element.BarConfig);
                        if (element.Format != "") elementJson["format"] = element.Format;
                        elementsJson.Add(elementJson);
                    }

                    framesJson.Add(new JsonObject
                    {
                        ["duration_ms"] = frame.DurationMs,
                        ["bg_color"] = frame.BgColor,
                        ["elements"] = elementsJson,
                    });
                }

                setsJson.Add(new JsonObject
                {
                    ["id"] = set.Id,
                    ["label"] = set.Label,
                    ["loop_count"] = set.LoopCount,
                    ["frame_time"] = set.FrameTime,
                    ["frames"] = framesJson,
                });
            }

            groupsJson[group.Id] = new JsonObject
            {
                ["label"] = group.Label,
                ["sets"] = setsJson,
            };
        }

        var spritesJson = new JsonObject();
        foreach (var sprite in sprites)
        {
            var spriteJson = new JsonObject
            {
                ["width"] = sprite.Width,
                ["height"] = sprite.Height,
                ["data"] = sprite.DataBase64,
            };
            if (sprite.Format != "") spriteJson["format"] = sprite.Format;
            spritesJson[sprite.Id] = spriteJson;
        }

        return new JsonObject
        {
            ["groups"] = groupsJson,
            ["sprites"] = spritesJson,
        };
    }
}
