using System;
using System.Net;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using VenueMapper.UI;

namespace VenueMapper.Services;

public class XivVenuesService : IDisposable
{
    private const string ListUrl = "https://api.ffxivvenues.com/v1.0/venue";
    private const int CacheTtlMinutes = 30;

    private readonly HttpClient http;
    private readonly IPluginLog log;
    private readonly string cacheFilePath;
    private readonly CancellationTokenSource cts = new();

    private volatile Dictionary<string, ScheduleInfo?> scheduleById = new();
    private volatile Dictionary<string, string?> bannerById = new();

    private DateTime lastFetch = DateTime.MinValue;
    private DateTime retryAt = DateTime.MinValue;
    private int fetching;

    public XivVenuesService(IPluginLog log, string configDirectory)
    {
        this.log = log;
        http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All });
        http.Timeout = TimeSpan.FromSeconds(20);

        Directory.CreateDirectory(configDirectory);
        cacheFilePath = Path.Combine(configDirectory, "xivvenues_cache.json");
        LoadFromDisk();
    }

    public ScheduleInfo? GetSchedule(string venueId)
    {
        if (string.IsNullOrEmpty(venueId)) return null;
        scheduleById.TryGetValue(venueId, out var info);
        return info;
    }

    public string? GetBannerUri(string venueId)
    {
        if (string.IsNullOrEmpty(venueId)) return null;
        bannerById.TryGetValue(venueId, out var uri);
        return uri;
    }

    public void RequestSchedule(string venueId = "")
    {
        if (cts.IsCancellationRequested) return;
        if ((DateTime.UtcNow - lastFetch).TotalMinutes < CacheTtlMinutes || DateTime.UtcNow < retryAt) return;
        if (Interlocked.CompareExchange(ref fetching, 1, 0) != 0) return;
        _ = FetchAllAsync();
    }

    private void LoadFromDisk()
    {
        try
        {
            if (!File.Exists(cacheFilePath)) return;

            var json = File.ReadAllText(cacheFilePath);
            var disk = JsonConvert.DeserializeObject<DiskCache>(json);
            if (disk == null) return;

            scheduleById = disk.Schedules ?? new();
            bannerById = disk.Banners ?? new();
            lastFetch = disk.FetchedAt.Kind == DateTimeKind.Local ? disk.FetchedAt.ToUniversalTime() : disk.FetchedAt;
            log.Debug($"[XIVVenues] Loaded {scheduleById.Count} schedules / {bannerById.Count} banners from disk cache (fetched {lastFetch:u})");
        }
        catch (Exception ex)
        {
            log.Debug($"[XIVVenues] Disk cache load failed: {ex.Message}");
        }
    }

    private void SaveToDisk()
    {
        try
        {
            var disk = new DiskCache { FetchedAt = lastFetch, Schedules = scheduleById, Banners = bannerById };
            SafeFile.WriteAllText(cacheFilePath, JsonConvert.SerializeObject(disk));
        }
        catch (Exception ex)
        {
            log.Debug($"[XIVVenues] Disk cache save failed: {ex.Message}");
        }
    }

    private async Task FetchAllAsync()
    {
        try
        {
            log.Debug("[XIVVenues] Fetching full venue list");
            using var response = await http.GetAsync(ListUrl, cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                log.Warning($"[XIVVenues] list fetch: HTTP {response.StatusCode}");
                if ((int)response.StatusCode == 429 || response.Headers.RetryAfter != null)
                {
                    var wait = PartakeApiService.RetryAfter(response.Headers.RetryAfter, DateTimeOffset.UtcNow);
                    if (response.Headers.RetryAfter == null && wait < TimeSpan.FromMinutes(CacheTtlMinutes))
                        wait = TimeSpan.FromMinutes(CacheTtlMinutes);
                    retryAt = DateTime.UtcNow + wait;
                    log.Warning($"[XIVVenues] Rate limited, waiting {wait.TotalMinutes:0.#} min");
                }

                lastFetch = DateTime.UtcNow;
                return;
            }

            var json = await response.Content.ReadAsStringAsync(cts.Token);
            using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None };
            var arr = JArray.Load(reader);

            var newSchedules = new Dictionary<string, ScheduleInfo?>();
            var newBanners = new Dictionary<string, string?>();

            foreach (var venue in arr)
            {
                var id = venue["id"]?.Value<string>();
                if (string.IsNullOrEmpty(id)) continue;

                var bannerUri = venue["bannerUri"]?.Value<string>();
                if (!string.IsNullOrEmpty(bannerUri))
                    newBanners[id] = bannerUri;

                var resolution = venue["resolution"];

                if (resolution == null || resolution.Type != JTokenType.Object) continue;

                newSchedules[id] = new ScheduleInfo
                {
                    IsNowAtFetch = resolution["isNow"]?.Value<bool>() ?? false,
                    NextStart = ParseUtc(resolution["start"]),
                    NextEnd = ParseUtc(resolution["end"]),
                };
            }

            scheduleById = newSchedules;
            bannerById = newBanners;
            lastFetch = DateTime.UtcNow;
            SaveToDisk();
            log.Information($"[XIVVenues] Loaded {newSchedules.Count} schedules / {newBanners.Count} banners from {arr.Count} venues");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            log.Debug($"[XIVVenues] List fetch failed: {ex.Message}");

            lastFetch = DateTime.UtcNow;
        }
        finally
        {
            Interlocked.Exchange(ref fetching, 0);
        }
    }

    private static DateTime? ParseUtc(JToken? token)
    {
        var raw = token?.Type == JTokenType.String ? token.Value<string>() : null;
        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto)
            ? dto.UtcDateTime
            : null;
    }

    public void Dispose()
    {
        cts.Cancel();
        http.Dispose();
    }

    private class DiskCache
    {
        public DateTime FetchedAt { get; set; }
        public Dictionary<string, ScheduleInfo?>? Schedules { get; set; }
        public Dictionary<string, string?>? Banners { get; set; }
    }

    public class ScheduleInfo
    {
        [JsonProperty("IsOpenNow")]
        public bool IsNowAtFetch { get; set; }
        public DateTime? NextStart { get; set; }
        public DateTime? NextEnd { get; set; }

        [JsonIgnore]
        public bool IsOpenNow
        {
            get
            {
                if (NextStart is { } start && NextEnd is { } end)
                {
                    var now = DateTime.UtcNow;
                    return start <= now && now < end;
                }
                return IsNowAtFetch;
            }
        }

        public string GetStatusText()
        {
            if (IsOpenNow) return Lang.StatusOpenNow;
            if (NextStart == null) return "";
            var diff = NextStart.Value - DateTime.UtcNow;
            if (diff.TotalSeconds < 0) return "";
            if (diff.TotalMinutes < 60) return Lang.StatusOpensInMin((int)diff.TotalMinutes);
            if (diff.TotalHours < 24)   return Lang.StatusOpensInHours((int)diff.TotalHours);
            return Lang.StatusOpensInDays((int)diff.TotalDays);
        }
    }
}
