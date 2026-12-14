using System.Text.Json.Nodes;

namespace Klippyface.Server.Services.Moonraker;

/// <summary>
/// The printer's latest state, flattened to data keys ("extruder.temperature",
/// "print_stats.info.current_layer"). Moonraker sends only changed fields, so
/// updates are merged here and nodes are sent what actually changed.
/// </summary>
public sealed class PrinterStateStore
{
    /// <summary>What nodes fire state:* triggers from; see <see cref="DisplayState"/>.</summary>
    public const string DisplayStateKey = "klippyface.state";

    /// <summary>True while the printer is working (see <see cref="IsActive"/>); nodes don't sleep their screens then.</summary>
    public const string ActiveKey = "klippyface.active";

    /// <summary>The active tool, "T0" for extruder, "T1" for extruder1…; from toolhead.extruder.</summary>
    public const string ToolKey = "klippyface.tool";

    /// <summary>The active tool's nozzle, so faces follow tool changes on multi-tool printers.</summary>
    public const string NozzleKey = "klippyface.nozzle";
    public const string NozzleTemperatureKey = NozzleKey + ".temperature";
    public const string NozzleTargetKey = NozzleKey + ".target";

    /// <summary>Filament the current (or last) print has used, in metres; Klipper only has millimetres.</summary>
    public const string UsedLengthKey = "klippyface.print.used_length";

    /// <summary>The same in grams, worked out from the active spool's diameter and density.</summary>
    public const string UsedWeightKey = "klippyface.print.used_weight";

    /// <summary>
    /// Time left in the current print, in seconds, rounded up to the minute; gone when
    /// nothing is printing. Three ways of working it out, each its own key: from the
    /// slicer's estimate, from progress so far, and the two blended (see <see cref="Remaining"/>).
    /// </summary>
    public const string RemainingKey = "klippyface.print.remaining";
    public const string RemainingSlicerKey = RemainingKey + "_slicer";
    public const string RemainingProgressKey = RemainingKey + "_progress";

    /// <summary>
    /// When the print will be done, by each of the same estimates: minutes after the
    /// server's local midnight today, so 1440 and up is tomorrow. Nodes don't know the time of day.
    /// </summary>
    public const string FinishKey = "klippyface.print.finish";
    public const string FinishSlicerKey = FinishKey + "_slicer";
    public const string FinishProgressKey = FinishKey + "_progress";

    /// <summary>
    /// The printing file's slicer metadata, set through <see cref="ReplaceSource"/>:
    /// "print_file.filename" and "print_file.estimated_time" (seconds).
    /// </summary>
    public const string PrintFileRoot = "print_file";

    /// <summary>Below this much progress, time so far says little about the time left.</summary>
    private const double MinProgressForEstimate = 0.01;

    private enum Estimate { Blended, Slicer, Progress }

    /// <summary>What a derived key is worked out from.</summary>
    private readonly record struct Inputs(IReadOnlyDictionary<string, JsonNode?> Values, bool ResultDismissed, DateTimeOffset Now);

    /// <summary>
    /// Keys the server works out itself. print_stats has no progress field in
    /// Klipper, but faces have always bound to "print_stats.progress"; it follows
    /// display_status (M73, falling back to the file position).
    /// </summary>
    private static readonly (string Key, Func<Inputs, JsonNode?> Compute)[] Derived =
    [
        ("print_stats.progress", i =>
            i.Values.GetValueOrDefault("display_status.progress") ?? i.Values.GetValueOrDefault("virtual_sdcard.progress")),
        (DisplayStateKey, i => DisplayState(i.Values, i.ResultDismissed)),
        (ActiveKey, i =>
            DisplayState(i.Values, i.ResultDismissed) is { } state ? JsonValue.Create(IsActive(state)) : null),
        (ToolKey, i => ToolIndex(ActiveExtruder(i.Values)) is { } tool ? JsonValue.Create($"T{tool}") : null),
        (NozzleTemperatureKey, i => i.Values.GetValueOrDefault($"{ActiveExtruder(i.Values)}.temperature")),
        (NozzleTargetKey, i => i.Values.GetValueOrDefault($"{ActiveExtruder(i.Values)}.target")),
        (UsedLengthKey, i => UsedMillimetres(i.Values) is { } mm ? JsonValue.Create(Math.Round(mm / 1000, 2)) : null),
        (UsedWeightKey, i => UsedGrams(i.Values) is { } grams ? JsonValue.Create(Math.Round(grams)) : null),
        // After print_stats.progress, which they read
        (RemainingKey, i => RemainingValue(i, Estimate.Blended)),
        (RemainingSlicerKey, i => RemainingValue(i, Estimate.Slicer)),
        (RemainingProgressKey, i => RemainingValue(i, Estimate.Progress)),
        (FinishKey, i => FinishValue(i, Estimate.Blended)),
        (FinishSlicerKey, i => FinishValue(i, Estimate.Slicer)),
        (FinishProgressKey, i => FinishValue(i, Estimate.Progress)),
    ];

