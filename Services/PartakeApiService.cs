using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using VenueMapper.Models;

namespace VenueMapper.Services;

public class PartakeApiService : IDisposable
{
    private const string Endpoint = "https://api.partake.gg/";
    private const int TeamsPerRequest = 10;
    private static readonly TimeSpan SuccessTtl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RateLimitDefault = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RateLimitMax = TimeSpan.FromHours(1);
    private static readonly TimeSpan RefetchAfterEnd = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MinRefetch = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CoalesceWindow = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan GatherDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan IconRetryAfter = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan NoEndGrace = TimeSpan.FromHours(3);

    private const string EventFields = "id title location description startsAt endsAt attendeeCount tags team { id name iconUrl }";

    private readonly HttpClient http;
    private readonly IPluginLog log;
    private readonly CancellationTokenSource cts = new();

    private readonly ConcurrentDictionary<int, List<VenueEvent>> eventsByTeam = new();
    private readonly ConcurrentDictionary<int, (List<VenueEvent> Shown, DateTime Until)> shownByTeam = new();
    private readonly ConcurrentDictionary<int, DateTime> nextFetchAt = new();
    private readonly ConcurrentDictionary<int, string?> errorByTeam = new();
    private readonly ConcurrentDictionary<int, bool> fetching = new();
    private readonly ConcurrentDictionary<int, bool> wanted = new();
    private readonly ConcurrentDictionary<int, string?> iconUrlByTeam = new();
    private readonly ConcurrentDictionary<int, DateTime> nextIconFetchAt = new();
    private readonly ConcurrentDictionary<int, bool> fetchingIcon = new();
    private int batchRunning;
    private DateTime rateLimitedUntil = DateTime.MinValue;

    public bool IsLoading(int teamId)
        => fetching.ContainsKey(teamId)
        || (wanted.ContainsKey(teamId) && !eventsByTeam.ContainsKey(teamId) && !errorByTeam.ContainsKey(teamId));
    public bool HasLoaded(int teamId) => eventsByTeam.ContainsKey(teamId);
    public string? GetError(int teamId) => errorByTeam.GetValueOrDefault(teamId);
    public string? GetTeamIconUrl(int teamId) => iconUrlByTeam.GetValueOrDefault(teamId);
    public bool IsRateLimited => DateTime.UtcNow < rateLimitedUntil;

