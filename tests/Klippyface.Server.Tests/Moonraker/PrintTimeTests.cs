using System.Text.Json.Nodes;
using Klippyface.Server.Services.Moonraker;
using Microsoft.Extensions.Time.Testing;

namespace Klippyface.Server.Tests.Moonraker;

/// <summary>Time left and done-at, by the slicer's estimate, by progress, and blended.</summary>
public class PrintTimeTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero));
    private readonly PrinterStateStore _store;

    public PrintTimeTests()
    {
        _time.SetLocalTimeZone(TimeZoneInfo.Utc);
        _store = new PrinterStateStore(_time);
    }

    /// <summary>10 minutes in, a quarter done, and the slicer said 50 minutes.</summary>
    private void Printing(string state = "printing", double elapsed = 600, double progress = 0.25,
                          string slicedFile = "benchy.gcode", double estimate = 3000)
    {
        _store.Replace(new JsonObject
        {
            ["print_stats"] = new JsonObject
            {
                ["state"] = state, ["filename"] = "benchy.gcode", ["print_duration"] = elapsed, ["filament_used"] = 100,
            },
            ["display_status"] = new JsonObject { ["progress"] = progress },
        });

        _store.ReplaceSource(PrinterStateStore.PrintFileRoot,
            new JsonObject { ["filename"] = slicedFile, ["estimated_time"] = estimate });
    }

    [Fact]
    public void Each_estimate_gives_the_time_left_rounded_up_to_the_minute()
    {
        Printing();

        // Slicer: 50 minutes less the 10 printed
        Assert.Equal(2400, Value(PrinterStateStore.RemainingSlicerKey));
        // Progress: 10 minutes for a quarter, so 30 more
        Assert.Equal(1800, Value(PrinterStateStore.RemainingProgressKey));
        // Blended, a quarter of the way to progress: 0.75 × 40 + 0.25 × 30 = 37.5, rounded up to 38 minutes
        Assert.Equal(38 * 60, Value(PrinterStateStore.RemainingKey));
    }

    [Fact]
    public void Done_at_is_minutes_past_local_midnight()
    {
        Printing();

        Assert.Equal(10 * 60 + 40, Value(PrinterStateStore.FinishSlicerKey));
        Assert.Equal(10 * 60 + 30, Value(PrinterStateStore.FinishProgressKey));
        Assert.Equal(10 * 60 + 38, Value(PrinterStateStore.FinishKey));
    }

    [Fact]
    public void Done_at_tomorrow_counts_on_past_1440()
    {
        _time.SetUtcNow(new DateTimeOffset(2026, 12, 14, 23, 30, 0, TimeSpan.Zero));
        Printing();

        // 23:30 and 40 minutes more is 00:10 tomorrow
        Assert.Equal(1440 + 10, Value(PrinterStateStore.FinishSlicerKey));
    }

    [Fact]
    public void A_slicer_estimate_for_another_file_isnt_used()
    {
        Printing(slicedFile: "last_print.gcode");

        Assert.Null(Find(PrinterStateStore.RemainingSlicerKey));
        // Blended falls back to progress alone
        Assert.Equal(1800, Value(PrinterStateStore.RemainingKey));
    }

    [Fact]
    public void Progress_says_nothing_in_the_first_percent()
    {
        Printing(elapsed: 5, progress: 0.001);

        Assert.Null(Find(PrinterStateStore.RemainingProgressKey));
        Assert.Null(Find(PrinterStateStore.FinishProgressKey));
        // Blended falls back to the slicer: 2995 s is 50 minutes rounded up
        Assert.Equal(3000, Value(PrinterStateStore.RemainingKey));
    }

    [Fact]
    public void A_print_running_over_the_slicer_estimate_has_none_of_it_left()
    {
        Printing(elapsed: 3600, progress: 0.9);

        Assert.Equal(0, Value(PrinterStateStore.RemainingSlicerKey));
    }

    [Fact]
    public void A_paused_print_still_has_time_left()
    {
        Printing(state: "paused");

        Assert.Equal(38 * 60, Value(PrinterStateStore.RemainingKey));
    }

    [Theory]
    [InlineData("complete")]
    [InlineData("cancelled")]
    [InlineData("standby")]
    public void Nothing_is_left_when_nothing_is_printing(string state)
    {
        Printing();
        var changes = _store.Apply(Json($$$"""{"print_stats": {"state": "{{{state}}}"}}"""));

        foreach (var key in new[]
                 {
                     PrinterStateStore.RemainingKey, PrinterStateStore.RemainingSlicerKey, PrinterStateStore.RemainingProgressKey,
                     PrinterStateStore.FinishKey, PrinterStateStore.FinishSlicerKey, PrinterStateStore.FinishProgressKey,
                 })
        {
            Assert.Null(Find(key));
            Assert.True(changes.ContainsKey(key) && changes[key] is null, $"{key} should go away");
        }
    }

    [Fact]
    public void The_time_left_only_changes_when_its_minute_does()
    {
        Printing(elapsed: 600, progress: 0.25, estimate: 3000);

        // 20 seconds more printing, a little more progress: still 40 minutes by the slicer
        var changes = _store.Apply(Json("""{"print_stats": {"print_duration": 620}}"""));

        Assert.False(changes.ContainsKey(PrinterStateStore.RemainingSlicerKey));
    }

    private long Value(string key) => Find(key)!.GetValue<long>();

    private JsonNode? Find(string key) => _store.All().GetValueOrDefault(key);

    private static JsonObject Json(string text) => JsonNode.Parse(text)!.AsObject();
}
