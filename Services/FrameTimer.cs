using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Dalamud.Plugin.Services;

namespace VenueMapper.Services;

public static class FrameTimer
{
#if DEBUG
    public const double SlowFrameMs = 25;
#else
    public const double SlowFrameMs = 50;
#endif
    private static readonly TimeSpan LogCooldown = TimeSpan.FromSeconds(10);

    private static readonly List<(string Name, long Ticks)> Segments = new(8);
    private static readonly List<(string Name, long Ticks)> Windows = new(8);
    private static readonly List<string> Notes = new(4);
    private static long frameStart;
    private static long segmentStart;
    private static long windowStart;
    private static DateTime lastLog = DateTime.MinValue;

    public static string LastSlowFrame { get; private set; } = string.Empty;

    private static readonly Dictionary<string, (long Ticks, int Count)> Details = new();

    public static long Now => Stopwatch.GetTimestamp();

    [Conditional("DEBUG")]
    public static void Detail(string name, long since)
    {
        var ticks = Stopwatch.GetTimestamp() - since;
        Details[name] = Details.TryGetValue(name, out var d) ? (d.Ticks + ticks, d.Count + 1) : (ticks, 1);
    }

    public static void Begin()
    {
        frameStart = segmentStart = Stopwatch.GetTimestamp();
        Segments.Clear();
        Windows.Clear();
        Notes.Clear();
        Details.Clear();
    }

    public static void Note(string text)
    {
        if (Notes.Count < 8) Notes.Add(text);
    }

    [Conditional("DEBUG")]
    public static void DebugNote(string text) => Note(text);

    public static void Mark(string segment)
    {
        var now = Stopwatch.GetTimestamp();
        Segments.Add((segment, now - segmentStart));
        segmentStart = now;
    }

    public static void WindowStart() => windowStart = Stopwatch.GetTimestamp();

    public static void WindowEnd(string windowName)
    {
        if (windowStart == 0) return;
        var name = windowName;
        var cut = name.IndexOf("##", StringComparison.Ordinal);
        if (cut >= 0) name = name[..cut];
        Windows.Add((name.Length > 0 ? name : "window", Stopwatch.GetTimestamp() - windowStart));
        windowStart = 0;
    }

    public static void End(string rest, IPluginLog log)
    {
        var now = Stopwatch.GetTimestamp();
        Segments.Add((rest, now - segmentStart));
        var total = Ms(now - frameStart);
        if (total < SlowFrameMs || DateTime.UtcNow - lastLog < LogCooldown) return;
        lastLog = DateTime.UtcNow;
        var parts = string.Join(", ", Segments.Where(s => Ms(s.Ticks) >= 1).Select(s => $"{s.Name} {Ms(s.Ticks):0}"));
        var windows = string.Join(", ", Windows.OrderByDescending(w => w.Ticks).Select(w => $"{w.Name} {Ms(w.Ticks):0}"));
        var notes = Notes.Count > 0 ? $" | {string.Join(", ", Notes)}" : string.Empty;
        var details = Details.Count > 0
            ? " | detail: " + string.Join(", ", Details.OrderByDescending(d => d.Value.Ticks)
                .Select(d => $"{d.Key} {Ms(d.Value.Ticks):0.0}{(d.Value.Count > 1 ? $" ({d.Value.Count}x)" : string.Empty)}"))
            : string.Empty;
        LastSlowFrame = $"{DateTime.Now:HH:mm:ss} {total:0} ms: {parts}{(windows.Length > 0 ? $" | windows: {windows}" : string.Empty)}{notes}{details}";
        log.Debug($"[VenueMapper] Slow frame {LastSlowFrame}");
    }

    public const double SlowUpdateMs = 30;
    private static readonly List<(string Name, long Ticks)> UpdateSegments = new(12);
    private static long updateStart;
    private static long updateSegmentStart;
    private static DateTime lastUpdateLog = DateTime.MinValue;

    public static string LastSlowUpdate { get; private set; } = string.Empty;

    public static void UpdateBegin()
    {
        updateStart = updateSegmentStart = Stopwatch.GetTimestamp();
        UpdateSegments.Clear();
    }

    public static void UpdateMark(string segment)
    {
        var now = Stopwatch.GetTimestamp();
        UpdateSegments.Add((segment, now - updateSegmentStart));
        updateSegmentStart = now;
    }

    public static void UpdateEnd(string rest, IPluginLog log)
    {
        var now = Stopwatch.GetTimestamp();
        UpdateSegments.Add((rest, now - updateSegmentStart));
        var total = Ms(now - updateStart);
        if (total < SlowUpdateMs || DateTime.UtcNow - lastUpdateLog < LogCooldown) return;
        lastUpdateLog = DateTime.UtcNow;
        var parts = string.Join(", ", UpdateSegments.Where(s => Ms(s.Ticks) >= 1).Select(s => $"{s.Name} {Ms(s.Ticks):0}"));
        LastSlowUpdate = $"{DateTime.Now:HH:mm:ss} {total:0} ms: {parts}";
        log.Debug($"[VenueMapper] Slow update {LastSlowUpdate}");
    }

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
}
