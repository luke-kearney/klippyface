using System.Text.Json.Serialization;

namespace Klippyface.Server.Models;

public class NodeDisplay
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string NodeId { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string DriverType { get; set; } = string.Empty;
    public string BusType { get; set; } = "i2c";
    public string BusConfig { get; set; } = "{}";
    public int Width { get; set; } = 128;
    public int Height { get; set; } = 64;
    public int Rotation { get; set; } = 0;
    public int SortOrder { get; set; } = 0;

    /// <summary>This display's brightness, 0-100 %, as a share of the node's. See <see cref="EffectiveBrightness"/>.</summary>
    public int Brightness { get; set; } = 100;

    /// <summary>
    /// What a node drives a display at: the node's brightness scaled by the display's
    /// (node 50 %, display 50 % → 25 %). A node's only display follows the node alone,
    /// since the Web UI offers just the node's slider then.
    /// </summary>
    public static int EffectiveBrightness(int nodeBrightness, int displayBrightness, int displayCount)
    {
        var node = Math.Clamp(nodeBrightness, 0, 100);
        if (displayCount <= 1) return node;
        return (int)Math.Round(node * Math.Clamp(displayBrightness, 0, 100) / 100.0, MidpointRounding.AwayFromZero);
    }

    [JsonIgnore]
    public Node Node { get; set; } = null!;

    [JsonIgnore]
    public Assignment? Assignment { get; set; }
}
