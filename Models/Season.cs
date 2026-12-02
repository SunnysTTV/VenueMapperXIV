using System.Collections.Generic;
using Newtonsoft.Json;

namespace VenueMapper.Models;

public class SeasonFile
{
    [JsonProperty("version")]
    public int Version { get; set; }

    [JsonProperty("seasons")]
    public List<Season> Seasons { get; set; } = new();
}

public class Season
{
    [JsonProperty("id")]
    public string Id { get; set; } = string.Empty;

    [JsonProperty("name")]
    public Dictionary<string, string> Name { get; set; } = new();

    [JsonProperty("from")]
    public string? From { get; set; }

    [JsonProperty("to")]
    public string? To { get; set; }

    [JsonProperty("dates")]
    public Dictionary<string, SeasonRange>? Dates { get; set; }

    [JsonProperty("priority")]
    public int Priority { get; set; }

    [JsonProperty("effect")]
    public string Effect { get; set; } = string.Empty;

    [JsonProperty("colors")]
    public List<string> Colors { get; set; } = new();

    [JsonProperty("since")]
    public int? Since { get; set; }

    public string DisplayName(string language)
    {
        var key = language.ToLowerInvariant();
        if (Name.TryGetValue(key, out var name) && !string.IsNullOrWhiteSpace(name)) return name;
        if (Name.TryGetValue("en", out var en) && !string.IsNullOrWhiteSpace(en)) return en;
        return Id;
    }
}

public class SeasonRange
{
    [JsonProperty("from")]
    public string From { get; set; } = string.Empty;

    [JsonProperty("to")]
    public string To { get; set; } = string.Empty;
}