    public PartakeApiService(IPluginLog log)
    {
        this.log = log;
        http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20) };
        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        http.DefaultRequestHeaders.Add("User-Agent", $"VenueMapper-Dalamud/{ver?.Major}.{ver?.Minor}.{ver?.Build}");
    }

    public List<VenueEvent> GetEvents(int teamId)
    {
        var now = DateTime.UtcNow;
        if (shownByTeam.TryGetValue(teamId, out var cached) && now < cached.Until) return cached.Shown;
        if (!eventsByTeam.TryGetValue(teamId, out var list)) return [];
        var shown = list.Where(e => !HasEnded(e, now)).Take(1).ToList();
        shownByTeam[teamId] = (shown, ShownUntil(list, now));
        return shown;
    }

    public static DateTime ShownUntil(IEnumerable<VenueEvent> events, DateTime nowUtc)
    {
        var until = DateTime.MaxValue;
        foreach (var e in events)
        {
            if (HasEnded(e, nowUtc)) continue;
            var ends = e.EndTime.Year < 2000 ? e.StartTime + NoEndGrace : e.EndTime;
            if (ends < until) until = ends;
        }
        return until;
    }

    public static bool HasEnded(VenueEvent e, DateTime nowUtc)
        => e.EndTime.Year < 2000
            ? e.StartTime + NoEndGrace < nowUtc
            : e.EndTime <= nowUtc;

    public void RequestTeam(int teamId)
    {
        if (teamId <= 0 || cts.IsCancellationRequested) return;
        wanted.TryAdd(teamId, true);
        if (fetching.ContainsKey(teamId) || !IsDue(teamId, DateTime.UtcNow)) return;
        if (Interlocked.CompareExchange(ref batchRunning, 1, 0) != 0) return;
        _ = RunBatchAsync();
    }

    private bool IsDue(int teamId, DateTime now)
        => !nextFetchAt.TryGetValue(teamId, out var next) || now >= next;

    private async Task RunBatchAsync()
    {
        try
        {
            await Task.Delay(GatherDelay, cts.Token);
            if (IsRateLimited) return;
            var now = DateTime.UtcNow;
            var due = wanted.Keys
                .Where(id => !fetching.ContainsKey(id)
                    && (IsDue(id, now) || (nextFetchAt.TryGetValue(id, out var n) && n - now < CoalesceWindow)))
                .OrderBy(id => id)
                .ToList();
            foreach (var chunk in due.Chunk(TeamsPerRequest))
            {
                if (cts.IsCancellationRequested || IsRateLimited) break;
                await FetchTeamsAsync(chunk);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            log.Debug($"[Partake] Batch failed: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref batchRunning, 0);
        }
    }

    public Task FetchTeamAsync(int teamId) => FetchTeamsAsync([teamId]);

    public static string BuildQuery(IEnumerable<int> teamIds)
    {
        var sb = new StringBuilder("query {");
        foreach (var id in teamIds)
        {
            sb.Append($" t{id}e: events(game: \"final-fantasy-xiv\", teamId: {id}, limit: 2, sortBy: STARTS_AT) {{ {EventFields} }}");
            sb.Append($" t{id}a: activeEvents(game: \"final-fantasy-xiv\", teamId: {id}) {{ {EventFields} }}");
        }
        sb.Append(" }");
        return sb.ToString();
    }

    public async Task FetchTeamsAsync(IReadOnlyCollection<int> teamIds)
    {
        if (cts.IsCancellationRequested) return;
        var teams = teamIds.Where(id => id > 0 && fetching.TryAdd(id, true)).ToList();
        if (teams.Count == 0) return;

        var done = new HashSet<int>();
        var now = DateTime.UtcNow;
        try
        {
            var query = new JObject { ["query"] = BuildQuery(teams) };
            using var content = new StringContent(query.ToString(), Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(Endpoint, content, cts.Token);

            if ((int)response.StatusCode == 429
                || (response.StatusCode == HttpStatusCode.ServiceUnavailable && response.Headers.RetryAfter != null))
            {
                var wait = RetryAfter(response.Headers.RetryAfter, DateTimeOffset.UtcNow);
                rateLimitedUntil = DateTime.UtcNow + wait;
                log.Warning($"[Partake] Rate limited, waiting {wait.TotalMinutes:0.#} min");
                foreach (var id in teams)
                {
                    errorByTeam[id] = $"HTTP {(int)response.StatusCode}";
                    nextFetchAt[id] = rateLimitedUntil;
                    done.Add(id);
                }
                return;
            }

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cts.Token);
                foreach (var id in teams) errorByTeam[id] = $"HTTP {response.StatusCode}";
                log.Warning($"[Partake] {response.StatusCode}: {body[..Math.Min(body.Length, 300)]}");
                return;
            }

            var root = ParseJson(await response.Content.ReadAsStringAsync(cts.Token));
            var data = root["data"] as JObject;
            var failedAliases = new Dictionary<string, string>();
            if (root["errors"] is JArray errs)
                foreach (var err in errs)
                {
                    var alias = (err?["path"] as JArray)?.FirstOrDefault()?.Value<string>();
                    var message = err?["message"]?.Value<string>() ?? "GraphQL error";
                    if (alias != null) failedAliases[alias] = message;
                    else failedAliases["*"] = message;
                }

            foreach (var id in teams)
            {
                var upcomingKey = $"t{id}e";
                var activeKey = $"t{id}a";
                var error = failedAliases.GetValueOrDefault(upcomingKey)
                    ?? failedAliases.GetValueOrDefault(activeKey)
                    ?? (data == null ? failedAliases.GetValueOrDefault("*") : null);
                if (data == null || error != null || data[upcomingKey] is not JArray)
                {
                    errorByTeam[id] = error ?? "GraphQL error";
                    log.Warning($"[Partake] Team {id}: {errorByTeam[id]}");
                    continue;
                }

                var events = ParseEvents(data[activeKey], data[upcomingKey]);
                log.Debug($"[Partake] Team {id}: {events.Count} events");
                eventsByTeam[id] = events;
                shownByTeam.TryRemove(id, out _);
                errorByTeam.TryRemove(id, out _);
                nextFetchAt[id] = NextRefresh(events, now);
                done.Add(id);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            foreach (var id in teams) errorByTeam[id] = ex.Message;
            log.Error($"[Partake] {ex.Message}");
        }
        finally
        {
            foreach (var id in teams)
            {
                if (!done.Contains(id)) nextFetchAt[id] = DateTime.UtcNow + FailureBackoff;
                fetching.TryRemove(id, out _);
            }
        }
    }

    public static TimeSpan RetryAfter(RetryConditionHeaderValue? header, DateTimeOffset now)
    {
        var wait = header?.Delta ?? (header?.Date is { } date ? date - now : RateLimitDefault);
        if (wait < TimeSpan.FromSeconds(30)) wait = TimeSpan.FromSeconds(30);
        return wait > RateLimitMax ? RateLimitMax : wait;
    }

    public static DateTime NextRefresh(List<VenueEvent> events, DateTime nowUtc)
    {
        var next = nowUtc + SuccessTtl;
        foreach (var e in events)
        {
            if (e.EndTime.Year < 2000 || e.EndTime <= nowUtc) continue;
            var afterEnd = e.EndTime + RefetchAfterEnd;
            if (afterEnd < next) next = afterEnd;
        }
        var min = nowUtc + MinRefetch;
        return next < min ? min : next;
    }

    private List<VenueEvent> ParseEvents(JToken? active, JToken? upcoming)
    {
        var result = new List<VenueEvent>();
        var seenIds = new HashSet<string>();
        var allRaw = new List<JToken>();
        if (active is JArray a) allRaw.AddRange(a);
        if (upcoming is JArray u) allRaw.AddRange(u);

        foreach (var e in allRaw)
        {
            var eventId = e["id"]?.ToString() ?? "";
            if (!seenIds.Add(eventId)) continue;

            var start = ParseUtc(e["startsAt"]);
            if (start == null)
            {
                log.Warning($"[Partake] Cannot parse startsAt: '{e["startsAt"]}'");
                continue;
            }

            var teamName = e["team"]?["name"]?.Value<string>() ?? "";
            var tId      = e["team"]?["id"]?.Value<int>() ?? 0;

            var iconUrl = e["team"]?["iconUrl"]?.Value<string>();
            if (!string.IsNullOrEmpty(iconUrl))
                iconUrlByTeam[tId] = iconUrl;

            result.Add(new VenueEvent
            {
                EventId     = eventId,
                Title       = e["title"]?.Value<string>() ?? "",
                VenueName   = teamName,
                VenueId     = tId.ToString(),
                Host        = e["location"]?.Value<string>() ?? "",
                StartTime   = start.Value,
                EndTime     = ParseUtc(e["endsAt"]) ?? DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc),
                Description = e["description"]?.Value<string>() ?? "",
            });
        }

        return result.OrderBy(e => e.StartTime).Take(3).ToList();
    }

    public async Task FetchTeamIconAsync(int teamId)
    {
        if (cts.IsCancellationRequested) return;
        if (iconUrlByTeam.ContainsKey(teamId)) return;
        if (nextIconFetchAt.TryGetValue(teamId, out var next) && DateTime.UtcNow < next) return;
        if (!fetchingIcon.TryAdd(teamId, true)) return;

        try
        {
            var query = new JObject
            {
                ["query"] = "query($id: Int!) { team(id: $id) { iconUrl } }",
                ["variables"] = new JObject { ["id"] = teamId },
            };

            using var content = new StringContent(query.ToString(), Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(Endpoint, content, cts.Token);
            if (!response.IsSuccessStatusCode) return;

            var root = ParseJson(await response.Content.ReadAsStringAsync(cts.Token));
            var iconUrl = root["data"]?["team"]?["iconUrl"]?.Value<string>();
            if (!string.IsNullOrEmpty(iconUrl))
                iconUrlByTeam[teamId] = iconUrl;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            log.Debug($"[Partake] Team icon fetch failed: {ex.Message}");
        }
        finally
        {
            nextIconFetchAt[teamId] = DateTime.UtcNow + IconRetryAfter;
            fetchingIcon.TryRemove(teamId, out _);
        }
    }

    public void Invalidate(int teamId)
    {
        nextFetchAt.TryRemove(teamId, out _);
        errorByTeam.TryRemove(teamId, out _);
    }

    private static JObject ParseJson(string json)
    {
        using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None };
        return JObject.Load(reader);
    }

    private static DateTime? ParseUtc(JToken? token)
    {
        if (token == null) return null;
        switch (token.Type)
        {
            case JTokenType.Integer:
                return DateTimeOffset.FromUnixTimeSeconds(token.Value<long>()).UtcDateTime;
            case JTokenType.Float:
                return DateTimeOffset.FromUnixTimeMilliseconds((long)token.Value<double>()).UtcDateTime;
            case JTokenType.Date:
                return token.Value<DateTime>().ToUniversalTime();
            case JTokenType.String:
                return DateTimeOffset.TryParse(token.Value<string>(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var dto)
                    ? dto.UtcDateTime
                    : null;
            default:
                return null;
        }
    }

    public void Dispose()
    {
        cts.Cancel();
        http.Dispose();
    }
}
