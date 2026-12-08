namespace Klippyface.Server.Api;

/// <summary>Body for PUT /api/nodes/{id}. A missing SleepAfterSeconds or Brightness leaves it unchanged.</summary>
public record NodeUpdate(string FriendlyName, string Description, int? SleepAfterSeconds, int? Brightness = null)
{
    public const int MaxSleepAfterSeconds = 86400;
}

/// <summary>Body for PUT /api/nodes/{id}/displays/{displayId}/brightness.</summary>
public record BrightnessUpdate(int Brightness);
