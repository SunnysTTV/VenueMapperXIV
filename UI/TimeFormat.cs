using System;
using System.Globalization;

namespace VenueMapper.UI;

public enum ClockMode { Auto, H12, H24 }

public enum TimeZoneMode { Server, Local, Both }

public static class TimeFormat
{
    public static ClockMode Clock = ClockMode.Auto;
    public static TimeZoneMode Zone = TimeZoneMode.Server;
    public static bool ShowRelative = true;
    public static Func<DateTime>? NowOverride;

    private static bool? windows12h;

    private static DateTime UtcNow => NowOverride?.Invoke() ?? DateTime.UtcNow;

    public static void Apply(Configuration config)
    {
        Clock = config.TimeClock;
        Zone = config.TimeZoneDisplay;
        ShowRelative = config.RelativeTimes;
    }

    public static bool Uses12h => Clock switch
    {
        ClockMode.H12 => true,
        ClockMode.H24 => false,
        _ => WindowsUses12h() ?? !string.Equals(Lang.Culture.TwoLetterISOLanguageName, "de", StringComparison.OrdinalIgnoreCase),
    };

    private static bool? WindowsUses12h()
    {
        if (windows12h.HasValue) return windows12h;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\International");
            if (key?.GetValue("iTime") is string iTime)
                windows12h = iTime.Trim() == "0";
            else if (key?.GetValue("sShortTime") is string pattern && pattern.Length > 0)
                windows12h = !pattern.Contains('H');
        }
        catch
        {
            windows12h = null;
        }
        return windows12h;
    }

    public static void ResetWindowsCache() => windows12h = null;

    private static DateTime AsUtc(DateTime time)
        => time.Kind == DateTimeKind.Local ? time.ToUniversalTime() : DateTime.SpecifyKind(time, DateTimeKind.Utc);

    private static DateTime ToLocal(DateTime utc) => AsUtc(utc).ToLocalTime();

    public static string Clock12Or24(DateTime time)
    {
        if (!Uses12h) return time.ToString("HH:mm", CultureInfo.InvariantCulture);
        return time.ToString(time.Minute == 0 ? "h tt" : "h:mm tt", CultureInfo.InvariantCulture);
    }

    public static string Time(DateTime utc)
    {
        var server = AsUtc(utc);
        return Zone switch
        {
            TimeZoneMode.Local => $"{Clock12Or24(ToLocal(server))} LT",
            TimeZoneMode.Both => $"{Clock12Or24(server)} ST · {Clock12Or24(ToLocal(server))} LT",
            _ => $"{Clock12Or24(server)} ST",
        };
    }

    public static DateTime DayOf(DateTime utc) => Zone == TimeZoneMode.Local ? ToLocal(utc) : AsUtc(utc);

    public static string Day(DateTime utc, string format) => DayOf(utc).ToString(format, Lang.Culture);

    public static string DayAndTime(DateTime utc, string dayFormat = "ddd, MMM d", string separator = " · ")
        => $"{Day(utc, dayFormat)}{separator}{Time(utc)}";

    public static string? Relative(DateTime utc, double withinHours = 12)
    {
        if (!ShowRelative) return null;
        var delta = AsUtc(utc) - UtcNow;
        var minutes = (int)Math.Round(delta.TotalMinutes);
        if (Math.Abs(delta.TotalHours) > withinHours) return null;
        if (Math.Abs(minutes) < 1) return Lang.RelNow;
        if (minutes > 0)
            return minutes < 60 ? Lang.RelInMinutes(minutes) : Lang.RelInHours(HoursText(minutes));
        return -minutes < 60 ? Lang.RelAgoMinutes(-minutes) : Lang.RelAgoHours(HoursText(-minutes));
    }

    private static string HoursText(int minutes)
    {
        var hours = minutes / 60.0;
        return hours < 10 && minutes % 60 >= 15 ? hours.ToString("0.#", Lang.Culture) : Math.Round(hours).ToString(Lang.Culture);
    }

    public static string TimeWithRelative(DateTime utc)
        => Relative(utc) is { } rel ? $"{Time(utc)} ({rel})" : Time(utc);
}
