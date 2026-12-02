using System;
using VenueMapper.Models;

namespace VenueMapper.UI;

public static class SiteLinks
{
    public const string Host = "venuemapper.sunexa.xyz";
    public const string Home = "https://" + Host;
    public const string Owners = Home + "/owners";
    public const string Changelog = Home + "/changelog";
    public const string VenuePath = "/v/";
    public const string FestivalPath = "/f/";
    public const string FeedbackPath = "/feedback";

    public static string? VenuePage(Venue venue)
    {
        if (venue.Closed || string.IsNullOrWhiteSpace(venue.VenueId)) return null;
        return Home + VenuePath + Uri.EscapeDataString(venue.VenueId.Trim().ToLowerInvariant());
    }

    public static string? FestivalPage(Festival festival)
    {
        if (festival.IsLocalPreview || string.IsNullOrWhiteSpace(festival.FestivalId)) return null;
        return Home + FestivalPath + Uri.EscapeDataString(festival.FestivalId.Trim().ToLowerInvariant());
    }

    public static string Feedback(string version, string language)
    {
        var v = version.Trim().TrimStart('v', 'V');
        var lang = string.Equals(language, "DE", StringComparison.OrdinalIgnoreCase) ? "de" : "en";
        return $"{Home}{FeedbackPath}?v={Uri.EscapeDataString(v)}&lang={lang}";
    }
}
