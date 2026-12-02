using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace VenueMapper.Services;

public enum TransferMode { Merge, Replace }

public enum TransferError { None, Empty, NotACode, Corrupt, NewerVersion }

public sealed class SettingsPackage
{
    public List<string> Favorites { get; init; } = new();
    public List<string> Hidden { get; init; } = new();
    public List<string> MutedRules { get; init; } = new();
    public JObject Settings { get; init; } = new();
}

public sealed record ImportChoice(bool Favorites, bool Hidden, bool Settings, bool MutedRules, TransferMode ListMode);

public static class SettingsTransfer
{
    public const string Prefix = "VM1:";
    public const string FileExtension = ".vmsettings";
    public const int FormatVersion = 1;

    private const int MaxCodeLength = 262144;
    private const int MaxJsonBytes = 1048576;
    private const int MaxIds = 5000;
    private const int MaxIdLength = 96;
    private const int MaxFilters = 200;

    public static readonly string[] SettingKeys =
    [
        nameof(Configuration.AutoPullOnStartup), nameof(Configuration.ServiceFilters), nameof(Configuration.PassportEnabled),
        nameof(Configuration.HouseRules), nameof(Configuration.TimeClock), nameof(Configuration.TimeZoneDisplay),
        nameof(Configuration.RelativeTimes),
        nameof(Configuration.ChatLinks), nameof(Configuration.PartyFinderAds), nameof(Configuration.PlacardNames),
        nameof(Configuration.ChatLinkChannels), nameof(Configuration.ToastPosition), nameof(Configuration.NotificationsEnabled),
        nameof(Configuration.MaxVisibleToasts), nameof(Configuration.SuppressInCombat), nameof(Configuration.ToastDurationMultiplier),
        nameof(Configuration.EventReminders), nameof(Configuration.EventRemindersFavoritesOnly), nameof(Configuration.EventReminderMinutes),
        nameof(Configuration.FavoriteOpenNotify), nameof(Configuration.NotifyBanners), nameof(Configuration.Language),
        nameof(Configuration.DefaultTab), nameof(Configuration.BoostOpenVenues), nameof(Configuration.Markers3DEnabled),
        nameof(Configuration.MarkerNames), nameof(Configuration.MarkerThroughWalls), nameof(Configuration.MarkerVenueColors),
        nameof(Configuration.VenueSigns), nameof(Configuration.WardMapZoom), nameof(Configuration.GuideAnimation),
        nameof(Configuration.GuideColor), nameof(Configuration.GuideSingleColor), nameof(Configuration.MarkersBehindUi),
        nameof(Configuration.VenueSignRange), nameof(Configuration.GameMapNames), nameof(Configuration.HideMarkersInOwnVenue),
        nameof(Configuration.AutoOpenOnVenueEnter), nameof(Configuration.AutoOpenOwnVenue), nameof(Configuration.ShowQuickPopupOnEnter),
        nameof(Configuration.InterfaceScale), nameof(Configuration.MarkerSizeScale), nameof(Configuration.MarkerColorOverrideEnabled),
        nameof(Configuration.MarkerOverrideColor), nameof(Configuration.MarkerStrongPulse),
        nameof(Configuration.SeasonDeco), nameof(Configuration.SeasonTheme), nameof(Configuration.SeasonAnimated),
    ];

    private static readonly string[] Tabs = ["remember", "map", "dir", "evt", "fes"];

    private static readonly JsonSerializer Serializer = JsonSerializer.Create(new JsonSerializerSettings
    {
        TypeNameHandling = TypeNameHandling.None,
        MaxDepth = 16,
    });

