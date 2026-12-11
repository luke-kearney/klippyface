using System.Text.Json.Serialization;

namespace Klippyface.Server.Models;

/// <summary>A Moonraker instance the server connects to. Nodes pick one; the oldest is the default.</summary>
public class Printer
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = string.Empty;

    /// <summary>Moonraker's host name or IP address; empty means not set up yet.</summary>
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 7125;
    public bool UseTls { get; set; }

    /// <summary>Moonraker API key, for instances that don't trust the server's address.</summary>
    [JsonIgnore]
    public string ApiKey { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host);

    public Uri WebSocketUri => new UriBuilder(UseTls ? "wss" : "ws", Host.Trim(), Port, "/websocket").Uri;
}
