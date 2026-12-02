using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Bindings.ImGui;
using VenueMapper.Models;
using VenueMapper.Services;
using static VenueMapper.UI.UiScale;

namespace VenueMapper.UI;

public class OwnerSubmitWindow : HudWindow, IDisposable
{
    private readonly VenueMapperPlugin plugin;

    private string loadedVenueId = "";

    private string clubName = "";
    private string discordName = "";
    private string description = "";
    private string selectedDc = "";
    private string selectedServer = "";
    private string ward = "";
    private string plot = "";
    private int districtIndex;
    private int houseSizeIndex;
    private bool isNsfw;
    private bool registerOwnerId = true;

    private string discordLink = "";
    private string partakeLink = "";
    private string xivVenuesLink = "";
    private string websiteLink = "";
    private string bannerLink = "";

    private string colorPrimary = "#ff006e";
    private string colorAccent = "#00f0ff";
    private string colorSecondary = "#9d4edd";
    private Vector3 colPriVec = new(1f, 0f, 0.43f);
    private Vector3 colAccVec = new(0f, 0.94f, 1f);
    private Vector3 colSecVec = new(0.62f, 0.31f, 0.87f);

    private readonly List<ServiceEntry> services = new();
    private readonly List<RuleEntry> rules = new();
    private readonly List<RuleEntry> rulesDe = new();
    private const int MaxRules = 6;
    private const int MaxRuleLength = 90;

    private bool livePreview = true;
    private string previewSignature = "";
    private double previewCheckedAt = -1;

    private bool copied;
    private double copiedTime;
    private string copiedWhat = "";
    private double copyJsonStart;

    private static readonly string[] Districts =
        ["Mist", "Lavender Beds", "The Goblet", "Shirogane", "Empyreum"];
    private static readonly string[] HouseSizeLabels = ["L - Large", "M - Medium", "S - Small"];
    private static readonly string[] HouseSizeKeys = ["L", "M", "S"];

    private void AutoDetectHouseSizeFromPlot()
    {
        if (!int.TryParse(plot, out var p)) return;
        var size = plugin.HousingData.PlotSize(HousingData.FromComboIndex(districtIndex), p);
        if (size is >= 0 and <= 2)
            houseSizeIndex = 2 - size;
    }

    private void AutoFillFromPosition()
    {
        var tracker = plugin.PositionTracker;

        var worldName = tracker.CurrentServerName;
        if (!string.IsNullOrEmpty(worldName))
        {
            foreach (var (dc, servers) in ServerData.DatacenterServers)
            {
                if (servers.Contains(worldName, StringComparer.OrdinalIgnoreCase))
                {
                    selectedDc = dc;
                    selectedServer = worldName;
                    break;
                }
            }
        }

        var districtIdx = HousingData.ComboIndex(tracker.CurrentDistrict);
        if (districtIdx >= 0)
            districtIndex = districtIdx;
        else
            VenueMapperPlugin.Log.Warning($"[VenueMapper] Auto-detect: housing district unknown (territory {tracker.CurrentTerritoryId}, original {tracker.OriginalHouseTerritoryId})");

        if (tracker.CurrentWard >= 0 && tracker.CurrentPlot >= 0)
        {
            ward = (tracker.CurrentWard + 1).ToString();
            plot = (tracker.CurrentPlot + 1).ToString();
            AutoDetectHouseSizeFromPlot();
        }

    }

    public bool CanLoadCurrentVenue()
    {
        var config = plugin.ConfigManager.Config;
        return config != null && plugin.PositionTracker.GetRealVenueHere(config) != null;
    }

