using System.Text.Json.Nodes;

namespace Klippyface.Server.Services.Moonraker;

/// <summary>A data key a face can show, as offered in the editor.</summary>
public sealed record DataKey(string Key, string Label, string Group);

/// <summary>
/// The data keys worth offering for this printer: the common ones, a key per tool
/// when it has more than one extruder, and the loaded filament when Moonraker has
/// Spoolman (per tool too, for tools whose T&lt;n&gt; macro has a spool_id). Faces can
/// bind any key; this is only what the editor lists.
/// </summary>
public static class DataKeyCatalog
{
    /// <summary>
    /// The showing node's own chip temperature. The firmware fills it in itself
    /// (like moonraker.connected), so the server never relays it.
    /// </summary>
    public const string ChipTemperatureKey = "node.chip.temperature";

    /// <summary>
    /// Ends a key that shows a heater's temperature and target in one ("210/220°C"),
    /// e.g. "heater_bed.temps". The firmware joins the two itself; see <see cref="Parts"/>.
    /// </summary>
    public const string TempsSuffix = ".temps";

    /// <summary>The fields of a spool's data keys ("spool.name", ...), with labels.</summary>
    public static readonly (string Field, string Label)[] SpoolFields =
    [
        ("name", "Filament"),
        ("material", "Material"),
        ("vendor", "Vendor"),
        ("color", "Colour"),
        ("remaining_weight", "Remaining"),
        ("id", "Spool ID"),
    ];

    private static readonly (string Field, string Label)[] ToolSpoolFields =
    [
        ("name", "filament"),
        ("material", "material"),
        ("color", "colour"),
        ("remaining_weight", "remaining"),
    ];

    /// <summary>
    /// Every printer's keys in one list, each key once. Printers with more tools go
    /// first so their labels ("Nozzle temp (active tool)") win. With no printers, the
    /// common keys.
    /// </summary>
    public static IReadOnlyList<DataKey> Merge(IEnumerable<IReadOnlyList<DataKey>> catalogs)
    {
        var all = catalogs.OrderByDescending(c => c.Count).ToList();
        if (all.Count == 0) all.Add(Build([], new Dictionary<string, JsonNode?>(), spoolman: false));
        return all.SelectMany(c => c).DistinctBy(k => k.Key).ToList();
    }

    /// <summary>
    /// The keys a node needs sent to show this one: a "<c>.temps</c>" key is made
    /// from its heater's temperature and target; any other key is just itself.
    /// </summary>
    public static IEnumerable<string> Parts(string key)
    {
        if (!key.EndsWith(TempsSuffix, StringComparison.Ordinal)) return [key];
        var heater = key[..^TempsSuffix.Length];
        return [$"{heater}.temperature", $"{heater}.target"];
    }

    public static IReadOnlyList<DataKey> Build(IReadOnlyList<string> objects, IReadOnlyDictionary<string, JsonNode?> values,
                                               bool spoolman)
    {
        var tools = objects
            .Select(PrinterStateStore.ToolIndex)
            .OfType<int>()
            .Order()
            .ToList();
        var multiTool = tools.Count > 1;

        var keys = new List<DataKey>
        {
            new("print_stats.progress", "Print progress", "Print"),
            new(PrinterStateStore.DisplayStateKey, "Printer state", "Print"),
            new(PrinterStateStore.NozzleTemperatureKey, multiTool ? "Nozzle temp (active tool)" : "Nozzle temp", "Nozzle"),
            new(PrinterStateStore.NozzleTargetKey, multiTool ? "Nozzle target (active tool)" : "Nozzle target", "Nozzle"),
            new(PrinterStateStore.NozzleKey + TempsSuffix, multiTool ? "Nozzle temp / target (active tool)" : "Nozzle temp / target", "Nozzle"),
        };

        if (multiTool)
        {
            keys.Add(new(PrinterStateStore.ToolKey, "Active tool", "Nozzle"));
            foreach (var tool in tools)
            {
                var extruder = tool == 0 ? "extruder" : $"extruder{tool}";
                keys.Add(new($"{extruder}.temperature", $"T{tool} nozzle temp", "Tools"));
                keys.Add(new($"{extruder}.target", $"T{tool} nozzle target", "Tools"));
                keys.Add(new($"{extruder}{TempsSuffix}", $"T{tool} nozzle temp / target", "Tools"));
            }
        }

        keys.Insert(1, new(PrinterStateStore.UsedLengthKey, "Filament used (m)", "Print"));
        if (spoolman)
        {
            keys.Insert(2, new(PrinterStateStore.UsedWeightKey, "Filament used (g)", "Print"));
            foreach (var (field, label) in SpoolFields)
                keys.Add(new($"{SpoolmanTracker.Root}.{field}", label, "Filament"));

            foreach (var tool in SpoolmanTracker.ToolSpools(values).Keys)
            {
                foreach (var (field, label) in ToolSpoolFields)
                    keys.Add(new($"{SpoolmanTracker.Root}.tool{tool}.{field}", $"T{tool} {label}", "Tool filament"));
            }
        }

        keys.Add(new(PrinterStateStore.RemainingKey, "Time left", "Time"));
        keys.Add(new(PrinterStateStore.RemainingSlicerKey, "Time left (slicer)", "Time"));
        keys.Add(new(PrinterStateStore.RemainingProgressKey, "Time left (progress)", "Time"));
        keys.Add(new(PrinterStateStore.FinishKey, "Done at", "Time"));
        keys.Add(new(PrinterStateStore.FinishSlicerKey, "Done at (slicer)", "Time"));
        keys.Add(new(PrinterStateStore.FinishProgressKey, "Done at (progress)", "Time"));
        keys.Add(new("print_stats.print_duration", "Time printing", "Time"));

        keys.Add(new("heater_bed.temperature", "Bed temp", "Bed"));
        keys.Add(new("heater_bed.target", "Bed target", "Bed"));
        keys.Add(new("heater_bed" + TempsSuffix, "Bed temp / target", "Bed"));
        keys.Add(new("moonraker.connected", "Moonraker status", "Status"));
        keys.Add(new(ChipTemperatureKey, "Display chip temp", "Status"));
        return keys;
    }
}
