using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Chat;
using Dalamud.Game.Gui.PartyFinder.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using VenueMapper.UI;

namespace VenueMapper.Services;

public sealed class PartyFinderAds : IDisposable
{
    private const int MinListingSeconds = 60;
    private const int MaxListingSeconds = 3600;
    private const uint ListingNotRetrieved = 974;
    private const uint ListingsNotRetrieved = 959;
    private static readonly TimeSpan OpenAnswerWindow = TimeSpan.FromSeconds(15);

    private readonly VenueMapperPlugin plugin;
    private readonly IPartyFinderGui partyFinder;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly ConcurrentDictionary<string, (DateTime SeenAt, DateTime Until, ulong ListingId, ulong LeaderId)> ads = new();
    private string? openedVenue;
    private DateTime openedAt;

    public PartyFinderAds(VenueMapperPlugin plugin, IPartyFinderGui partyFinder, IChatGui chat, IPluginLog log)
    {
        this.plugin = plugin;
        this.partyFinder = partyFinder;
        this.chat = chat;
        this.log = log;
        partyFinder.ReceiveListing += OnListing;
        chat.LogMessage += OnLogMessage;
    }

    public DateTime? SeenAt(string venueId)
    {
        if (!plugin.Configuration.PartyFinderAds) return null;
        if (!ads.TryGetValue(venueId, out var ad)) return null;
        if (DateTime.UtcNow <= ad.Until) return ad.SeenAt;
        ads.TryRemove(venueId, out _);
        return null;
    }

    public unsafe bool OpenListing(string venueId)
    {
        if (SeenAt(venueId) == null || !ads.TryGetValue(venueId, out var ad)) return false;
        try
        {
            var agent = AgentLookingForGroup.Instance();
            if (agent == null) return false;
            var opened = (ad.LeaderId != 0 && agent->OpenListingByContentId(ad.LeaderId))
                || (ad.ListingId != 0 && agent->OpenListing(ad.ListingId));
            if (!opened) return false;
            openedVenue = venueId;
            openedAt = DateTime.UtcNow;
            return true;
        }
        catch (Exception ex)
        {
            log.Debug($"[VenueMapper] Open Party Finder listing: {ex.Message}");
            return false;
        }
    }

    private void OnLogMessage(ILogMessage message)
    {
        if (openedVenue == null) return;
        if (message.LogMessageId != ListingNotRetrieved && message.LogMessageId != ListingsNotRetrieved) return;
        var venueId = openedVenue;
        openedVenue = null;
        if (DateTime.UtcNow - openedAt > OpenAnswerWindow || !ads.TryRemove(venueId, out var gone)) return;
        foreach (var key in ads.Where(a => a.Value.ListingId == gone.ListingId).Select(a => a.Key).ToList())
            ads.TryRemove(key, out _);
        plugin.Toasts.Show(Lang.PartyFinderGone, ToastKind.Warning, 3.0);
    }

    private void OnListing(IPartyFinderListing listing, IPartyFinderListingEventArgs args)
    {
        if (!plugin.Configuration.PartyFinderAds) return;
        try
        {
            var text = listing.Description.TextValue;
            var world = listing.World.ValueNullable?.Name.ExtractText();
            var hits = string.IsNullOrWhiteSpace(text)
                ? new HashSet<string>()
                : plugin.ChatLinks.FindIn(text, world).Select(h => h.Venue.VenueId).ToHashSet();
            foreach (var stale in ads.Where(a => !hits.Contains(a.Key)
                         && (a.Value.ListingId == listing.Id || (a.Value.LeaderId != 0 && a.Value.LeaderId == listing.ContentId)))
                         .Select(a => a.Key).ToList())
                ads.TryRemove(stale, out _);
            if (hits.Count == 0) return;
            var now = DateTime.UtcNow;
            var until = now + TimeSpan.FromSeconds(Math.Clamp((int)listing.SecondsRemaining, MinListingSeconds, MaxListingSeconds));
            foreach (var venueId in hits)
                ads[venueId] = (now, until, listing.Id, listing.ContentId);
        }
        catch (Exception ex)
        {
            log.Debug($"[VenueMapper] Party Finder listing: {ex.Message}");
        }
    }

    public void Dispose()
    {
        partyFinder.ReceiveListing -= OnListing;
        chat.LogMessage -= OnLogMessage;
        ads.Clear();
    }
}
