namespace Klippyface.Server.Api;

/// <summary>Body for PUT /api/nodes/{id}. Everything after Description is left unchanged when missing.</summary>
public record NodeUpdate(string FriendlyName, string Description, int? SleepAfterSeconds, int? Brightness = null,
    string? SleepMode = null, int? SleepBrightness = null)
{
    public const int MaxSleepAfterSeconds = 86400;
}

/// <summary>Body for PUT /api/nodes/{id}/displays/{displayId}/brightness.</summary>
public record BrightnessUpdate(int Brightness);
