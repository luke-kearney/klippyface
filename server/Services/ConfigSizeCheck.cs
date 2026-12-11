namespace Klippyface.Server.Services;

/// <summary>"error": the board can't load it at all. "warning": it may not fit.</summary>
public sealed record ConfigSizeWarning(string Level, string Message);

/// <summary>
/// Whether a config of a given size suits a node's board. Boards without PSRAM
/// keep everything in the chip's own RAM, which a reload needs several times
/// the config's size of, much of it in one piece. Boards with PSRAM keep faces there.
/// </summary>
public static class ConfigSizeCheck
{
    /// <summary>
    /// About the most a board without PSRAM can reload. Measured on a classic ESP32
    /// (0.12.0): 32 KB failed to reload once it had run a while, because no free
    /// block was that large; straight after a restart it loaded 37 KB, and 57 KB not at all.
    /// </summary>
    public const int NoPsramLimit = 32 * 1024;

    /// <summary>Above this a board without PSRAM is running short; a reload may fail.</summary>
    public const int NoPsramComfortable = 24 * 1024;

    // A config takes roughly three times its size while loading: the text, the parsed
    // form, and what the node keeps. The frame buffer and images need room in PSRAM too.
    private const int LoadFactor = 3;
    private const long PsramReserved = 512 * 1024;
    private const long AssumedPsram = 2 * 1024 * 1024;

    /// <param name="board">The node's build env, e.g. "esp32dev".</param>
    /// <param name="memory">Its last heartbeat's memory, when it is online.</param>
    public static ConfigSizeWarning? Check(int configBytes, string board, NodeMemory? memory)
    {
        var kb = configBytes / 1024;
        if (!HasPsram(board, memory))
        {
            if (configBytes > NoPsramLimit)
                return new("error", $"This display's faces come to {kb} KB. Its board has no extra RAM and can't reliably load more than about 32 KB, so it will likely keep showing what it had. Assign fewer or shorter animations.");
            if (configBytes > NoPsramComfortable)
                return new("warning", $"This display's faces come to {kb} KB. Its board has no extra RAM, and that is close to what it can load (about 32 KB): a change may fail to load until it restarts.");
            return null;
        }

        var room = Limit(board, memory);
        return configBytes > room
            ? new("warning", $"This display's faces come to {kb} KB, which may be more than its board's extra RAM can load (about {room / 1024} KB).")
            : null;
    }

    /// <summary>
    /// About the largest config the board can load, in bytes: 64 KB without PSRAM,
    /// otherwise what its extra RAM leaves once a config is loading three times over.
    /// </summary>
    public static long Limit(string board, NodeMemory? memory)
    {
        if (!HasPsram(board, memory)) return NoPsramLimit;
        var psram = memory?.PsramTotal ?? AssumedPsram;
        return Math.Max(0, psram - PsramReserved) / LoadFactor;
    }

    /// <summary>The heartbeat says so when there is one; otherwise go by the board: the ESP32-S3 boards all have it.</summary>
    public static bool HasPsram(string board, NodeMemory? memory) =>
        memory is not null ? memory.PsramTotal is > 0 : board.Contains("esp32s3", StringComparison.OrdinalIgnoreCase);
}