    public static string Export(Configuration config)
    {
        var settings = new JObject();
        foreach (var key in SettingKeys)
        {
            var prop = typeof(Configuration).GetProperty(key);
            var value = prop?.GetValue(config);
            if (value == null) continue;
            settings[key] = value switch
            {
                Vector3 v => new JObject { ["X"] = v.X, ["Y"] = v.Y, ["Z"] = v.Z },
                _ => JToken.FromObject(value, Serializer),
            };
        }
        var root = new JObject
        {
            ["v"] = FormatVersion,
            ["favorites"] = new JArray(config.FavoriteVenueIds.OrderBy(x => x, StringComparer.Ordinal)),
            ["hidden"] = new JArray(config.HiddenVenueIds.OrderBy(x => x, StringComparer.Ordinal)),
            ["mutedRules"] = new JArray(config.RulesMuted.OrderBy(x => x, StringComparer.Ordinal)),
            ["settings"] = settings,
        };
        var json = Encoding.UTF8.GetBytes(root.ToString(Formatting.None));
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.SmallestSize, true))
            brotli.Write(json);
        return Prefix + Base64UrlEncode(output.ToArray());
    }

    public static TransferError TryParse(string? text, out SettingsPackage package)
    {
        package = new SettingsPackage();
        if (string.IsNullOrWhiteSpace(text)) return TransferError.Empty;
        if (text.Length > MaxCodeLength) return TransferError.Corrupt;
        var code = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
        var start = code.IndexOf(Prefix, StringComparison.Ordinal);
        if (start < 0)
            return code.StartsWith("VM", StringComparison.Ordinal) && code.Length > 3 && char.IsDigit(code[2])
                ? TransferError.NewerVersion
                : TransferError.NotACode;

        try
        {
            var bytes = Base64UrlDecode(code[(start + Prefix.Length)..]);
            if (bytes == null) return TransferError.Corrupt;
            var json = Decompress(bytes);
            if (json == null) return TransferError.Corrupt;

            using var reader = new JsonTextReader(new StringReader(json)) { MaxDepth = 16 };
            if (JToken.ReadFrom(reader) is not JObject root) return TransferError.Corrupt;
            var version = root["v"]?.Type == JTokenType.Integer ? root["v"]!.Value<int>() : 0;
            if (version > FormatVersion) return TransferError.NewerVersion;
            if (version < 1) return TransferError.Corrupt;

            var settings = new JObject();
            if (root["settings"] is JObject raw)
                foreach (var key in SettingKeys)
                    if (raw.TryGetValue(key, StringComparison.Ordinal, out var value))
                        settings[key] = value;

            package = new SettingsPackage
            {
                Favorites = ReadIds(root["favorites"]),
                Hidden = ReadIds(root["hidden"]),
                MutedRules = ReadIds(root["mutedRules"]),
                Settings = settings,
            };
            return TransferError.None;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidDataException or InvalidOperationException)
        {
            return TransferError.Corrupt;
        }
    }

    public static int Apply(Configuration config, SettingsPackage package, ImportChoice choice)
    {
        var changed = 0;
        if (choice.Favorites)
            changed += ApplyList(config.FavoriteVenueIds, package.Favorites, choice.ListMode);
        if (choice.Hidden)
            changed += ApplyList(config.HiddenVenueIds, package.Hidden, choice.ListMode);
        if (choice.MutedRules)
            changed += ApplyList(config.RulesMuted, package.MutedRules, choice.ListMode);
        if (choice.Settings)
            changed += ApplySettings(config, package.Settings);
        return changed;
    }

    private static int ApplyList(HashSet<string> target, List<string> incoming, TransferMode mode)
    {
        var before = new HashSet<string>(target);
        if (mode == TransferMode.Replace) target.Clear();
        foreach (var id in incoming) target.Add(id);
        return before.SetEquals(target) ? 0 : 1;
    }

    private static int ApplySettings(Configuration config, JObject settings)
    {
        var changed = 0;
        foreach (var key in SettingKeys)
        {
            if (!settings.TryGetValue(key, StringComparison.Ordinal, out var token)) continue;
            var prop = typeof(Configuration).GetProperty(key);
            if (prop == null || !prop.CanWrite) continue;
            if (!TryConvert(token, prop.PropertyType, out var value)) continue;
            var before = JsonConvert.SerializeObject(prop.GetValue(config));
            prop.SetValue(config, value);
            if (before != JsonConvert.SerializeObject(prop.GetValue(config))) changed++;
        }
        Sanitize(config);
        return changed;
    }

    private static bool TryConvert(JToken token, Type type, out object? value)
    {
        value = null;
        try
        {
            if (type == typeof(Vector3))
            {
                if (token is not JObject o) return false;
                float C(string n) => Math.Clamp(o[n]?.Value<float>() ?? 0f, 0f, 1f);
                value = new Vector3(C("X"), C("Y"), C("Z"));
                return true;
            }
            if (type.IsEnum)
            {
                if (token.Type != JTokenType.Integer && token.Type != JTokenType.String) return false;
                var parsed = token.ToObject(type, Serializer);
                if (parsed == null) return false;
                var number = Convert.ToInt64(parsed);
                if (type == typeof(ChatLinkChannels) ? (number & ~(long)ChatLinkChannels.All) != 0 || number < 0 : !Enum.IsDefined(type, parsed))
                    return false;
                value = parsed;
                return true;
            }
            if (type == typeof(Dictionary<string, bool>))
            {
                if (token is not JObject o || o.Count > MaxFilters) return false;
                var dict = new Dictionary<string, bool>();
                foreach (var (k, v) in o)
                    if (k.Length is > 0 and <= MaxIdLength && v?.Type == JTokenType.Boolean)
                        dict[k] = v.Value<bool>();
                value = dict;
                return true;
            }
            var expected = type == typeof(bool) ? JTokenType.Boolean
                : type == typeof(int) ? JTokenType.Integer
                : type == typeof(string) ? JTokenType.String
                : type == typeof(float) ? JTokenType.Float
                : JTokenType.None;
            if (expected == JTokenType.None) return false;
            if (token.Type != expected && !(expected == JTokenType.Float && token.Type == JTokenType.Integer)) return false;
            value = token.ToObject(type, Serializer);
            if (value is float f && !float.IsFinite(f)) return false;
            if (value is string s && s.Length > MaxIdLength) return false;
            return value != null;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidCastException or OverflowException or ArgumentException)
        {
            return false;
        }
    }

    public static void Sanitize(Configuration config)
    {
        config.MaxVisibleToasts = Math.Clamp(config.MaxVisibleToasts, 1, 10);
        config.ToastDurationMultiplier = Math.Clamp(config.ToastDurationMultiplier, 0.5f, 3f);
        config.EventReminderMinutes = Math.Clamp(config.EventReminderMinutes, 5, 60);
        config.InterfaceScale = UI.UiScale.Snap(config.InterfaceScale);
        config.MarkerSizeScale = Math.Clamp(config.MarkerSizeScale, 1f, 1.4f);
        config.WardMapZoom = Math.Clamp(config.WardMapZoom, 1f, 10f);
        config.VenueSignRange = Math.Clamp(config.VenueSignRange, 30f, Configuration.WholeWardRange);
        if (config.Language is not ("EN" or "DE")) config.Language = "EN";
        if (!Tabs.Contains(config.DefaultTab)) config.DefaultTab = "remember";
    }

    private static List<string> ReadIds(JToken? token)
    {
        var result = new List<string>();
        if (token is not JArray array) return result;
        foreach (var item in array.Take(MaxIds))
        {
            if (item.Type != JTokenType.String) continue;
            var id = item.Value<string>()?.Trim();
            if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength || id.Any(char.IsControl)) continue;
            if (!result.Contains(id)) result.Add(id);
        }
        return result;
    }

    private static string? Decompress(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        using var brotli = new BrotliStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[16384];
        int read;
        while ((read = brotli.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > MaxJsonBytes) return null;
            output.Write(buffer, 0, read);
        }
        return output.Length == 0 ? null : Encoding.UTF8.GetString(output.ToArray());
    }

    private static string Base64UrlEncode(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[]? Base64UrlDecode(string text)
    {
        if (text.Length == 0 || text.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '='))) return null;
        var s = text.TrimEnd('=').Replace('-', '+').Replace('_', '/');
        s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        return Convert.FromBase64String(s);
    }
}
