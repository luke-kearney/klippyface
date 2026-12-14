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
    /// Size a sprite or image is drawn at, in pixels, when both are set; 0 leaves it
    /// at its own size times <see cref="Size"/>. Other elements ignore them.
    /// </summary>
    public int Width { get; set; }
    public int Height { get; set; }

    /// <summary>The largest a sprite can be stretched to a side.</summary>
    public const int MaxSide = 800;

    /// <summary>
    /// How a data value that is a time is written, one of <see cref="Formats"/>; empty
    /// for the default ("11h 32m" for a duration, "14:35" for a time of day). Other
    /// values and elements ignore it.
    /// </summary>
    public string Format { get; set; } = string.Empty;

    /// <summary>
    /// The formats a data value can have. Durations: "11 hours, 32 minutes", "11h 32m",
    /// "11H 32M", "11:32". Times of day: "14:35", "2:35 PM".
    /// </summary>
    public static readonly IReadOnlySet<string> Formats = new HashSet<string>
    {
        "duration_long", "duration_short", "duration_upper", "duration_clock", "time_24h", "time_12h",
    };

    /// <summary>A known format, or "" for anything else.</summary>
    public static string CleanFormat(string? format) =>
        format is not null && Formats.Contains(format) ? format : string.Empty;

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