    /// <summary>
    /// Seconds left while a print is running or paused; null otherwise, or when the
    /// estimate has nothing to go on yet. Slicer: its estimate less the time printed so
    /// far. Progress: time so far ÷ progress, less time so far; wild in the first
    /// percent, so not given until then. Blended: the slicer's early on, handing over to
    /// progress as the print goes (weighted by progress); either alone when only one is known.
    /// </summary>
    private static double? Remaining(IReadOnlyDictionary<string, JsonNode?> v, Estimate estimate)
    {
        if (Text(v, "print_stats.state") is not ("printing" or "paused")) return null;
        var elapsed = Math.Max(Number(v, "print_stats.print_duration"), 0);
        var progress = Math.Clamp(Number(v, "print_stats.progress"), 0, 1);

        double? fromProgress = progress >= MinProgressForEstimate && elapsed > 0
            ? elapsed / progress - elapsed
            : null;
        double? fromSlicer = Text(v, $"{PrintFileRoot}.filename") == Text(v, "print_stats.filename")
                             && Positive(v, $"{PrintFileRoot}.estimated_time") is { } total
            ? Math.Max(total - elapsed, 0)
            : null;

        return estimate switch
        {
            Estimate.Slicer => fromSlicer,
            Estimate.Progress => fromProgress,
            _ when fromSlicer is { } slicer && fromProgress is { } byProgress =>
                (1 - progress) * slicer + progress * byProgress,
            _ => fromSlicer ?? fromProgress,
        };
    }

    /// <summary>Rounded up to the whole minute, so nodes hear of it once a minute and "0 minutes" means done.</summary>
    private static double? RemainingMinuteSeconds(IReadOnlyDictionary<string, JsonNode?> v, Estimate estimate) =>
        Remaining(v, estimate) is { } seconds ? Math.Ceiling(seconds / 60) * 60 : null;

    private static JsonNode? RemainingValue(Inputs i, Estimate estimate) =>
        RemainingMinuteSeconds(i.Values, estimate) is { } seconds ? JsonValue.Create((long)seconds) : null;

    private static JsonNode? FinishValue(Inputs i, Estimate estimate)
    {
        if (RemainingMinuteSeconds(i.Values, estimate) is not { } seconds) return null;
        var finish = i.Now.AddSeconds(seconds);
        var days = (finish.Date - i.Now.Date).Days;
        return JsonValue.Create((long)(days * 1440 + finish.Hour * 60 + finish.Minute));
    }

    private static double? UsedMillimetres(IReadOnlyDictionary<string, JsonNode?> v) =>
        Positive(v, "print_stats.filament_used", orZero: true);

    /// <summary>Length × cross-section × density, for the active spool; null without a spool that has both.</summary>
    private static double? UsedGrams(IReadOnlyDictionary<string, JsonNode?> v)
    {
        if (UsedMillimetres(v) is not { } mm) return null;
        if (Positive(v, "spool.diameter") is not { } diameter) return null;
        if (Positive(v, "spool.density") is not { } density) return null;
        var cubicCentimetres = mm * Math.PI * (diameter / 2) * (diameter / 2) / 1000;
        return cubicCentimetres * density;
    }

    /// <summary>A number that is present and above zero (or zero too, with <paramref name="orZero"/>).</summary>
    private static double? Positive(IReadOnlyDictionary<string, JsonNode?> v, string key, bool orZero = false) =>
        v.GetValueOrDefault(key) is JsonValue value && value.TryGetValue<double>(out var number)
        && (number > 0 || (orZero && number == 0))
            ? number
            : null;

    /// <summary>
    /// The extruder in use. Single-extruder printers always report "extruder"; a
    /// toolchanger with no tool picked up reports "".
    /// </summary>
    private static string ActiveExtruder(IReadOnlyDictionary<string, JsonNode?> v) =>
        Text(v, "toolhead.extruder") ?? "extruder";

