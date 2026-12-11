using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Klippyface.Server.Models;

public class FrameElement
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string FrameId { get; set; } = string.Empty;
    public int SortOrder { get; set; } = 0;
    public string Type { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Color { get; set; } = "#FFFFFF";

    /// <summary>
    /// Data key whose "#RRGGBB" value colours the element instead, e.g. "spool.color".
    /// <see cref="Color"/> is used while the key has no colour, and by firmware older than this.
    /// </summary>
    public string ColorKey { get; set; } = string.Empty;
    public int X { get; set; } = 0;
    public int Y { get; set; } = 0;
    /// <summary>Scale: font size for text/data values, pixel scale for sprites (1–8).</summary>
    public int Size { get; set; } = 1;

    /// <summary>
    /// A bar's shape as a JSON object, sent to nodes as the element's "bar": shape
    /// ("line" or "arc"), w and h, or radius, thickness, start and end, plus segments,
    /// gap and bg (the track colour). "{}" for other elements. See the API reference.
    /// </summary>
    public string BarConfig { get; set; } = "{}";

    public const string BarType = "bar";

    /// <summary><see cref="BarConfig"/> as an object; empty when it isn't one.</summary>
    public static JsonObject ParseBarConfig(string? json)
    {
        try
        {
            return JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    [JsonIgnore]
    public Frame Frame { get; set; } = null!;
}
