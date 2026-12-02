using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;
using VenueMapper.Models;

namespace VenueMapper.Services;

public enum SeasonDecoMode { Auto, Off, Choose }

public sealed class SeasonService
{
    public const int FormatVersion = 1;

    public static readonly string[] Effects = ["snow", "bats", "sparks", "hearts", "petals", "eggs", "confetti", "fireflies"];

    private const int MaxFileBytes = 65536;
    private const int MaxSeasons = 64;

    private readonly IPluginLog log;

    private readonly List<Season> seasons;
    private DateTime lastDay;
    private SeasonDecoMode lastMode;
    private string? lastTheme;
    private List<Season>? lastList;
    private Season? cached;

    public SeasonService(IPluginLog log, string bundledPath)
    {
        this.log = log;
        seasons = TryRead(bundledPath) ?? new List<Season>();
    }

    public IReadOnlyList<Season> All => seasons;

    private List<Season>? TryRead(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > MaxFileBytes) return null;
            return Parse(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            log.Debug($"[Seasons] Could not read {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    public static List<Season>? Parse(string json)
    {
        try
        {
            var file = JsonConvert.DeserializeObject<SeasonFile>(json, new JsonSerializerSettings { MaxDepth = 8, TypeNameHandling = TypeNameHandling.None });
            if (file == null || file.Version != FormatVersion) return null;
            return file.Seasons
                .Where(s => s != null && !string.IsNullOrWhiteSpace(s.Id) && s.Id.Length <= 32 && Effects.Contains(s.Effect))
                .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .Take(MaxSeasons)
                .ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Season? Resolve(SeasonDecoMode mode, string? theme, DateTime localNow)
    {
        var list = seasons;
        if (ReferenceEquals(lastList, list) && lastDay == localNow.Date && lastMode == mode && lastTheme == theme)
            return cached;
        cached = mode switch
        {
            SeasonDecoMode.Off => null,
            SeasonDecoMode.Choose => list.FirstOrDefault(s => string.Equals(s.Id, theme, StringComparison.OrdinalIgnoreCase)) ?? ActiveOn(list, localNow),
            _ => ActiveOn(list, localNow),
        };
        lastList = list;
        lastDay = localNow.Date;
        lastMode = mode;
        lastTheme = theme;
        return cached;
    }

    public static Season? ActiveOn(IEnumerable<Season> list, DateTime localDate)
        => list.Where(s => IsActive(s, localDate)).OrderByDescending(s => s.Priority).FirstOrDefault();

    public static bool IsActive(Season season, DateTime localDate)
    {
        if (season.Since is { } since && localDate.Year - since <= 0) return false;
        string? from = season.From, to = season.To;
        if (season.Dates is { Count: > 0 } dates)
        {
            if (!dates.TryGetValue(localDate.Year.ToString(), out var range)) return false;
            from = range.From;
            to = range.To;
        }
        if (ParseDay(from) is not { } start || ParseDay(to) is not { } end) return false;
        var today = localDate.Month * 100 + localDate.Day;
        return start <= end ? today >= start && today <= end : today >= start || today <= end;
    }

    public static int BirthdayAge(Season season, DateTime localDate)
        => season.Since is { } since ? localDate.Year - since : 0;

    private static int? ParseDay(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Trim().Split('-');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var month) || !int.TryParse(parts[1], out var day)) return null;
        if (month is < 1 or > 12 || day is < 1 or > 31) return null;
        return month * 100 + day;
    }
}
