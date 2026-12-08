using System.Reflection;

namespace Klippyface.Server.Services.Updates;

/// <summary>
/// Version numbers as the project writes them: "0.9.0", "v0.9.0", a dev build's
/// "0.9.0+g1a2b3c4.dirty" or "0.9.0-dev.1a2b3c4". Only the X.Y.Z part is compared,
/// so a dev build counts as the release it is built from.
/// </summary>
public static class ReleaseVersion
{
    /// <summary>This server's version with its build suffix, e.g. "0.9.0+1a2b3c4".</summary>
    public static string Current { get; } = ReadCurrent();

    /// <summary>X.Y.Z from a version string; null if it doesn't start with one.</summary>
    public static Version? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var core = text.Trim().TrimStart('v', 'V');
        var end = core.IndexOfAny(['+', '-']);
        if (end >= 0) core = core[..end];
        return Version.TryParse(core, out var version) && version.Build >= 0
            ? new Version(version.Major, version.Minor, version.Build)
            : null;
    }

    /// <summary>"0.9.0" for any of the forms above; null if unreadable.</summary>
    public static string? Core(string? text) => Parse(text)?.ToString(3);

    /// <summary>True when <paramref name="candidate"/> is a later release than <paramref name="than"/>. False if either is unreadable.</summary>
    public static bool IsNewer(string? candidate, string? than) =>
        Parse(candidate) is { } a && Parse(than) is { } b && a > b;

    private static string ReadCurrent()
    {
        var assembly = typeof(ReleaseVersion).Assembly;
        var text = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                   ?? assembly.GetName().Version?.ToString(3)
                   ?? "0.0.0";
        // The SDK appends the full commit id; seven characters are enough to tell builds apart
        var plus = text.IndexOf('+');
        return plus >= 0 && text.Length - plus - 1 > 7 ? text[..(plus + 8)] : text;
    }
}
