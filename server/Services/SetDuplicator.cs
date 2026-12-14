using Microsoft.EntityFrameworkCore;
using Klippyface.Server.Data;
using Klippyface.Server.Models;

namespace Klippyface.Server.Services;

/// <summary>Copies a set, frames and elements and all, into the same group.</summary>
public static class SetDuplicator
{
    /// <summary>
    /// The copy sits straight after the original and is named after it: "Blink copy",
    /// then "Blink copy 2". Null when there is no such set.
    /// </summary>
    public static async Task<Set?> DuplicateAsync(KlippyfaceDbContext db, string setId)
    {
        var source = await db.Sets
            .AsNoTracking()
            .Include(s => s.Frames.OrderBy(f => f.SortOrder))
                .ThenInclude(f => f.Elements.OrderBy(e => e.SortOrder))
            .FirstOrDefaultAsync(s => s.Id == setId);
        if (source is null) return null;

        var siblings = await db.Sets.Where(s => s.GroupId == source.GroupId).ToListAsync();
        // Make room straight after the original
        foreach (var later in siblings.Where(s => s.SortOrder > source.SortOrder))
            later.SortOrder++;

        var copy = new Set
        {
            GroupId = source.GroupId,
            Label = CopyLabel(source.Label, siblings.Select(s => s.Label)),
            Description = source.Description,
            SortOrder = source.SortOrder + 1,
            LoopCount = source.LoopCount,
            FrameTime = source.FrameTime,
        };
        foreach (var frame in source.Frames)
        {
            var frameCopy = new Frame { SortOrder = frame.SortOrder, DurationMs = frame.DurationMs, BgColor = frame.BgColor };
            foreach (var element in frame.Elements)
            {
                frameCopy.Elements.Add(new FrameElement
                {
                    SortOrder = element.SortOrder,
                    Type = element.Type,
                    Value = element.Value,
                    Label = element.Label,
                    Color = element.Color,
                    ColorKey = element.ColorKey,
                    X = element.X,
                    Y = element.Y,
                    Size = element.Size,
                    Width = element.Width,
                    Height = element.Height,
                    BarConfig = element.BarConfig,
                    Format = element.Format,
                });
            }
            copy.Frames.Add(frameCopy);
        }
        db.Sets.Add(copy);
        await db.SaveChangesAsync();
        return copy;
    }

    /// <summary>"Blink" → "Blink copy"; a copy of a copy is numbered instead of stacking "copy copy".</summary>
    public static string CopyLabel(string label, IEnumerable<string> taken)
    {
        var names = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stem = label.Trim();
        // "Blink copy 2" and "Blink copy" both start again from "Blink"
        var marker = stem.LastIndexOf(" copy", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0)
        {
            var tail = stem[(marker + " copy".Length)..].Trim();
            if (tail.Length == 0 || int.TryParse(tail, out _)) stem = stem[..marker];
        }
        if (stem.Length == 0) stem = "Untitled set";

        var candidate = $"{stem} copy";
        for (var n = 2; names.Contains(candidate); n++)
            candidate = $"{stem} copy {n}";
        return candidate;
    }
}