    public void LoadCurrentVenue()
    {
        var config = plugin.ConfigManager.Config;
        var venue = config != null ? plugin.PositionTracker.GetRealVenueHere(config) : null;
        if (venue == null) return;

        loadedVenueId = venue.VenueId;
        clubName = venue.Name;
        selectedDc = venue.Datacenter;
        selectedServer = !string.IsNullOrEmpty(venue.Server) ? venue.Server : plugin.PositionTracker.CurrentServerName;
        ward = venue.Ward.ToString();
        plot = venue.Plot.ToString();

        var distIdx = Array.FindIndex(Districts, d => venue.Address.Contains(d, StringComparison.OrdinalIgnoreCase));
        if (distIdx >= 0) districtIndex = distIdx;

        var sizeIdx = Array.IndexOf(HouseSizeKeys, venue.HouseSize);
        houseSizeIndex = sizeIdx >= 0 ? sizeIdx : 0;

        isNsfw = venue.Nsfw;
        description = venue.Description;
        registerOwnerId = venue.OwnerIdHashes.Count > 0;

        if (venue.Colors != null)
        {
            colorPrimary = venue.Colors.Primary;
            colorAccent = venue.Colors.Accent;
            colorSecondary = venue.Colors.Secondary;
            colPriVec = HexToVec3(venue.Colors.Primary);
            colAccVec = HexToVec3(venue.Colors.Accent);
            colSecVec = HexToVec3(venue.Colors.Secondary);
        }

        if (venue.Links != null)
        {
            discordLink = venue.Links.Discord;
            partakeLink = venue.Links.Partake;
            xivVenuesLink = venue.Links.FfxivVenues;
            websiteLink = venue.Links.Website;
        }

        bannerLink = venue.Banner;

        LoadRules(rules, venue.Rules);
        LoadRules(rulesDe, venue.RulesDe);

        services.Clear();
        foreach (var floor in venue.Floors)
        {
            var floorIdx = Array.IndexOf(FloorNames, floor.Name);
            if (floorIdx < 0) continue;
            foreach (var svc in floor.Services)
            {
                var typeIdx = Array.IndexOf(ServiceTypes, svc.Type);
                services.Add(new ServiceEntry
                {
                    TypeIndex = typeIdx >= 0 ? typeIdx : 0,
                    Name = svc.Label,
                    FloorIndex = floorIdx,
                    Coords = new Vector3(svc.X, svc.Y, svc.Z),
                });
            }
        }

        plugin.Toasts.Show(Lang.ToastVenueLoaded(venue.Name), ToastKind.Success, 2.5);
    }

