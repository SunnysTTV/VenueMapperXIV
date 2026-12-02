using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using VenueMapper.Models;

namespace VenueMapper.Services;

[Flags]
public enum ChatLinkChannels
{
    None = 0,
    Say = 1,
    ShoutYell = 2,
    Tell = 4,
    Party = 8,
    FreeCompany = 16,
    Linkshell = 32,
    CrossLinkshell = 64,
    Novice = 128,
    All = 255,
}

public readonly record struct ChatVenueHit(int Start, int Length, Venue Venue);

public enum ChatNameContext { None, Hint, Place }

public readonly record struct ChatVenueName(string Text, bool CaseSensitive, ChatNameContext Context, bool Loose = false);

public sealed class ChatVenueLinks : IDisposable
{
    private const ushort LinkColor = 576;
    private const int MaxLinksPerMessage = 3;
    private const int MinNameLength = 4;

    private static readonly string[][] DistrictAliases =
    [
        ["Mist", "Dorf des Nebels"],
        ["The Lavender Beds", "Lavender Beds", "Lavendelbeete", "Lavender", "LB"],
        ["The Goblet", "Goblet", "Kelchkuppe"],
        ["Shirogane"],
        ["Empyreum", "Empyrium", "Empy"],
    ];

    private static readonly Regex PlaceWords = new(
        @"(?<![\p{L}\p{N}])(?:venue|club|lounge|ward|plot|w\s?\d{1,2}|bezirk)(?![\p{L}\p{N}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ContextWords = new(
        @"(?<![\p{L}\p{N}])(?:venue|club|lounge|bar|party|tonight|open|opens|opening|doors|event|dj|ward|plot|w\s?\d{1,2}|heute|abend|geöffnet|offen|eröffnung|bezirk)(?![\p{L}\p{N}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex[] AddressPatterns = BuildAddressPatterns();

    private static readonly Regex UrlLike = new(
        @"(?:https?://|www\.)\S+|(?<![\p{L}\p{N}@])[\p{L}\p{N}\-]+(?:\.[\p{L}\p{N}\-]+)+/\S*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private const string LooseSeparator = @"[\s\-_.'\\/&+]*";

    private static readonly Regex NameTag = new(
        @"\s*[\(\[]?(?:LGBTQIA2S\+|LGBTQIA\+|LGBTQ\+?|LGBT\+?|18\+|21\+|NSFW|SFW)[\)\]]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex SiteLink = new(
        $@"(?<![\p{{L}}\p{{N}}])(?:https?://)?{Regex.Escape(UI.SiteLinks.Host)}{Regex.Escape(UI.SiteLinks.VenuePath)}(?<id>[A-Za-z0-9_\-]{{1,64}})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly VenueMapperPlugin plugin;
    private readonly IChatGui chatGui;
    private readonly IPluginLog log;
    private readonly HashSet<string> worlds;
    private readonly Dictionary<string, DalamudLinkPayload> linkPayloads = new();
    private readonly Dictionary<uint, string> commandVenues = new();
    private uint nextCommandId = 1;


    public ChatVenueLinks(VenueMapperPlugin plugin, IChatGui chatGui, IDataManager data, IPluginLog log)
    {
        this.plugin = plugin;
        this.chatGui = chatGui;
        this.log = log;
        worlds = data.GetExcelSheet<World>()
            .Where(w => w.IsPublic)
            .Select(w => w.Name.ExtractText())
            .Where(n => n.Length > 2)
            .ToHashSet(StringComparer.Ordinal);
        chatGui.ChatMessage += OnChatMessage;
    }

    private static Regex[] BuildAddressPatterns()
    {
        var districts = string.Join("|", DistrictAliases.SelectMany(a => a).OrderByDescending(a => a.Length).Select(Regex.Escape));
        const string ward = @"(?:w|ward|wd|bezirk)\.?\s?(?<w>\d{1,2})";
        const string plot = @"(?:p|plot|pl|grundstück|parzelle|nr)\.?\s?(?<p>\d{1,2})";
        const string sep = @"[\s,.:;\-/|]{0,3}";
        const string open = @"(?<![\p{L}\p{N}])";
        const string close = @"(?![\p{L}\p{N}])";
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        return
        [
            new Regex($"{open}(?<d>{districts}){sep}{ward}{sep}{plot}{close}", options),
            new Regex($@"{open}{ward}{sep}{plot}[\s,]{{0,3}}(?:(?:in|im|at|@)\s+)?(?<d>{districts}){close}", options),
            new Regex($"{open}(?<d>{districts}){sep}{plot}{sep}{ward}{close}", options),
            new Regex($@"{open}{plot}{sep}{ward}[\s,]{{0,3}}(?:(?:in|im|at|@)\s+)?(?<d>{districts}){close}", options),
            new Regex($@"{open}(?<d>{districts})[\s,(]{{1,3}}(?<w>\d{{1,2}})\s?[/\-]\s?(?<p>\d{{1,2}}){close}", options),
        ];
    }

    public static bool ChannelAllowed(ChatLinkChannels allowed, XivChatType type)
    {
        var channel = type switch
        {
            XivChatType.Echo => ChatLinkChannels.All,
            XivChatType.Say => ChatLinkChannels.Say,
            XivChatType.Shout or XivChatType.Yell => ChatLinkChannels.ShoutYell,
            XivChatType.TellIncoming or XivChatType.TellOutgoing => ChatLinkChannels.Tell,
            XivChatType.Party or XivChatType.CrossParty or XivChatType.Alliance or XivChatType.PvPTeam => ChatLinkChannels.Party,
            XivChatType.FreeCompany => ChatLinkChannels.FreeCompany,
            XivChatType.Ls1 or XivChatType.Ls2 or XivChatType.Ls3 or XivChatType.Ls4
                or XivChatType.Ls5 or XivChatType.Ls6 or XivChatType.Ls7 or XivChatType.Ls8 => ChatLinkChannels.Linkshell,
            XivChatType.CrossLinkShell1 or XivChatType.CrossLinkShell2 or XivChatType.CrossLinkShell3 or XivChatType.CrossLinkShell4
                or XivChatType.CrossLinkShell5 or XivChatType.CrossLinkShell6 or XivChatType.CrossLinkShell7 or XivChatType.CrossLinkShell8 => ChatLinkChannels.CrossLinkshell,
            XivChatType.NoviceNetwork => ChatLinkChannels.Novice,
            _ => ChatLinkChannels.None,
        };
        if (channel == ChatLinkChannels.All) return allowed != ChatLinkChannels.None;
        return channel != ChatLinkChannels.None && (allowed & channel) != 0;
    }

    private void OnChatMessage(IHandleableChatMessage message)
    {
        try
        {
            var cfg = plugin.Configuration;
            if (!cfg.ChatLinks || !ChannelAllowed(cfg.ChatLinkChannels, message.LogKind)) return;
            var venues = plugin.ConfigManager.Config?.Venues;
            if (venues == null || venues.Count == 0) return;

            var seString = message.Message;
            var fullText = seString.TextValue;
            if (fullText.Length < MinNameLength) return;

            var rewritten = Rewrite(seString.Payloads, fullText, venues);
            if (rewritten == null) return;
            seString.Payloads.Clear();
            seString.Payloads.AddRange(rewritten);
        }
        catch (Exception ex)
        {
            log.Debug($"[VenueMapper] Chat links: {ex.Message}");
        }
    }

    public void PrintDemo(string text)
    {
        var venues = plugin.ConfigManager.Config?.Venues;
        if (venues == null) return;
        var payloads = Rewrite([new TextPayload(text)], text, venues) ?? [new TextPayload(text)];
        chatGui.Print(new XivChatEntry { Type = XivChatType.Echo, Message = new SeString(payloads) });
    }

    private static bool StartsLink(Payload payload) => payload.Type is PayloadType.Player or PayloadType.Item or PayloadType.Status
        or PayloadType.MapLink or PayloadType.Quest or PayloadType.DalamudLink or PayloadType.PartyFinder;

    private List<Payload>? Rewrite(List<Payload> payloads, string fullText, IReadOnlyList<Venue> venues)
    {
        var mentionedWorlds = MentionedWorlds(fullText, worlds);
        var currentServer = plugin.PositionTracker.CurrentServerName;
        var output = new List<Payload>(payloads.Count + 6);
        var used = new HashSet<string>();
        var inLink = false;
        var changed = false;

        foreach (var payload in payloads)
        {
            if (payload is RawPayload raw && raw.Equals(RawPayload.LinkTerminator))
            {
                inLink = false;
                output.Add(payload);
                continue;
            }
            if (StartsLink(payload))
            {
                inLink = true;
                output.Add(payload);
                continue;
            }
            if (inLink || used.Count >= MaxLinksPerMessage || payload is not TextPayload { Text: { Length: >= MinNameLength } text })
            {
                output.Add(payload);
                continue;
            }

            var hits = FindHits(text, fullText, venues, mentionedWorlds, used, currentServer);
            if (hits.Count == 0)
            {
                output.Add(payload);
                continue;
            }

            var pos = 0;
            foreach (var hit in hits)
            {
                if (hit.Start > pos) output.Add(new TextPayload(text[pos..hit.Start]));
                output.Add(LinkFor(hit.Venue));
                output.Add(new UIForegroundPayload(LinkColor));
                output.Add(new TextPayload(SeIconChar.LinkMarker.ToIconString() + text.Substring(hit.Start, hit.Length)));
                output.Add(UIForegroundPayload.UIForegroundOff);
                output.Add(RawPayload.LinkTerminator);
                pos = hit.Start + hit.Length;
                used.Add(hit.Venue.VenueId);
            }
            if (pos < text.Length) output.Add(new TextPayload(text[pos..]));
            changed = true;
        }

        return changed ? output : null;
    }

    private static HashSet<string> MentionedWorlds(string text, IEnumerable<string> worlds)
        => worlds.Where(w => ContainsWord(text, w, StringComparison.Ordinal)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public List<ChatVenueHit> FindIn(string text, string? server)
    {
        var venues = plugin.ConfigManager.Config?.Venues;
        if (venues == null || venues.Count == 0 || text.Length < MinNameLength) return [];
        return FindHits(text, text, venues, MentionedWorlds(text, worlds), new HashSet<string>(), server);
    }

    public static List<ChatVenueHit> Find(string text, IReadOnlyList<Venue> venues, IEnumerable<string> worlds, string? currentServer)
        => FindHits(text, text, venues, MentionedWorlds(text, worlds), new HashSet<string>(), currentServer);

    private static List<ChatVenueHit> FindHits(string text, string fullText, IReadOnlyList<Venue> venues, HashSet<string> mentionedWorlds, HashSet<string> used, string? currentServer)
    {
        var found = new List<ChatVenueHit>();

        foreach (Match m in SiteLink.Matches(text))
        {
            var id = m.Groups["id"].Value;
            var venue = venues.FirstOrDefault(v => string.Equals(v.VenueId, id, StringComparison.OrdinalIgnoreCase));
            if (venue != null && !used.Contains(venue.VenueId))
                found.Add(new ChatVenueHit(m.Index, m.Length, venue));
        }

        var urls = UrlLike.Matches(text).Select(u => (u.Index, End: u.Index + u.Length)).ToList();
        bool InUrl(int start, int length) => urls.Any(u => start < u.End && start + length > u.Index);

        foreach (var pattern in AddressPatterns)
        {
            foreach (Match m in pattern.Matches(text))
            {
                if (InUrl(m.Index, m.Length)) continue;
                if (ResolveAddress(m, venues, mentionedWorlds, currentServer) is { } venue && !used.Contains(venue.VenueId))
                    found.Add(new ChatVenueHit(m.Index, m.Length, venue));
            }
        }

        var folded = Fold(text);
        var currentDc = DatacenterOf(currentServer);
        var named = new List<(ChatVenueHit Hit, int Rank)>();
        foreach (var venue in venues)
        {
            if (venue.Closed || used.Contains(venue.VenueId)) continue;
            if (mentionedWorlds.Count > 0 && !mentionedWorlds.Contains(venue.Server)) continue;
            foreach (var name in NameVariants(venue))
            {
                if (name.Context == ChatNameContext.Hint && !HasContext(fullText, venue)) continue;
                if (name.Context == ChatNameContext.Place && !HasPlace(fullText, venue)) continue;
                Match? hit = null;
                for (var m = PatternFor(name).Match(folded); m.Success; m = m.NextMatch())
                {
                    if (InUrl(m.Index, m.Length)) continue;
                    if (name.Context != ChatNameContext.None && PrecededByThe(text, m.Index, name.Text)) continue;
                    hit = m;
                    break;
                }
                if (hit == null) continue;
                var rank = string.Equals(venue.Server, currentServer, StringComparison.OrdinalIgnoreCase) ? 3
                    : currentDc != null && string.Equals(venue.Datacenter, currentDc, StringComparison.OrdinalIgnoreCase) ? 2 : 1;
                named.Add((new ChatVenueHit(hit.Index, hit.Length, venue), rank));
                break;
            }
        }

        foreach (var group in named.GroupBy(n => (n.Hit.Start, n.Hit.Length)))
        {
            var best = group.Max(n => n.Rank);
            var winners = group.Where(n => n.Rank == best).ToList();
            if (winners.Count == 1)
                found.Add(winners[0].Hit);
        }

        var result = new List<ChatVenueHit>();
        var end = 0;
        var seen = new HashSet<string>();
        foreach (var hit in found.OrderBy(h => h.Start).ThenByDescending(h => h.Length))
        {
            if (hit.Start < end || !seen.Add(hit.Venue.VenueId)) continue;
            result.Add(hit);
            end = hit.Start + hit.Length;
            if (used.Count + result.Count >= MaxLinksPerMessage) break;
        }
        return result;
    }

    private static readonly ConcurrentDictionary<string, List<ChatVenueName>> NameCache = new();

    public static List<ChatVenueName> NameVariants(Venue venue) => NameCache.GetOrAdd(venue.Name, _ => BuildNameVariants(venue));

    private static List<ChatVenueName> BuildNameVariants(Venue venue)
    {
        var names = new List<string>();
        void AddName(string raw)
        {
            var name = raw.Trim();
            var clean = Regex.Replace(new string(name.Where(c => !char.IsSurrogate(c) && c != '\u200D' && c != '\uFE0F').ToArray()), @"\s{2,}", " ").Trim();
            foreach (var candidate in new[] { name, clean, WithoutTags(name), WithoutTags(clean) })
            {
                if (Joined(candidate).Length >= MinNameLength && !names.Contains(candidate, StringComparer.Ordinal))
                    names.Add(candidate);
            }
        }
        AddName(venue.Name);
        foreach (var alias in venue.Aliases ?? [])
            if (!string.IsNullOrWhiteSpace(alias)) AddName(alias);

        var withoutThe = names
            .Where(n => n.StartsWith("The ", StringComparison.OrdinalIgnoreCase))
            .Select(n => n[4..].Trim())
            .Where(n => Joined(n).Length >= MinNameLength && !names.Contains(n, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var result = new List<ChatVenueName>();
        foreach (var n in names)
            result.Add(new ChatVenueName(n, true, IsWeakName(n) ? ChatNameContext.Hint : ChatNameContext.None));
        foreach (var n in names.Where(IsDistinctive))
        {
            var joined = Joined(n);
            if (!result.Any(r => !r.CaseSensitive && string.Equals(r.Text, joined, StringComparison.OrdinalIgnoreCase)))
                result.Add(new ChatVenueName(joined, false, ChatNameContext.None));
        }
        foreach (var n in names.Where(n => n.Contains(' ') && Joined(n).Length >= DistinctivePhraseLength))
            result.Add(new ChatVenueName(n, false, ChatNameContext.None, Loose: true));
        foreach (var n in withoutThe)
            result.Add(new ChatVenueName(n, true, ChatNameContext.Place));
        foreach (var n in names)
            result.Add(new ChatVenueName(n, false, ChatNameContext.Place, Loose: true));
        foreach (var n in names.Where(n => n.Contains(' ')))
        {
            var joined = Joined(n);
            if (!result.Any(r => string.Equals(r.Text, joined, StringComparison.OrdinalIgnoreCase)))
                result.Add(new ChatVenueName(joined, false, ChatNameContext.Place));
        }
        return result;
    }

    private static string Joined(string name) => new(name.Where(char.IsLetterOrDigit).ToArray());

    private static readonly ConcurrentDictionary<ChatVenueName, Regex> PatternCache = new();

    private static Regex PatternFor(ChatVenueName name) => PatternCache.GetOrAdd(name, BuildPattern);

    private static Regex BuildPattern(ChatVenueName name)
    {
        var text = Fold(name.Text);
        string body;
        if (name.Loose)
        {
            var tokens = Regex.Split(text, @"[^\p{L}\p{N}]+").Where(t => t.Length > 0).Select(Regex.Escape);
            body = string.Join(LooseSeparator, tokens);
        }
        else
        {
            body = string.Join(@"\s+", text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
        }
        var options = RegexOptions.CultureInvariant | (name.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        return new Regex($@"(?<![\p{{L}}\p{{N}}]){body}(?![\p{{L}}\p{{N}}])", options);
    }

    public static string Fold(string text)
    {
        var chars = new char[text.Length];
        for (var i = 0; i < text.Length; i++)
            chars[i] = FoldChar(text[i]);
        return new string(chars);
    }

    private static char FoldChar(char c)
    {
        if (c < 128) return c;
        if (c is '\u2019' or '\u2018' or '\u02BC' or '\u00B4') return '\'';
        if (c is '\u2013' or '\u2014') return '-';
        var decomposed = c.ToString().Normalize(System.Text.NormalizationForm.FormD);
        return decomposed.Length > 1 && decomposed[0] < 128 ? decomposed[0] : c;
    }

    private static string? DatacenterOf(string? server)
    {
        if (string.IsNullOrEmpty(server)) return null;
        foreach (var (dc, servers) in ServerData.DatacenterServers)
            if (servers.Contains(server, StringComparer.OrdinalIgnoreCase)) return dc;
        return null;
    }

    private static string WithoutTags(string name)
    {
        var current = name;
        while (true)
        {
            var next = NameTag.Replace(current, string.Empty).Trim();
            if (next == current || next.Length == 0) return current;
            current = next;
        }
    }

    private const int DistinctiveLength = 7;
    private const int DistinctivePhraseLength = 10;

    private static bool IsDistinctive(string name)
        => Joined(name).Length >= DistinctiveLength && (name.Contains(' ') || name.Skip(1).Any(char.IsUpper));

    private static bool IsWeakName(string name)
    {
        if (name.Contains(' ') || !name.All(char.IsLetter)) return false;
        return !name.Skip(1).Any(char.IsUpper);
    }

    private static bool PrecededByThe(string text, int index, string name)
    {
        if (name.StartsWith("The ", StringComparison.OrdinalIgnoreCase)) return false;
        var before = text[..index].TrimEnd();
        return before.EndsWith("the", StringComparison.OrdinalIgnoreCase)
               && (before.Length == 3 || !char.IsLetterOrDigit(before[^4]));
    }

    private static bool HasContext(string fullText, Venue venue)
        => ContextWords.IsMatch(fullText) || HasPlace(fullText, venue);

    private static bool HasPlace(string fullText, Venue venue)
    {
        if (PlaceWords.IsMatch(fullText)) return true;
        if (ContainsWord(fullText, venue.Server, StringComparison.OrdinalIgnoreCase)) return true;
        if (ContainsWord(fullText, venue.Datacenter, StringComparison.Ordinal)) return true;
        var district = DistrictIndex(PassportManager.District(venue));
        return district >= 0 && DistrictAliases[district].Any(a => ContainsWord(fullText, a, StringComparison.OrdinalIgnoreCase));
    }

    private static int DistrictIndex(string name)
    {
        for (var i = 0; i < DistrictAliases.Length; i++)
        {
            if (DistrictAliases[i].Any(a => string.Equals(a, name.Trim(), StringComparison.OrdinalIgnoreCase)))
                return i;
        }
        return -1;
    }

    private static Venue? ResolveAddress(Match m, IReadOnlyList<Venue> venues, HashSet<string> mentionedWorlds, string? currentServer)
    {
        if (!int.TryParse(m.Groups["w"].Value, out var ward) || !int.TryParse(m.Groups["p"].Value, out var plot)) return null;
        if (ward is < 1 or > 30 || plot is < 1 or > 60) return null;
        var district = DistrictIndex(m.Groups["d"].Value);
        if (district < 0) return null;

        var candidates = venues.Where(v => v.Ward == ward && v.Plot == plot && DistrictIndex(PassportManager.District(v)) == district).ToList();
        if (mentionedWorlds.Count > 0)
            candidates = candidates.Where(v => mentionedWorlds.Contains(v.Server)).ToList();
        if (candidates.Count == 1) return candidates[0];
        if (candidates.Count == 0 || mentionedWorlds.Count > 0) return null;

        var local = candidates.Where(v => string.Equals(v.Server, currentServer, StringComparison.OrdinalIgnoreCase)).ToList();
        return local.Count == 1 ? local[0] : null;
    }

    private static int FindWord(string text, string word, StringComparison comparison)
    {
        if (string.IsNullOrEmpty(word)) return -1;
        var start = 0;
        while (start <= text.Length - word.Length)
        {
            var index = text.IndexOf(word, start, comparison);
            if (index < 0) return -1;
            var beforeOk = index == 0 || !char.IsLetterOrDigit(text[index - 1]);
            var after = index + word.Length;
            var afterOk = after >= text.Length || !char.IsLetterOrDigit(text[after]);
            if (beforeOk && afterOk) return index;
            start = index + 1;
        }
        return -1;
    }

    private static bool ContainsWord(string text, string word, StringComparison comparison) => FindWord(text, word, comparison) >= 0;

    private DalamudLinkPayload LinkFor(Venue venue)
    {
        if (linkPayloads.TryGetValue(venue.VenueId, out var payload)) return payload;
        var id = nextCommandId++;
        payload = chatGui.AddChatLinkHandler(id, OnLinkClicked);
        linkPayloads[venue.VenueId] = payload;
        commandVenues[id] = venue.VenueId;
        return payload;
    }

    private void OnLinkClicked(uint commandId, SeString _)
    {
        if (!commandVenues.TryGetValue(commandId, out var venueId)) return;
        var venue = plugin.ConfigManager.Config?.Venues.FirstOrDefault(v => v.VenueId == venueId);
        if (venue != null)
            plugin.VenueDetailWindow.Open(venue);
    }

    public void Dispose()
    {
        chatGui.ChatMessage -= OnChatMessage;
        chatGui.RemoveChatLinkHandler();
        linkPayloads.Clear();
        commandVenues.Clear();
    }
}