    /// <summary>0 for "extruder", n for "extruder&lt;n&gt;", null for anything else.</summary>
    public static int? ToolIndex(string extruder) =>
        extruder == "extruder" ? 0
        : extruder.StartsWith("extruder") && int.TryParse(extruder["extruder".Length..], out var n) && n > 0 ? n
        : null;

    /// <summary>Printing, paused, heating, busy or error; idle, complete and cancelled are resting.</summary>
    public static bool IsActive(string state) => state is "printing" or "paused" or "heating" or "busy" or "error";

    /// <summary>
    /// One state for faces, from several Klipper objects (first match wins):
    /// error (Klipper shut down, or the print failed), heating (printing, nothing
    /// extruded yet), printing, paused, heating (no print, but a heater is still
    /// warming up), complete/cancelled (until dismissed, see <see cref="TrackResultLocked"/>),
    /// busy (no print, but running G-code), idle.
    /// Null until Klipper has reported a print state.
    /// </summary>
    public static string? DisplayState(IReadOnlyDictionary<string, JsonNode?> v, bool resultDismissed = false)
    {
        var klippy = Text(v, "webhooks.state");
        var print = Text(v, "print_stats.state");
        var idle = Text(v, "idle_timeout.state");

        if (klippy is "shutdown" or "error" || print == "error") return "error";
        if (print is null) return null;

        return print switch
        {
            "printing" when Number(v, "print_stats.filament_used") <= 0 => "heating",
            "printing" => "printing",
            "paused" => "paused",
            _ when HeaterWarmingUp(v) => "heating",
            "complete" or "cancelled" when !resultDismissed && idle != "Idle" => print,
            _ when idle == "Printing" => "busy",
            _ => "idle",
        };
    }

    /// <summary>How far below its target a heater must be to count as warming up; Klipper's M109/M190 wait to within 1°C.</summary>
    private const double HeatingMargin = 2;

    /// <summary>The bed or an extruder has a target and is more than <see cref="HeatingMargin"/> below it.</summary>
    private static bool HeaterWarmingUp(IReadOnlyDictionary<string, JsonNode?> v)
    {
        foreach (var key in v.Keys)
        {
            if (!key.EndsWith(".target")) continue;
            var heater = key[..^".target".Length];
            if (heater != "heater_bed" && !heater.StartsWith("extruder")) continue;

            var target = Number(v, key);
            if (target > 0 && Number(v, $"{heater}.temperature") < target - HeatingMargin) return true;
        }
        return false;
    }

    private static string? Text(IReadOnlyDictionary<string, JsonNode?> v, string key) =>
        v.GetValueOrDefault(key) is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static double Number(IReadOnlyDictionary<string, JsonNode?> v, string key) =>
        v.GetValueOrDefault(key) is JsonValue value && value.TryGetValue<double>(out var n) ? n : 0;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, JsonNode?> _values = new();
    private readonly TimeProvider _time;

    /// <param name="time">The clock finish times are worked out from, in its local time zone</param>
    public PrinterStateStore(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
    }

    // The print_stats.state the dismissed flag belongs to; a new state starts undismissed
    private string? _resultState;
    private bool _resultDismissed;

    /// <summary>
    /// Replace everything with a full status (a subscribe reply). Returns every
    /// key whose value differs from before, including keys that went away (null).
    /// </summary>
    public IReadOnlyDictionary<string, JsonNode?> Replace(JsonObject status)
    {
        var incoming = new Dictionary<string, JsonNode?>();
        Flatten(status, null, incoming);

        lock (_lock)
        {
            var changes = new Dictionary<string, JsonNode?>();
            foreach (var key in _values.Keys.Except(incoming.Keys).ToList())
            {
                if (IsDerived(key) || IsOtherSource(key)) continue;
                _values.Remove(key);
                changes[key] = null;
            }
            foreach (var (key, value) in incoming)
                SetLocked(key, value, changes);
            UpdateDerivedLocked(changes);
            return changes;
        }
    }

