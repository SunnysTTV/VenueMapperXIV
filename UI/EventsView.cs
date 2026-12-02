using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Interface;
using Dalamud.Bindings.ImGui;
using VenueMapper.Models;
using VenueMapper.Services;
using static VenueMapper.UI.UiScale;

namespace VenueMapper.UI;

public class EventsView
{
    private readonly PartakeApiService api;
    private List<Venue> venues = new();
    private List<Venue> teamedVenues = new();
    private HashSet<string> hiddenVenueIds = new();

    public EventsView(PartakeApiService api)
    {
        this.api = api;
    }

    public void SetVenues(List<Venue> v, HashSet<string> hiddenVenueIds)
    {
        venues = v;
        this.hiddenVenueIds = hiddenVenueIds;
        teamedVenues = v.Where(ve => ve.TeamId > 0).ToList();
    }

    public void Draw(ref bool showHidden)
    {
        var dl   = ImGui.GetWindowDrawList();
        var winP = ImGui.GetWindowPos();
        var winW = ImGui.GetWindowWidth();
        var cy   = ImGui.GetCursorScreenPos().Y;

        dl.AddRectFilledMultiColor(
            new Vector2(winP.X, cy - Px(2)),
            new Vector2(winP.X + winW, cy + Px(30)),
            ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(UIConstants.Secondary, 0.15f)),
            ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(UIConstants.Accent, 0.08f)),
            ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(UIConstants.Accent, 0f)),
            ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(UIConstants.Secondary, 0f)));

        var titleRowY = ImGui.GetCursorPosY();

        var title = Lang.UpcomingEvents;
        ImGui.SetCursorPosX(Math.Max(0f, (winW - ImGui.CalcTextSize(title).X) / 2f));
        ImGui.TextColored(UIConstants.Secondary, title);

        var toggleIcon = showHidden ? FontAwesomeIcon.Eye : FontAwesomeIcon.EyeSlash;
        var chipSize = new Vector2(Px(28), ImGui.GetFrameHeight());

        var contentRight = ImGui.GetContentRegionMax().X;
        ImGui.SetCursorPos(new Vector2(contentRight - chipSize.X, titleRowY));
        if (UIConstants.IconChip("##showHiddenEvents", toggleIcon, chipSize, UIConstants.Glow, showHidden))
            showHidden = !showHidden;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Lang.ShowHidden);

        ImGui.Spacing();

        var visibleVenues = showHidden
            ? teamedVenues
            : teamedVenues.Where(ve => !hiddenVenueIds.Contains(ve.VenueId)).ToList();

        if (visibleVenues.Count == 0)
        {
            ImGui.TextColored(UIConstants.WithAlpha(UIConstants.TextSecondary, 0.4f), Lang.NoEvents);
            return;
        }

        var anyLoading = false;
        var allEvents = new List<(VenueEvent Evt, Venue Venue)>();
        var failedTeams = new List<int>();

        foreach (var venue in visibleVenues)
        {
            api.RequestTeam(venue.TeamId);

            if (api.IsLoading(venue.TeamId))
            {
                anyLoading = true;
                continue;
            }

            if (api.GetError(venue.TeamId) != null)
                failedTeams.Add(venue.TeamId);

            foreach (var evt in api.GetEvents(venue.TeamId))
                allEvents.Add((evt, venue));
        }

        if (failedTeams.Count > 0)
        {
            ImGui.TextColored(UIConstants.WithAlpha(UIConstants.Danger, 0.8f), Lang.PartakeUnavailable);
            if (!api.IsRateLimited)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton($"{Lang.Retry}##partakeRetry"))
                    foreach (var team in failedTeams.Distinct())
                        api.Invalidate(team);
            }
            ImGui.Spacing();
        }

        if (anyLoading)
        {
            ImGui.TextColored(UIConstants.WithAlpha(UIConstants.Glow, 0.5f), Lang.Loading);
            ImGui.Spacing();
        }

        if (allEvents.Count == 0 && !anyLoading)
        {
            ImGui.TextColored(UIConstants.WithAlpha(UIConstants.TextSecondary, 0.4f), Lang.NoEvents);
        }
        else
        {
            foreach (var (evt, venue) in allEvents.OrderBy(e => e.Evt.StartTime))
                DrawEventCard(dl, evt, venue.Colors, venue.Address, venue.Name, hiddenVenueIds.Contains(venue.VenueId));
        }

        ImGui.Spacing();
    }

    internal static void DrawEventCard(ImDrawListPtr dl, VenueEvent evt, VenueColors? colors = null, string? venueAddress = null, string? venueName = null, bool isHidden = false)
    {
        var avW = ImGui.GetContentRegionAvail().X;
        var cardMin = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeight();
        var font = ImGui.GetFont();
        var dateW = Px(46f);

        var primary   = UIConstants.ApplyOverride(colors?.PrimaryVec ?? UIConstants.Accent);
        var accent    = UIConstants.ApplyOverride(colors?.AccentVec ?? UIConstants.Glow);
        var secondary = UIConstants.ApplyOverride(colors?.SecondaryVec ?? UIConstants.Secondary);
        var accentText = UIConstants.Readable(accent);

        var isNow = evt.StartTime <= DateTime.UtcNow && evt.EndTime >= DateTime.UtcNow;
        var nowCol = UIConstants.Warning;
        var relStr = TimeFormat.Relative(evt.StartTime);
        var badgeText = isNow ? Lang.FestivalLive : relStr;
        var badgeSz = badgeText != null ? ImGui.CalcTextSize(badgeText) : Vector2.Zero;
        var badgeW = badgeText != null ? badgeSz.X + Px(12f) : 0f;

        var timeStr = TimeFormat.Time(evt.StartTime);
        var hostFull = string.IsNullOrEmpty(venueName) ? null : UIConstants.DisplayName(venueName);

        var titleFontSz = lineH * 1.15f;
        var titleScale = titleFontSz / UiScale.SizeOf(font);
        var gap = Px(3f);
        var cardH = titleFontSz + gap + lineH + gap + lineH + Px(16f);
        var cardMax = new Vector2(cardMin.X + avW, cardMin.Y + cardH);

        var contentX = cardMin.X + dateW + Px(12f);
        var textRight = cardMax.X - Px(8f);
        var maxTextW = textRight - contentX;

        var fullTitle = StripEmoji(evt.Title);
        var title = Fit(fullTitle, maxTextW - badgeW, titleScale);
        var timeW = ImGui.CalcTextSize(timeStr).X;
        const string sep = "  ·  ";
        var sepW = ImGui.CalcTextSize(sep).X;
        var host = hostFull != null && maxTextW - timeW - sepW > Px(30f) ? Fit(hostFull, maxTextW - timeW - sepW, 1f) : null;
        var addressFull = VenueMapWindow.FormatAddress(venueAddress);
        if (addressFull.Length == 0 && !string.IsNullOrEmpty(evt.Host))
            addressFull = UIConstants.DisplayName(evt.Host);
        var address = addressFull.Length > 0 ? Fit(addressFull, maxTextW, 1f) : null;
        var cut = title != fullTitle || (hostFull != null && host != hostFull) || (address != null && address != addressFull);

        var contentH = titleFontSz + gap + lineH + gap + lineH;

        var cardBody = UIConstants.Vector4Lerp(UIConstants.Background, UIConstants.CardBackground, 0.75f);
        UIConstants.DrawCardWithAccentBar(dl, cardMin, cardMax, cardBody, primary, UIConstants.CardRounding);

        ImGui.InvisibleButton($"##evt_{evt.EventId}", new Vector2(avW, cardH));
        var hovered = ImGui.IsItemHovered();
        if (hovered && ImGui.IsItemClicked())
            UIConstants.OpenUrl($"https://partake.gg/events/{evt.EventId}");
        if (hovered)
            ImGui.SetTooltip(cut
                ? $"{fullTitle}{(addressFull.Length > 0 ? $"\n{addressFull}" : "")}\n{timeStr}{(hostFull != null ? $"\n{hostFull}" : "")}\n\n{Lang.ViewPartake}"
                : Lang.ViewPartake);

        var borderPulse = (MathF.Sin((float)ImGui.GetTime() * 1.5f) + 1f) / 2f;
        var borderCol = hovered ? primary : UIConstants.WithAlpha(primary, 0.15f + 0.1f * borderPulse);
        dl.AddRect(cardMin, cardMax,
            ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(borderCol, hovered ? 0.6f + 0.3f * borderPulse : borderCol.W)),
            UIConstants.CardRounding, ImDrawFlags.None, hovered ? 1.5f : 1f);

        if (!hovered)
        {
            dl.AddRect(
                new Vector2(cardMin.X - Px(1), cardMin.Y - Px(1)),
                new Vector2(cardMax.X + Px(1), cardMax.Y + Px(1)),
                ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(UIConstants.Glow, 0.10f)),
                UIConstants.CardRounding + Px(1f), ImDrawFlags.None, 1f);
        }
        else
        {
            dl.AddRect(
                new Vector2(cardMin.X - Px(1), cardMin.Y - Px(1)),
                new Vector2(cardMax.X + Px(1), cardMax.Y + Px(1)),
                ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(secondary, 0.1f + 0.15f * borderPulse)),
                UIConstants.CardRounding, ImDrawFlags.None, 2f);

            var shimPhase = (float)(ImGui.GetTime() % 2.0) / 2.0f;
            var shimX = cardMin.X + shimPhase * (avW + Px(40)) - Px(20);
            dl.PushClipRect(cardMin, cardMax, true);
            dl.AddRectFilledMultiColor(
                new Vector2(shimX, cardMin.Y),
                new Vector2(shimX + Px(30), cardMax.Y),
                ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0f)),
                ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.06f)),
                ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.06f)),
                ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0f)));
            dl.PopClipRect();
        }

        dl.AddRectFilled(new Vector2(cardMin.X + Px(3), cardMin.Y), new Vector2(cardMin.X + dateW + Px(4), cardMax.Y),
            ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(primary, 0.15f)));

        var dayStr = TimeFormat.Day(evt.StartTime, "dd");
        var monStr = TimeFormat.Day(evt.StartTime, "MMM").ToUpperInvariant().TrimEnd('.');
        var dayFontSz = lineH * 1.25f;
        var dayScale = dayFontSz / UiScale.SizeOf(font);
        var monFontSz = lineH * 0.85f;
        var monScale = monFontSz / UiScale.SizeOf(font);
        var daySz = ImGui.CalcTextSize(dayStr) * dayScale;
        var monSz = ImGui.CalcTextSize(monStr) * monScale;
        var dateY = cardMin.Y + (cardH - daySz.Y - monSz.Y) * 0.5f;
        var dateCX = cardMin.X + Px(3) + (dateW + Px(1)) * 0.5f;
        var dateCol = UIConstants.Readable(accent);
        dl.AddText(font, dayFontSz, new Vector2(dateCX - daySz.X * 0.5f, dateY), ImGui.ColorConvertFloat4ToU32(dateCol), dayStr);
        dl.AddText(font, monFontSz, new Vector2(dateCX - monSz.X * 0.5f, dateY + daySz.Y),
            ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(dateCol, 0.85f)), monStr);

        if (badgeText != null)
        {
            var pulse = isNow ? 0.7f + 0.3f * (MathF.Sin((float)ImGui.GetTime() * 3f) + 1f) / 2f : 1f;
            var badgeCol = isNow ? nowCol : accentText;
            var badgeTop = cardMin.Y + (cardH - contentH) * 0.5f + (titleFontSz - badgeSz.Y - Px(2f)) * 0.5f;
            var badgeMax = new Vector2(textRight, badgeTop + badgeSz.Y + Px(2f));
            var badgeMin = new Vector2(badgeMax.X - badgeSz.X - Px(10f), badgeTop);
            dl.AddRectFilled(badgeMin, badgeMax, ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(UIConstants.Background, 0.88f)), UIConstants.ChipRounding);
            dl.AddRectFilled(badgeMin, badgeMax, ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(badgeCol, 0.2f)), UIConstants.ChipRounding);
            dl.AddRect(badgeMin, badgeMax, ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(badgeCol, 0.65f * pulse)), UIConstants.ChipRounding, ImDrawFlags.None, 1f);
            dl.AddText(badgeMin + new Vector2(Px(5f), Px(1f)), ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(isNow ? nowCol : UIConstants.TextPrimary, pulse)), badgeText);
        }

        dl.PushClipRect(new Vector2(contentX, cardMin.Y), new Vector2(textRight, cardMax.Y), true);
        var y = cardMin.Y + (cardH - contentH) * 0.5f;
        var titleCol = ImGui.ColorConvertFloat4ToU32(hovered ? accentText : UIConstants.TextPrimary);
        dl.AddText(font, titleFontSz, new Vector2(contentX, y), titleCol, title);
        y += titleFontSz + gap;

        if (address != null)
            dl.AddText(new Vector2(contentX, y), ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(UIConstants.TextPrimary, 0.6f)), address);
        y += lineH + gap;

        dl.AddText(new Vector2(contentX, y), ImGui.ColorConvertFloat4ToU32(accentText), timeStr);
        if (host != null)
            dl.AddText(new Vector2(contentX + timeW, y), ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(UIConstants.TextPrimary, 0.75f)), sep + host);
        dl.PopClipRect();

        if (isHidden)
            dl.AddRectFilled(cardMin, cardMax,
                ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(UIConstants.Background, 0.55f)), UIConstants.CardRounding);
    }

    private static string Fit(string text, float maxWidth, float scale)
    {
        while (text.Length > 4 && ImGui.CalcTextSize(text).X * scale > maxWidth)
            text = text[..^4] + "...";
        return text;
    }


    internal static string StripEmoji(string text) => UIConstants.DisplayName(text);
}
