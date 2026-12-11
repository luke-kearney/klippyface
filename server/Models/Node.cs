using System.Text.Json.Serialization;

namespace Klippyface.Server.Models;

public class Node
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string MacAddress { get; set; } = string.Empty;
    public string FriendlyName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    /// <summary>Unknown MACs that connect are added as pending and get nothing until accepted.</summary>
    public NodeStatus Status { get; set; } = NodeStatus.Accepted;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastSeen { get; set; }
    public uint LastConfigVersion { get; set; } = 1;

    /// <summary>Firmware build env the node reported in its last hello, e.g. "esp32s3-ws-lcd169".</summary>
    public string Board { get; set; } = string.Empty;
    public string FirmwareVersion { get; set; } = string.Empty;

    /// <summary>Seconds without a trigger or command before the screens sleep while the printer rests; 0 = never.</summary>
    public int SleepAfterSeconds { get; set; } = 300;

    /// <summary>What the screens do when they sleep: "off", or "dim" to <see cref="SleepBrightness"/>.</summary>
    public string SleepMode { get; set; } = SleepModes.Off;

    /// <summary>Brightness a sleeping screen dims to when <see cref="SleepMode"/> is "dim", 1-100 %.</summary>
    public int SleepBrightness { get; set; } = 5;

    /// <summary>The printer whose state the node shows; null follows the default printer (the oldest).</summary>
    public string? PrinterId { get; set; }

    [JsonIgnore]
    public Printer? Printer { get; set; }

    /// <summary>Brightness of every screen on the node, 0-100 %; each display's own brightness scales within it.</summary>
    public int Brightness { get; set; } = 100;

    /// <summary>
    /// Chip temperature in °C from the node's last heartbeat; null while offline or on
    /// chips without a usable sensor. Live only, not stored: filled in by the node API.
    /// </summary>
    public double? ChipTemperature { get; set; }

    /// <summary>
    /// False when the node reports its chip has no usable temperature sensor (the
    /// classic ESP32); null when unknown. Live only, like <see cref="ChipTemperature"/>.
    /// </summary>
    public bool? ChipTemperatureSupported { get; set; }

    /// <summary>
    /// Free memory from the node's last heartbeat; null while offline. Live only, like
    /// <see cref="ChipTemperature"/>.
    /// </summary>
    public Services.NodeMemory? Memory { get; set; }

    /// <summary>
    /// Why the node couldn't load its last config, as it reported it; null when it
    /// loaded. The node is still showing its previous config. Live only.
    /// </summary>
    public string? ConfigError { get; set; }

    /// <summary>Size in bytes of the config this node is sent. Only worked out for a single node's page.</summary>
    public int? ConfigBytes { get; set; }

    /// <summary>About the largest config this node's board can load, in bytes; see <see cref="Services.ConfigSizeCheck.Limit"/>. Only on a single node's page.</summary>
    public long? ConfigLimitBytes { get; set; }

    /// <summary>
    /// What is wrong with that size for this node's board, if anything; see
    /// <see cref="Services.ConfigSizeCheck"/>. Only worked out for a single node's page.
    /// </summary>
    public Services.ConfigSizeWarning? ConfigWarning { get; set; }

    /// <summary>
    /// The node's firmware is an older release than this server. Worked out by the
    /// node API, not stored; a dev build counts as the release it was built from.
    /// </summary>
    public bool FirmwareUpdateAvailable { get; set; }

    public bool IsOnline => LastSeen.HasValue && (DateTime.UtcNow - LastSeen.Value).TotalSeconds < 90;

    public ICollection<NodeDisplay> Displays { get; set; } = new List<NodeDisplay>();

    public ICollection<Assignment> Assignments { get; set; } = new List<Assignment>();

    [JsonIgnore]
    public ICollection<NodePreset> NodePresets { get; set; } = new List<NodePreset>();
}

[JsonConverter(typeof(JsonStringEnumConverter<NodeStatus>))]
public enum NodeStatus
{
    [JsonStringEnumMemberName("accepted")] Accepted,
    [JsonStringEnumMemberName("pending")] Pending,
}

public static class SleepModes
{
    public const string Off = "off";
    public const string Dim = "dim";

    public static bool IsValid(string mode) => mode is Off or Dim;
}