    /// <summary>
    /// Set every key under <paramref name="root"/> ("spool" → "spool.name", ...) from
    /// somewhere other than Klipper's objects, e.g. Spoolman. Keys under it that
    /// aren't in <paramref name="values"/> go away; a Klipper resubscribe leaves them be.
    /// </summary>
    public IReadOnlyDictionary<string, JsonNode?> ReplaceSource(string root, JsonObject? values)
    {
        var incoming = new Dictionary<string, JsonNode?>();
        Flatten(new JsonObject { [root] = values?.DeepClone() ?? new JsonObject() }, null, incoming);
        var prefix = root + ".";

        lock (_lock)
        {
            _otherSources.Add(prefix);
            var changes = new Dictionary<string, JsonNode?>();
            foreach (var key in _values.Keys.Where(k => k.StartsWith(prefix) && !incoming.ContainsKey(k)).ToList())
            {
                _values.Remove(key);
                changes[key] = null;
            }
            foreach (var (key, value) in incoming)
                SetLocked(key, value, changes);
            UpdateDerivedLocked(changes);
            return changes;
        }
    }

    /// <summary>Merge a notify_status_update. Returns the keys that changed.</summary>
    public IReadOnlyDictionary<string, JsonNode?> Apply(JsonObject update)
    {
        var incoming = new Dictionary<string, JsonNode?>();
        Flatten(update, null, incoming);

        lock (_lock)
        {
            var changes = new Dictionary<string, JsonNode?>();
            foreach (var (key, value) in incoming)
                SetLocked(key, value, changes);
            UpdateDerivedLocked(changes);
            return changes;
        }
    }

    /// <summary>Current values for these keys; keys the printer doesn't have are left out.</summary>
    public Dictionary<string, JsonNode?> Snapshot(IEnumerable<string> keys)
    {
        lock (_lock)
        {
            var result = new Dictionary<string, JsonNode?>();
            foreach (var key in keys)
            {
                if (_values.TryGetValue(key, out var value))
                    result[key] = value?.DeepClone();
            }
            return result;
        }
    }

    public Dictionary<string, JsonNode?> All()
    {
        lock (_lock) return _values.ToDictionary(kv => kv.Key, kv => kv.Value?.DeepClone());
    }

    public void Clear()
    {
        lock (_lock) _values.Clear();
    }

    private void SetLocked(string key, JsonNode? value, Dictionary<string, JsonNode?> changes)
    {
        if (_values.TryGetValue(key, out var old) && JsonNode.DeepEquals(old, value)) return;
        _values[key] = value?.DeepClone();
        changes[key] = value?.DeepClone();
    }

    /// <summary>
    /// Klipper keeps complete/cancelled until the next print or "clear file". The
    /// result is dismissed when idle_timeout goes Idle or the motors are turned off
    /// afterwards, and stays dismissed through later homing or moves.
    /// </summary>
    private void TrackResultLocked(Dictionary<string, JsonNode?> changes)
    {
        var print = Text(_values, "print_stats.state");
        var newResult = print != _resultState;
        if (newResult)
        {
            _resultState = print;
            _resultDismissed = false;
        }
        if (print is not ("complete" or "cancelled")) return;

        // An M84 in the end G-code can arrive with the result; that isn't a dismissal
        var motorsOff = !newResult && changes.TryGetValue("toolhead.homed_axes", out var homed)
            && homed is JsonValue axes && axes.TryGetValue<string>(out var text) && text == "";
        if (motorsOff || Text(_values, "idle_timeout.state") == "Idle") _resultDismissed = true;
    }

    private void UpdateDerivedLocked(Dictionary<string, JsonNode?> changes)
    {
        TrackResultLocked(changes);
        var inputs = new Inputs(_values, _resultDismissed, _time.GetLocalNow());
        foreach (var (key, compute) in Derived)
        {
            var value = compute(inputs);
            if (value is null)
            {
                if (_values.Remove(key)) changes[key] = null;
                continue;
            }
            SetLocked(key, value, changes);
        }
    }

    private static bool IsDerived(string key) => Derived.Any(d => d.Key == key);

    // Key prefixes set through ReplaceSource ("spool.")
    private readonly HashSet<string> _otherSources = [];

    private bool IsOtherSource(string key) => _otherSources.Any(key.StartsWith);

    /// <summary>{"print_stats": {"info": {"current_layer": 3}}} → "print_stats.info.current_layer": 3. Arrays stay whole.</summary>
    private static void Flatten(JsonObject obj, string? prefix, Dictionary<string, JsonNode?> into)
    {
        foreach (var (name, value) in obj)
        {
            var key = prefix is null ? name : $"{prefix}.{name}";
            if (value is JsonObject child)
                Flatten(child, key, into);
            else
                into[key] = value;
        }
    }
}