    private static Vector3 HexToVec3(string hex)
    {
        var h = (hex ?? "").TrimStart('#');
        if (h.Length != 6 || !int.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var c))
            return new Vector3(1f, 1f, 1f);
        return new Vector3((c >> 16 & 0xFF) / 255f, (c >> 8 & 0xFF) / 255f, (c & 0xFF) / 255f);
    }

    private static readonly string[] ServiceTypes =
        ["bar", "dj_booth", "gambling", "entrance", "upstairs", "downstairs", "vip", "bath", "spa", "event", "stage"];
    private static readonly string[] ServiceTypeLabels =
        Array.ConvertAll(ServiceTypes, VenueMapWindow.ChipLabel);
    private static readonly string[] FloorNames =
        ["ground", "second", "cellar", "garden"];
    private static readonly string[] FloorNameLabels =
        Array.ConvertAll(FloorNames, VenueMapWindow.TranslateFloorName);

    private readonly bool isUpdateMode;

    public OwnerSubmitWindow(VenueMapperPlugin plugin, bool isUpdateMode = false)
        : base(plugin, isUpdateMode ? "OwnerUpdate" : "OwnerSubmit", new Vector2(540, 690))
    {
        this.plugin = plugin;
        this.isUpdateMode = isUpdateMode;
    }

    protected override string Title => isUpdateMode ? Lang.UpdateVenueTitle : Lang.OwnerTitle;

    private bool IdentityKnown() => isUpdateMode;

    public override void OnClose()
    {
        plugin.PositionTracker.SetPreviewVenue(this, null);
        previewSignature = "";
    }

    private bool PreviewReady()
        => selectedServer.Length > 0 && int.TryParse(ward, out var w) && w > 0 && int.TryParse(plot, out var p) && p > 0;

    private void UpdateLivePreview()
    {
        var tracker = plugin.PositionTracker;
        if (!livePreview || !PreviewReady())
        {
            if (previewSignature.Length > 0)
            {
                tracker.SetPreviewVenue(this, null);
                previewSignature = "";
            }
            return;
        }

        var now = ImGui.GetTime();
        if (now - previewCheckedAt < 0.2) return;
        previewCheckedAt = now;

        var json = FormatJson();
        if (json == previewSignature) return;
        previewSignature = json;
        var venue = Newtonsoft.Json.JsonConvert.DeserializeObject<Venue>(json);
        if (venue == null) return;
        if (string.IsNullOrWhiteSpace(venue.VenueId)) venue.VenueId = "preview";
        if (string.IsNullOrWhiteSpace(venue.Name)) venue.Name = Lang.LivePreview;
        ConfigManager.NormalizeVenue(venue);
        tracker.SetPreviewVenue(this, venue);
    }

    private void DrawLivePreview()
    {
        var (status, color) = !PreviewReady() ? (Lang.LivePreviewNeedsPlot, UIConstants.TextMuted)
            : plugin.PositionTracker.IsAtPreviewVenue ? (Lang.LivePreviewHere, UIConstants.Success)
            : (Lang.LivePreviewGoHouse, UIConstants.TextMuted);
        DrawLivePreviewBar(ref livePreview, status, color);
    }

    protected override void DrawBody()
    {
        UpdateLivePreview();
        using (ImRaii.TextWrapPos(0))
            ImGui.TextColored(UIConstants.TextMuted, isUpdateMode ? Lang.UpdateVenueDesc : Lang.OwnerDesc);
        ImGui.Spacing();
        DrawLivePreview();
        ImGui.Spacing();

        var showCopied = copied && ImGui.GetTime() - copiedTime < 3.0;
        var bottomReserve = showCopied ? ImGui.GetTextLineHeightWithSpacing() + Px(4f) : 0f;

        using (var tabBar = ImRaii.TabBar("##ownerTabs"))
        {
            if (tabBar)
            {
                ScrollTab(Lang.VenueInfo, bottomReserve, DrawVenueInfo);
                ScrollTab($"{Lang.Links}##tab_links", bottomReserve, DrawLinks);
                ScrollTab("Services##tab_svc", bottomReserve, DrawServices);
                ScrollTab($"{Lang.RulesTab}##tab_rules", bottomReserve, DrawRules);
                ScrollTab(Lang.Export, bottomReserve, DrawExport);
            }
        }

        if (showCopied)
        {
            ImGui.Spacing();
            ImGui.TextColored(UIConstants.Glow, $"{Lang.Copied} {copiedWhat}");
        }
    }

    private static void ScrollTab(string label, float bottomReserve, Action draw)
    {
        using var tab = ImRaii.TabItem(label);
        if (!tab) return;

        using var scrollbar = UIConstants.ScrollbarStyle();
        using var childBg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
        using var child = ImRaii.Child($"##scroll_{label}", new Vector2(0, -bottomReserve));
        if (child)
            draw();
    }

    private void DrawVenueInfo()
    {
        ImGui.Spacing();

        if (UIConstants.AccentButton($"{Lang.DetectPosition}##autopos", UIConstants.Glow, width: -1))
            AutoFillFromPosition();
        ImGui.Spacing();

        using var field = FieldStyle();

        Field(Lang.VenueName, ref clubName, Lang.VenueNameHint);
        Field(IdentityKnown() ? Lang.YourDiscordOptional : Lang.YourDiscord, ref discordName, Lang.DiscordHint);
        ImGui.Spacing();

        ImGui.TextColored(UIConstants.TextSecondary, Lang.Datacenter);
        var dcWidth = ImGui.GetContentRegionAvail().X;
        UIConstants.StyledCombo("##dc", selectedDc.Length > 0 ? selectedDc : Lang.SelectHint, dcWidth, () =>
        {
            foreach (var dc in ServerData.AllDatacenters)
            {
                if (ImGui.Selectable(dc, dc == selectedDc))
                {
                    selectedDc = dc;
                    var servers = ServerData.GetServers(dc);
                    selectedServer = servers.Length > 0 ? servers[0] : "";
                }
            }
        });

        ImGui.TextColored(UIConstants.TextSecondary, Lang.Server);
        var srvWidth = ImGui.GetContentRegionAvail().X;
        var dcServers = ServerData.GetServers(selectedDc);
        UIConstants.StyledCombo("##server", selectedServer.Length > 0 ? selectedServer : Lang.SelectHint, srvWidth, () =>
        {
            foreach (var srv in dcServers)
            {
                if (ImGui.Selectable(srv, srv == selectedServer))
                    selectedServer = srv;
            }
        });

        ImGui.TextColored(UIConstants.TextSecondary, Lang.HousingDist);
        if (UIConstants.StyledCombo("##district", Districts, ref districtIndex, ImGui.GetContentRegionAvail().X))
            AutoDetectHouseSizeFromPlot();

        var halfW = (ImGui.GetContentRegionAvail().X - Px(8)) / 2f;
        ImGui.TextColored(UIConstants.TextSecondary, Lang.Ward);
        ImGui.SameLine(halfW + Px(8));
        ImGui.TextColored(UIConstants.TextSecondary, Lang.Plot);
        ImGui.SetNextItemWidth(halfW);
        ImGui.InputTextWithHint("##ward", "1-30", ref ward, 8);
        ImGui.SameLine(0, Px(8));
        ImGui.SetNextItemWidth(halfW);
        if (ImGui.InputTextWithHint("##plot", "1-60", ref plot, 8))
            AutoDetectHouseSizeFromPlot();

        ImGui.TextColored(UIConstants.TextSecondary, Lang.HouseSize);
        UIConstants.StyledCombo("##housesize", HouseSizeLabels, ref houseSizeIndex, ImGui.GetContentRegionAvail().X);

        ImGui.Spacing();
        UIConstants.Toggle("##nsfwVenue", ref isNsfw);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Lang.NsfwVenueTip);
        ImGui.SameLine();
        ImGui.TextColored(UIConstants.TextPrimary, Lang.NsfwVenue);
        ImGui.SameLine();
        ImGui.TextColored(UIConstants.WithAlpha(UIConstants.TextSecondary, 0.4f), $"({Lang.NsfwUncheckedHint})");

        UIConstants.Toggle("##registerOwnerId", ref registerOwnerId);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Lang.RegisterOwnerIdTip);
        ImGui.SameLine();
        ImGui.TextColored(UIConstants.TextPrimary, Lang.RegisterOwnerId);

        ImGui.Spacing();
        Field(Lang.Description, ref description, "");

        ImGui.Spacing();
        ImGui.TextColored(UIConstants.TextSecondary, Lang.VenueColors);

        void ColorField(string label, ref Vector3 vec, ref string hex)
        {
            var flags = ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoAlpha | ImGuiColorEditFlags.NoLabel;
            if (ImGui.ColorEdit3($"##{label}Pick", ref vec, flags))
                hex = $"#{(int)(vec.X * 255):x2}{(int)(vec.Y * 255):x2}{(int)(vec.Z * 255):x2}";
            ImGui.SameLine(0, Px(2));
            ImGui.SetNextItemWidth(Px(60));
            if (ImGui.InputText($"##{label}Hex", ref hex, 8))
            {
                var h = hex.TrimStart('#');
                if (h.Length == 6 && int.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var c))
                    vec = new Vector3((c >> 16 & 0xFF) / 255f, (c >> 8 & 0xFF) / 255f, (c & 0xFF) / 255f);
            }
            ImGui.SameLine(0, Px(2));
            ImGui.TextColored(UIConstants.WithAlpha(UIConstants.TextSecondary, 0.5f), label);
        }

        ColorField(Lang.ColorPrimary, ref colPriVec, ref colorPrimary);
        ImGui.SameLine(0, Px(8));
        ColorField(Lang.ColorAccent, ref colAccVec, ref colorAccent);
        ImGui.SameLine(0, Px(8));
        ColorField(Lang.ColorSecondary, ref colSecVec, ref colorSecondary);
    }

    private void DrawLinks()
    {
        ImGui.Spacing();
        using var field = FieldStyle();

        Field("Discord Invite", ref discordLink, "https://discord.gg/...");
        Field("Partake Team", ref partakeLink, "https://partake.gg/t/...");
        Field("FFXIV Venues", ref xivVenuesLink, "https://ffxivvenues.com/...");
        Field("Website", ref websiteLink, "https://...");
        ImGui.Spacing();
        Field(Lang.BannerUrl, ref bannerLink, "https://i.imgur.com/...png");
        using (ImRaii.TextWrapPos(0))
            ImGui.TextColored(UIConstants.TextMuted, Lang.BannerHint);
    }

    private static void LoadRules(List<RuleEntry> target, List<VenueRule> source)
    {
        target.Clear();
        foreach (var rule in source.Take(MaxRules))
            target.Add(new RuleEntry { IconIndex = Math.Max(0, Array.IndexOf(HouseRuleIcons.Keys, rule.Icon)), Text = rule.Text });
    }

    private void DrawRules()
    {
        ImGui.Spacing();
        using (ImRaii.TextWrapPos(0))
            ImGui.TextColored(UIConstants.TextMuted, Lang.RulesFormHint);
        ImGui.Spacing();
        using var field = FieldStyle();
        DrawRuleList("en", rules);

        ImGui.Spacing();
        ImGui.Spacing();
        ImGui.TextColored(UIConstants.Heading, Lang.RulesGerman);
        using (ImRaii.TextWrapPos(0))
            ImGui.TextColored(UIConstants.TextMuted, Lang.RulesGermanHint);
        ImGui.Spacing();
        DrawRuleList("de", rulesDe);
    }

    private static void DrawRuleList(string id, List<RuleEntry> list)
    {
        var remove = -1;
        var frameH = ImGui.GetFrameHeight();
        for (var i = 0; i < list.Count; i++)
        {
            using var scope = ImRaii.PushId($"{id}{i}");
            var rule = list[i];
            if (IconCycleButton("##ruleIcon", HouseRuleIcons.Icon(HouseRuleIcons.Keys[rule.IconIndex]), frameH))
                rule.IconIndex = (rule.IconIndex + 1) % HouseRuleIcons.Keys.Length;
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                rule.IconIndex = (rule.IconIndex + HouseRuleIcons.Keys.Length - 1) % HouseRuleIcons.Keys.Length;
            ImGui.SameLine(0, Px(6f));
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - frameH - Px(6f));
            ImGui.InputTextWithHint("##ruleText", Lang.RuleTextHint, ref rule.Text, MaxRuleLength);
            ImGui.SameLine(0, Px(6f));
            if (UIConstants.AccentButton("X##ruleDel", UIConstants.Danger, frameH))
                remove = i;
        }
        if (remove >= 0)
            list.RemoveAt(remove);
        if (list.Count < MaxRules && UIConstants.AccentButton($"{Lang.RulesAdd}##ruleAdd{id}", UIConstants.Glow, -1))
            list.Add(new RuleEntry());
    }

    private static bool IconCycleButton(string id, FontAwesomeIcon icon, float size)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, new Vector2(size));
        var hovered = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(pos, pos + new Vector2(size), ImGui.ColorConvertFloat4ToU32(hovered ? UIConstants.Hover : UIConstants.WithAlpha(UIConstants.CardBackground, 0.9f)), Px(3f));
        dl.AddRect(pos, pos + new Vector2(size), ImGui.ColorConvertFloat4ToU32(UIConstants.GlowDim), Px(3f), ImDrawFlags.None, Px(1f));
        UIConstants.DrawIconCentered(dl, UiScale.SizeOf(UiScale.IconFont) * 0.8f, pos + new Vector2(size / 2f), icon,
            ImGui.ColorConvertFloat4ToU32(UIConstants.Accent));
        if (hovered)
            ImGui.SetTooltip(Lang.RuleIconTip);
        return clicked;
    }

    private static string RulesJson(List<RuleEntry> list)
        => "[" + string.Join(",", list.Where(r => r.Text.Trim().Length > 0)
            .Select(r => $"{{\"icon\":{J(HouseRuleIcons.Keys[r.IconIndex])},\"text\":{J(r.Text.Trim())}}}")) + "]";

    private void DrawServices()
    {
        ImGui.Spacing();

        if (UIConstants.AccentButton(Lang.AddService, UIConstants.Glow, width: -1))
            services.Add(new ServiceEntry());

        ImGui.TextColored(UIConstants.WithAlpha(UIConstants.TextSecondary, 0.4f),
            Lang.CoordsTip);

        ImGui.Spacing();

        using var field = FieldStyle();
        using var colors = ImRaii.PushColor(ImGuiCol.Header, UIConstants.WithAlpha(UIConstants.Accent, 0.18f))
                                 .Push(ImGuiCol.HeaderHovered, UIConstants.WithAlpha(UIConstants.Accent, 0.28f))
                                 .Push(ImGuiCol.HeaderActive, UIConstants.WithAlpha(UIConstants.Accent, 0.38f));
        using var style = ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, UIConstants.ChipRounding);

        var removeIndex = -1;
        for (var i = 0; i < services.Count; i++)
        {
            using (ImRaii.PushId(i))
            {
                if (DrawServiceEntry(services[i], i))
                    removeIndex = i;
            }
            ImGui.Spacing();
        }
        if (removeIndex >= 0)
            services.RemoveAt(removeIndex);
    }

    private bool DrawServiceEntry(ServiceEntry svc, int index)
    {
        var label = svc.Name.Length > 0 ? svc.Name : $"Service #{index + 1}";
        if (!ImGui.CollapsingHeader(label, ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.FramePadding))
            return false;

        using var indent = ImRaii.PushIndent(4f, scaled: false);
        ImGui.TextColored(UIConstants.TextSecondary, Lang.ServiceType);
        UIConstants.StyledCombo("##type", ServiceTypeLabels, ref svc.TypeIndex, ImGui.GetContentRegionAvail().X);

        Field(Lang.ServiceName, ref svc.Name, Lang.ServiceNameHint);

        ImGui.TextColored(UIConstants.TextSecondary, Lang.Floor);
        UIConstants.StyledCombo("##floor", FloorNameLabels, ref svc.FloorIndex, ImGui.GetContentRegionAvail().X);

        ImGui.TextColored(UIConstants.TextSecondary, Lang.Coordinates);
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.6f);
        ImGui.DragFloat3("##coords", ref svc.Coords, 0.1f);
        ImGui.SameLine();

        if (UIConstants.AccentButton(Lang.UseMyPos, UIConstants.Glow))
        {
            var tracker = plugin.PositionTracker;
            var pos = tracker.LastPosition;
            svc.Coords = new Vector3(pos.X, pos.Z, pos.Y);
            var mapFloor = Array.IndexOf(FloorNames, tracker.CurrentMapFloor ?? "");
            svc.FloorIndex = !tracker.IsInsideHouse ? 3
                : mapFloor >= 0 ? mapFloor
                : pos.Y switch
                {
                    < -3.5f => 2,
                    > 6.5f  => 1,
                    _       => 0,
                };
        }

        return UIConstants.AccentButton($"{Lang.Delete}##del", UIConstants.Danger, width: -1);
    }

    private const string GoogleFormId = "1FAIpQLSeXKwEDbHQzjoOFH4o5WLTfd2K7m_KwiKp9kiWAHCxTKcpELg";
    private const string EntryClubName = "67833796";
    private const string EntryDiscordInvite = "555999458";
    private const string EntryServer = "597719214";
    private const string EntryWard = "450797006";
    private const string EntryPlot = "639140243";
    private const string EntryDiscordName = "630718754";
    private const string EntryDistrict = "1416277688";
    private const string EntryDescription = "2104768768";
    private const string EntryColorPrimary = "588634657";
    private const string EntryColorAccent = "2109226808";
    private const string EntryColorSecondary = "2052616594";
    private const string EntryPartakeLink = "511286024";
    private const string EntryXivVenuesLink = "1619807229";
    private const string EntryWebsiteLink = "442188574";
    private const string EntryServicesJson = "1317194279";

    private void DrawExport()
    {
        ImGui.Spacing();
        using var wrap = ImRaii.TextWrapPos(0);

        var identityKnown = IdentityKnown();
        var valid = clubName.Length > 0 && (identityKnown || discordName.Length > 0) && selectedDc.Length > 0 && selectedServer.Length > 0 && ward.Length > 0 && plot.Length > 0;
        if (!valid)
        {
            ImGui.TextColored(UIConstants.WithAlpha(UIConstants.Danger, 0.8f), Lang.FillRequired);
            ImGui.Spacing();
        }

        ImGui.TextColored(UIConstants.Heading, Lang.OptForm);
        ImGui.TextColored(UIConstants.WithAlpha(UIConstants.TextSecondary, 0.5f),
            identityKnown ? Lang.OptFormDescVerified : Lang.OptFormDesc);
        ImGui.Spacing();

        var formBlue = new Vector4(0.2f, 0.5f, 1f, 1f);
        if (UIConstants.AccentButton(Lang.OpenForm, formBlue, width: -1))
        {
            if (!valid)
            {
                plugin.Toasts.Show(Lang.ToastRequiredFieldsMissing, ToastKind.Warning, 3.0);
            }
            else
            {
                var formUrl = GenerateGoogleFormUrl();
                UIConstants.OpenUrl(formUrl);
                copied = true; copiedTime = ImGui.GetTime(); copiedWhat = Lang.FormOpened;
            }
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.TextColored(UIConstants.Glow, identityKnown ? Lang.SendUpdate : Lang.OptDiscord);
        ImGui.TextColored(UIConstants.WithAlpha(UIConstants.TextSecondary, 0.5f),
            identityKnown ? Lang.SendUpdateDesc : Lang.OptDiscordDesc);
        ImGui.Spacing();

        var jsonCopied = copyJsonStart > 0 && (ImGui.GetTime() - copyJsonStart) < 3.0;
        if (jsonCopied)
        {
            UIConstants.AccentButton($"{Lang.Copied}##copyJson", UIConstants.Success, width: -1, disabled: true);
        }
        else if (UIConstants.AccentButton($"{Lang.CopyJson}##copyJson", UIConstants.Accent, width: -1))
        {
            if (!valid)
            {
                plugin.Toasts.Show(Lang.ToastRequiredFieldsMissing, ToastKind.Warning, 3.0);
            }
            else
            {
                ImGui.SetClipboardText(FormatJson());
                copyJsonStart = ImGui.GetTime();
                plugin.Toasts.Show(Lang.ToastJsonCopied, ToastKind.Success, 2.0);
            }
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.TextColored(UIConstants.WithAlpha(UIConstants.TextSecondary, 0.5f), Lang.Preview);
        using var childBg = ImRaii.PushColor(ImGuiCol.ChildBg, UIConstants.WithAlpha(UIConstants.CardBackground, 0.3f));
        using var scrollbar = UIConstants.ScrollbarStyle();
        using var child = ImRaii.Child("##preview", new Vector2(-1, 140), true);
        if (!child) return;

        using var previewWrap = ImRaii.TextWrapPos(0);
        ImGui.TextColored(UIConstants.WithAlpha(UIConstants.TextSecondary, 0.6f), FormatJson());
    }

    private string GenerateGoogleFormUrl()
    {
        var baseUrl = $"https://docs.google.com/forms/d/e/{GoogleFormId}/viewform";
        var p = new List<string>
        {
            $"entry.{EntryClubName}={Uri.EscapeDataString(clubName)}",
            $"entry.{EntryDiscordInvite}={Uri.EscapeDataString(discordLink)}",
            $"entry.{EntryServer}={Uri.EscapeDataString($"{selectedDc} - {selectedServer}")}",
            $"entry.{EntryWard}={Uri.EscapeDataString(ward)}",
            $"entry.{EntryPlot}={Uri.EscapeDataString(plot)}",
            $"entry.{EntryDiscordName}={Uri.EscapeDataString(discordName)}",
            $"entry.{EntryDistrict}={Uri.EscapeDataString(Districts[districtIndex])}",
            $"entry.{EntryDescription}={Uri.EscapeDataString(description)}",
            $"entry.{EntryColorPrimary}={Uri.EscapeDataString(colorPrimary)}",
            $"entry.{EntryColorAccent}={Uri.EscapeDataString(colorAccent)}",
            $"entry.{EntryColorSecondary}={Uri.EscapeDataString(colorSecondary)}",
            $"entry.{EntryPartakeLink}={Uri.EscapeDataString(partakeLink)}",
            $"entry.{EntryXivVenuesLink}={Uri.EscapeDataString(xivVenuesLink)}",
            $"entry.{EntryWebsiteLink}={Uri.EscapeDataString(websiteLink)}",
            $"entry.{EntryServicesJson}={Uri.EscapeDataString(FormatServicesJson())}",
        };
        return $"{baseUrl}?{string.Join("&", p)}";
    }

    private string FormatServicesJson()
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        var sb = new System.Text.StringBuilder();
        sb.Append("{");
        sb.Append($"\"nsfw\":{(isNsfw ? "true" : "false")},");
        if (bannerLink.Trim().Length > 0)
            sb.Append($"\"banner\":{Newtonsoft.Json.JsonConvert.ToString(bannerLink.Trim())},");
        if (registerOwnerId)
        {
            var ownerIdHash = OwnerIdHelper.ComputeHash(VenueMapperPlugin.PlayerState.ContentId);
            sb.Append($"\"ownerIdHash\":{Newtonsoft.Json.JsonConvert.ToString(ownerIdHash)},");
        }
        if (rules.Any(r => r.Text.Trim().Length > 0))
            sb.Append($"\"rules\":{RulesJson(rules)},");
        if (rulesDe.Any(r => r.Text.Trim().Length > 0))
            sb.Append($"\"rulesDe\":{RulesJson(rulesDe)},");
        sb.Append("\"services\":[");
        for (var i = 0; i < services.Count; i++)
        {
            var s = services[i];
            if (i > 0) sb.Append(",");
            sb.Append($"{{\"type\":\"{ServiceTypes[s.TypeIndex]}\",\"name\":{Newtonsoft.Json.JsonConvert.ToString(s.Name)},\"floor\":\"{FloorNames[s.FloorIndex]}\",\"x\":{s.Coords.X.ToString("F1", ci)},\"y\":{s.Coords.Y.ToString("F1", ci)},\"z\":{s.Coords.Z.ToString("F1", ci)}}}");
        }
        sb.Append("]}");
        return sb.ToString();
    }

    private static IDisposable FieldStyle() => UIConstants.Scope(
        ImRaii.PushColor(ImGuiCol.FrameBg, UIConstants.WithAlpha(UIConstants.CardBackground, 0.9f))
              .Push(ImGuiCol.Border, UIConstants.GlowDim),
        ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, Px(1f)));

    private static void Field(string label, ref string value, string hint)
    {
        ImGui.TextColored(UIConstants.TextSecondary, label);
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint($"##{label}", hint, ref value, 256);
    }

    private static string J(string s) => Newtonsoft.Json.JsonConvert.ToString(s);

    private string FormatJson()
    {
        var isUpdate = loadedVenueId.Length > 0;
        var venueId = isUpdate ? loadedVenueId : clubName.ToLowerInvariant().Replace(" ", "");

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("{");
        sb.AppendLine($"  \"type\": {J(isUpdate ? "update" : "new")},");
        sb.AppendLine($"  \"venueId\": {J(venueId)},");
        if (registerOwnerId)
        {
            var ownerIdHash = OwnerIdHelper.ComputeHash(VenueMapperPlugin.PlayerState.ContentId);
            sb.AppendLine($"  \"ownerIdHash\": {J(ownerIdHash)},");
        }
        sb.AppendLine($"  \"name\": {J(clubName)},");
        sb.AppendLine($"  \"address\": {J($"{selectedDc} - {selectedServer} - {Districts[districtIndex]} - Ward {ward} - Plot {plot}")},");
        sb.AppendLine($"  \"datacenter\": {J(selectedDc)},");
        sb.AppendLine($"  \"server\": {J(selectedServer)},");
        sb.AppendLine($"  \"houseSize\": {J(HouseSizeKeys[houseSizeIndex])},");
        sb.AppendLine($"  \"ward\": {(int.TryParse(ward, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var wardNum) ? wardNum : 0)},");
        sb.AppendLine($"  \"plot\": {(int.TryParse(plot, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var plotNum) ? plotNum : 0)},");
        sb.AppendLine($"  \"nsfw\": {(isNsfw ? "true" : "false")},");
        sb.AppendLine($"  \"description\": {J(description)},");
        if (bannerLink.Trim().Length > 0)
            sb.AppendLine($"  \"banner\": {J(bannerLink.Trim())},");
        if (rules.Any(r => r.Text.Trim().Length > 0))
            sb.AppendLine($"  \"rules\": {RulesJson(rules)},");
        if (rulesDe.Any(r => r.Text.Trim().Length > 0))
            sb.AppendLine($"  \"rulesDe\": {RulesJson(rulesDe)},");
        var floorNames = new[] { "ground" }.Concat(services.Select(s => FloorNames[s.FloorIndex])).Distinct().ToList();
        sb.AppendLine("  \"availableFloors\": [" + string.Join(", ", floorNames.Select(J)) + "],");
        sb.AppendLine("  \"colors\": {");
        sb.AppendLine($"    \"primary\": {J(colorPrimary)},");
        sb.AppendLine($"    \"accent\": {J(colorAccent)},");
        sb.AppendLine($"    \"secondary\": {J(colorSecondary)}");
        sb.AppendLine("  },");
        sb.AppendLine("  \"links\": {");
        sb.AppendLine($"    \"discord\": {J(discordLink)},");
        sb.AppendLine($"    \"partake\": {J(partakeLink)},");
        sb.AppendLine($"    \"ffxivvenues\": {J(xivVenuesLink)},");
        sb.AppendLine($"    \"website\": {J(websiteLink)}");
        sb.AppendLine("  },");
        sb.AppendLine("  \"floors\": [");
        for (var fi = 0; fi < floorNames.Count; fi++)
        {
            var floorName = floorNames[fi];
            sb.AppendLine($"    {{ \"floor\": \"{floorName}\", \"services\": [");
            var svcs = services.Where(s => FloorNames[s.FloorIndex] == floorName).ToList();
            for (var si = 0; si < svcs.Count; si++)
            {
                var s = svcs[si];
                var comma = si < svcs.Count - 1 ? "," : "";
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                sb.AppendLine($"      {{ \"type\": \"{ServiceTypes[s.TypeIndex]}\", \"label\": {Newtonsoft.Json.JsonConvert.ToString(s.Name)}, \"x\": {s.Coords.X.ToString("F2", ci)}, \"y\": {s.Coords.Y.ToString("F2", ci)}, \"z\": {s.Coords.Z.ToString("F2", ci)} }}{comma}");
            }
            var fcomma = fi < floorNames.Count - 1 ? "," : "";
            sb.AppendLine($"    ] }}{fcomma}");
        }
        sb.AppendLine("  ]");
        sb.AppendLine("}");
        return sb.ToString();
    }

    public void Dispose() { }

    private class ServiceEntry
    {
        public int TypeIndex;
        public string Name = "";
        public int FloorIndex;
        public Vector3 Coords;
    }

    private class RuleEntry
    {
        public int IconIndex;
        public string Text = "";
    }
}
