namespace Klippyface.Server.Models;

public class Sprite
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Folder { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>
    /// '' for a 1-bit sprite, drawn in its element's colour; "rgb565" for an image
    /// (see SpriteImage), which nodes fetch on demand instead of getting it in their config.
    /// </summary>
    public string Format { get; set; } = string.Empty;
    public string DataBase64 { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
