using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using VenueMapper.Services;
using static VenueMapper.UI.UiScale;

namespace VenueMapper.UI;

public class UpdateNotesWindow : VmWindow, IDisposable
{
    private const string DiscordUrl = "https://discord.com/invite/agKWEzK5nR";
    private const string KofiUrl = "https://ko-fi.com/sunnysofficial";

    private static float FrameCut => Px(14f);
    private static float BannerH => Px(104f);
    private static float PadX => Px(18f);
    private const float IconBox = 36f;
    private const float TagColumn = 72f;

    private static readonly Random Rng = new();

    private readonly VenueMapperPlugin plugin;
    private readonly IFontHandle titleFont;
    private readonly string? iconPath = FindIcon();
    private readonly HashSet<string> expandedVersions = new();
    private readonly List<VersionGroup> groups = BuildGroups(false);
    private readonly List<VersionGroup> testingGroups = BuildGroups(true);
    private uint artTerritory = 339;
    private NotesTab tab;

    private enum NotesTab { Changelog, Testing, Credits }
    private double hackerModeStart = -1;
    private double hackerTitleLoopStart = -1;

    private sealed record VersionEntry(string Ver, string Date, List<(string Ver, string Date)> Hotfixes);
    private sealed record VersionGroup(string Series, List<VersionEntry> Versions);
    private sealed record Credit(string Name, string? Author, Func<string> Role, string? Url);

    public UpdateNotesWindow(VenueMapperPlugin plugin)
        : base("Update Notes###VenueMapperUpdateNotes",
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoCollapse |
            ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.plugin = plugin;
        Size = new Vector2(540, 700);
        SizeCondition = ImGuiCond.Always;
        titleFont = VenueMapperPlugin.PluginInterface.UiBuilder.FontAtlas.NewGameFontHandle(
            new GameFontStyle(GameFontFamilyAndSize.Jupiter23));
    }

    private static List<VersionGroup> BuildGroups(bool testing)
    {
        var mains = new List<VersionEntry>();
        var byVersion = new Dictionary<string, VersionEntry>();
        foreach (var (ver, date) in Enumerable.Reverse(ChangelogData.Versions))
        {
            var parsed = ChangelogData.ParseVersion(ver);
            if (parsed.Revision > 0 && !ChangelogData.TestingVersions.Contains(ver) && byVersion.TryGetValue($"v{parsed.Major}.{parsed.Minor}.{parsed.Build}", out var parent))
            {
                parent.Hotfixes.Insert(0, (ver, date));
                continue;
            }
            var entry = new VersionEntry(ver, date, new List<(string, string)>());
            mains.Add(entry);
            byVersion[ver] = entry;
        }
        mains.Reverse();

        var groups = new List<VersionGroup>();
        foreach (var entry in mains.Where(e => ChangelogData.TestingVersions.Contains(e.Ver) == testing))
        {
            var parsed = ChangelogData.ParseVersion(entry.Ver);
            var series = $"{parsed.Major}.{parsed.Minor}";
            if (groups.Count == 0 || groups[^1].Series != series)
                groups.Add(new VersionGroup(series, new List<VersionEntry>()));
            groups[^1].Versions.Add(entry);
        }
        return groups;
    }

    public void Open(string? version = null)
    {
        expandedVersions.Clear();
        var testingBuild = ChangelogData.IsTestingBuild;
        var target = version
            ?? (testingBuild && testingGroups.Count > 0 && testingGroups[0].Versions.Count > 0 ? testingGroups[0].Versions[0].Ver : null)
            ?? (groups.Count > 0 && groups[0].Versions.Count > 0 ? groups[0].Versions[0].Ver : null);
        if (target != null) expandedVersions.Add(target);
        artTerritory = HousingData.WardTerritory((HousingDistrict)Rng.Next(1, 6));
        tab = testingBuild || (target != null && ChangelogData.TestingVersions.Contains(target)) ? NotesTab.Testing : NotesTab.Changelog;
        IsOpen = true;
    }

    public override void OnClose()
    {
        if (!plugin.Configuration.PendingWhatsNew) return;
        plugin.Configuration.PendingWhatsNew = false;
        plugin.Configuration.Save();
    }

    protected override void OnPreDraw()
    {
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Vector4.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(PadX, Px(12f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
    }

    protected override void OnPostDraw()
    {
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor();
    }

    public ScreenRect LastRect { get; private set; }

    public override void Draw()
    {
        LastRect = ScreenRect.FromCurrentWindow();
        try
        {
            var dl = ImGui.GetWindowDrawList();
            var min = ImGui.GetWindowPos();
            var max = min + ImGui.GetWindowSize();
            var alpha = ImGui.GetStyle().Alpha;
            var rgb = plugin.EasterEggManager.IsRgbOverloadActive;

            UIConstants.DrawHudFrame(dl, min, max, FrameCut, alpha, rgb, grip: false);
            DrawBanner(dl, min, max);
            if (rgb)
            {
                UIConstants.Chamfer(dl, min + new Vector2(0.5f, 0.5f), max - new Vector2(0.5f, 0.5f), FrameCut);
                dl.PathStroke(U32(UIConstants.WithAlpha(UIConstants.Accent, alpha)), ImDrawFlags.Closed, 3f);
            }
            else
            {
                UIConstants.DrawFrameCorner(dl, min, FrameCut, alpha);
            }

            using (ImRaii.Disabled(UIConstants.IsHackerBooting))
            {
                DrawCloseButton(min, max);
                DrawHeader(dl, min);
                DrawTabs();
                DrawBody();
                DrawFooter();
            }

            HackerModeOverlay.Draw(ref hackerModeStart, ref hackerTitleLoopStart, WindowName, 30f, FrameCut, 20f, 4f);
        }
        catch (Exception ex) { VenueMapperPlugin.Log.Error(ex, "[VenueMapper] UpdateNotesWindow draw failed"); }
    }

    private static uint U32(Vector4 c) => ImGui.ColorConvertFloat4ToU32(c);

    private void DrawBanner(ImDrawListPtr dl, Vector2 winMin, Vector2 winMax)
    {
        var min = winMin + new Vector2(1f, 1f);
        var max = new Vector2(winMax.X - Px(1f), winMin.Y + BannerH);
        var art = VenueBanner.GameArt(plugin, artTerritory);

        if (art != null)
        {
            var (uv0, uv1) = VenueBanner.CoverUv(art, max - min);
            Vector2 Uv(Vector2 p) => uv0 + (p - min) / (max - min) * (uv1 - uv0);
            var cutX = min.X + FrameCut;
            var cutY = min.Y + FrameCut;
            dl.AddImage(art.Handle, new Vector2(cutX, min.Y), max, Uv(new Vector2(cutX, min.Y)), uv1);
            var a = new Vector2(min.X, cutY);
            var b = new Vector2(cutX, min.Y);
            var c = new Vector2(cutX, max.Y);
            var d = new Vector2(min.X, max.Y);
            dl.AddImageQuad(art.Handle, a, b, c, d, Uv(a), Uv(b), Uv(c), Uv(d));
            dl.AddRectFilled(min + new Vector2(FrameCut, 0f), max, U32(UIConstants.WithAlpha(UIConstants.Background, 0.2f)));
        }
        else
        {
            dl.AddRectFilledMultiColor(new Vector2(min.X + FrameCut, min.Y), max,
                U32(UIConstants.Mix(UIConstants.PanelRaised, UIConstants.Accent, 0.12f)),
                U32(UIConstants.PanelRaised), U32(UIConstants.PanelRaised), U32(UIConstants.PanelRaised));
        }
        VenueBanner.DrawFade(dl, min, max, 0.25f);

        const string title = "VENUE MAPPER";
        using (titleFont.Push())
        {
            var font = ImGui.GetFont();
            var size = ImGui.GetFontSize();
            var ts = ImGui.CalcTextSize(title);
            var pos = new Vector2((min.X + max.X - ts.X) / 2f, min.Y + BannerH * 0.36f - ts.Y / 2f);
            dl.AddText(font, size, pos + Px(0f, 1.5f), U32(new Vector4(0f, 0f, 0f, 0.8f)), title);
            dl.AddText(font, size, pos, U32(UIConstants.TextPrimary), title);
        }
    }

    private void DrawCloseButton(Vector2 min, Vector2 max)
    {
        var size = Px(24f);
        var pos = new Vector2(max.X - size - Px(10f), min.Y + Px(10f));
        ImGui.SetCursorScreenPos(pos);
        var clicked = ImGui.InvisibleButton("##unClose", new Vector2(size, size));
        var hovered = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(pos, pos + new Vector2(size, size), U32(UIConstants.WithAlpha(hovered ? UIConstants.Hover : UIConstants.Background, hovered ? 0.95f : 0.55f)), Px(3f));
        UIConstants.DrawIconCentered(dl, UiScale.SizeOf(UiScale.IconFont), pos + new Vector2(size / 2f), FontAwesomeIcon.Times,
            U32(hovered ? UIConstants.TextPrimary : UIConstants.TextSecondary));
        if (hovered) ImGui.SetTooltip(Lang.Close);
        if (clicked) IsOpen = false;
    }

    private void DrawHeader(ImDrawListPtr dl, Vector2 winMin)
    {
        var lineH = ImGui.GetTextLineHeight();
        var boxMin = new Vector2(winMin.X + PadX, winMin.Y + BannerH + Px(6f));
        var boxMax = boxMin + new Vector2(IconBox, IconBox);

        var icon = PluginIcon();
        if (icon != null)
            dl.AddImage(icon.Handle, boxMin, boxMax);
        else
            HudIcons.Crystal(dl, (boxMin + boxMax) / 2f, IconBox * 0.6f, U32(UIConstants.Accent));

        var textX = boxMax.X + Px(10f);
        var titleY = boxMin.Y + (IconBox - lineH * 2f - Px(2f)) / 2f;
        dl.AddText(new Vector2(textX, titleY), U32(UIConstants.TextPrimary), Lang.UpdateNotes);
        var pillEnd = DrawPill(dl, new Vector2(textX + ImGui.CalcTextSize(Lang.UpdateNotes).X + Px(8f), titleY), ChangelogData.PluginVersion, UIConstants.Heading);
        if (ChangelogData.IsTestingBuild)
            DrawPill(dl, new Vector2(pillEnd + Px(6f), titleY), Lang.TestingTag, UIConstants.Warning, true);
        dl.AddText(new Vector2(textX, titleY + lineH + Px(2f)), U32(UIConstants.TextMuted), Lang.UpdateTagline);

        ImGui.SetCursorScreenPos(new Vector2(winMin.X + PadX, boxMax.Y + Px(10f)));
    }

    private IDalamudTextureWrap? PluginIcon()
        => iconPath != null && VenueMapperPlugin.TextureProvider.GetFromFile(iconPath).TryGetWrap(out var wrap, out _) ? wrap : null;

    private static string? FindIcon()
    {
        var dir = Path.GetDirectoryName(VenueMapperPlugin.PluginInterface.AssemblyLocation.FullName);
        if (dir == null) return null;
        var path = Path.Combine(dir, "images", "icon.png");
        return File.Exists(path) ? path : null;
    }

    private static float DrawPill(ImDrawListPtr dl, Vector2 pos, string text, Vector4 color, bool animated = false)
    {
        var padX = Px(7f);
        var ts = ImGui.CalcTextSize(text);
        var min = new Vector2(pos.X, pos.Y);
        var max = new Vector2(pos.X + ts.X + padX * 2f, pos.Y + ts.Y);
        var r = (max.Y - min.Y) / 2f;
        if (animated)
        {
            var pulse = UIConstants.WarnPulse;
            dl.AddRectFilled(min, max, U32(UIConstants.WithAlpha(color, 0.06f + 0.12f * pulse)), r);
            UIConstants.DrawShine(dl, min, max, 0.22f);
            dl.AddRect(min, max, U32(UIConstants.WithAlpha(color, 0.35f + 0.45f * pulse)), r, ImDrawFlags.None, Px(1f));
        }
        else
            dl.AddRect(min, max, U32(UIConstants.WithAlpha(color, 0.5f)), r, ImDrawFlags.None, Px(1f));
        dl.AddText(new Vector2(pos.X + padX, pos.Y), U32(color), text);
        return max.X;
    }

    private void DrawTabs()
    {
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var tabH = Px(26f);

        if (TabButton("##unTabLog", Lang.ChangelogTab, tab == NotesTab.Changelog))
            tab = NotesTab.Changelog;
        ImGui.SameLine(0, Px(18f));
        if (TabButton("##unTabTesting", Lang.TestingTab, tab == NotesTab.Testing, UIConstants.Warning))
            tab = NotesTab.Testing;
        ImGui.SameLine(0, Px(18f));
        if (TabButton("##unTabCredits", Lang.CreditsTab, tab == NotesTab.Credits))
            tab = NotesTab.Credits;

        dl.AddLine(new Vector2(start.X, start.Y + tabH), new Vector2(start.X + width, start.Y + tabH), U32(UIConstants.Line), Px(1f));
        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + tabH + Px(8f)));
    }

    private static bool TabButton(string id, string label, bool active, Vector4? accent = null)
    {
        var textSize = ImGui.CalcTextSize(label);
        var size = new Vector2(textSize.X, Px(26f));
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        var col = active || hovered ? UIConstants.TextPrimary : UIConstants.TextMuted;
        dl.AddText(new Vector2(pos.X, pos.Y + (size.Y - textSize.Y) / 2f - Px(1f)), U32(col), label);
        if (active)
            dl.AddRectFilled(new Vector2(pos.X, pos.Y + size.Y - Px(2f)), new Vector2(pos.X + size.X, pos.Y + size.Y), U32(accent ?? UIConstants.Accent));
        return clicked;
    }

    private float FooterHeight => ImGui.GetFrameHeight() + Px(20f);

    private void DrawBody()
    {
        var height = ImGui.GetContentRegionAvail().Y - FooterHeight;
        using var scrollbar = UIConstants.ScrollbarStyle();
        using var child = ImRaii.Child("##unBody", new Vector2(-1, height));
        if (!child) return;

        switch (tab)
        {
            case NotesTab.Credits:
                DrawCredits();
                break;
            case NotesTab.Testing:
                DrawTestingInfo();
                DrawVersions(testingGroups, true);
                break;
            default:
                DrawVersions(groups, false);
                break;
        }
    }

    private void DrawVersions(List<VersionGroup> list, bool testing)
    {
        var first = true;
        var latestShown = testing;
        foreach (var group in list)
        {
            SeriesHeader(group.Series, first);
            first = false;
            foreach (var entry in group.Versions)
            {
                DrawVersionCard(entry, !latestShown, testing);
                latestShown = true;
            }
        }
    }

    private void DrawTestingInfo()
    {
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X - Px(8f);
        var pad = Px(10f);

        dl.ChannelsSplit(2);
        dl.ChannelsSetCurrent(1);
        ImGui.SetCursorScreenPos(start + new Vector2(pad, Px(4f)));
        using (ImRaii.Group())
        {
            SectionTitle(Lang.TestingInfoTitle, FontAwesomeIcon.Flask);
            using (ImRaii.TextWrapPos(ImGui.GetCursorPosX() + width - pad * 2f))
            {
                ImGui.TextColored(UIConstants.TextSecondary, Lang.TestingInfoText);
                ImGui.Dummy(Px(0, 2f));
                ImGui.TextColored(UIConstants.TextPrimary, Lang.TestingInfoHowTitle);
                ImGui.TextColored(UIConstants.TextSecondary, Lang.TestingInfoStep1);
                ImGui.TextColored(UIConstants.TextSecondary, Lang.TestingInfoStep2);
                ImGui.Dummy(Px(0, 2f));
                ImGui.TextColored(UIConstants.TextMuted, Lang.TestingInfoMerged);
            }
            ImGui.Dummy(Px(0, 2f));
            if (UIConstants.AccentButton($"{Lang.TestingReport}##unTestingInfoReport", UIConstants.Warning))
                UIConstants.OpenUrl(TestingNoticeWindow.IssuesUrl);
            ImGui.Dummy(Px(0, 2f));
        }
        var end = new Vector2(start.X + width, ImGui.GetItemRectMax().Y + Px(4f));

        dl.ChannelsSetCurrent(0);
        dl.AddRectFilled(start, end, U32(UIConstants.Mix(UIConstants.PanelRaised, UIConstants.Warning, 0.06f)), Px(3f));
        dl.AddRect(start, end, U32(UIConstants.WithAlpha(UIConstants.Warning, 0.45f)), Px(3f), ImDrawFlags.None, Px(1f));
        dl.AddRectFilled(new Vector2(start.X, start.Y + Px(4f)), new Vector2(start.X + Px(2f), end.Y - Px(4f)), U32(UIConstants.Warning));
        dl.ChannelsMerge();

        ImGui.SetCursorScreenPos(new Vector2(start.X, end.Y + Px(8f)));
        ImGui.Dummy(Vector2.Zero);
    }

    private static bool DrawInfoNote(ImDrawListPtr dl, float right, FontAwesomeIcon icon, Vector4 color, string text, string? link, string id)
    {
        ImGui.Dummy(Px(0, 4f));
        var pos = ImGui.GetCursorScreenPos();
        var pad = Px(8f);
        var iconFont = UiScale.IconFont;
        var iconSize = UiScale.SizeOf(iconFont) * 0.8f;
        var lineH = ImGui.GetTextLineHeight();
        var textX = pos.X + pad + iconSize + Px(8f);
        var wrapW = right - pad - textX;
        var textH = ImGui.CalcTextSize(text, false, wrapW).Y;
        var linkSize = link != null ? ImGui.CalcTextSize(link) : Vector2.Zero;
        var boxMax = new Vector2(right, pos.Y + pad + textH + (link != null ? Px(4f) + linkSize.Y : 0f) + pad);

        dl.AddRectFilled(pos, boxMax, U32(UIConstants.WithAlpha(color, 0.08f)), Px(3f));
        dl.AddRect(pos, boxMax, U32(UIConstants.WithAlpha(color, 0.4f)), Px(3f), ImDrawFlags.None, Px(1f));
        dl.AddText(iconFont, iconSize, new Vector2(pos.X + pad, pos.Y + pad + (lineH - iconSize) / 2f), U32(color), icon.ToIconString());
        dl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), new Vector2(textX, pos.Y + pad), U32(UIConstants.TextPrimary), text, wrapW);

        var clicked = false;
        if (link != null)
        {
            var linkPos = new Vector2(textX, pos.Y + pad + textH + Px(4f));
            ImGui.SetCursorScreenPos(linkPos);
            clicked = ImGui.InvisibleButton(id, linkSize);
            var hovered = ImGui.IsItemHovered();
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var linkCol = U32(hovered ? UIConstants.TextPrimary : color);
            dl.AddText(linkPos, linkCol, link);
            dl.AddLine(new Vector2(linkPos.X, linkPos.Y + linkSize.Y), new Vector2(linkPos.X + linkSize.X, linkPos.Y + linkSize.Y), linkCol, Px(1f));
        }

        ImGui.SetCursorScreenPos(new Vector2(pos.X, boxMax.Y));
        ImGui.Dummy(Px(0, 4f));
        return clicked;
    }

    private static void SeriesHeader(string series, bool first)
    {
        if (!first) ImGui.Dummy(Px(0, 4f));
        ImGui.TextColored(UIConstants.Heading, series);
        ImGui.Dummy(Px(0, 1f));
    }

    private void DrawVersionCard(VersionEntry entry, bool latest, bool testing)
    {
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X - Px(8f);
        var lineH = ImGui.GetTextLineHeight();
        var headerH = lineH + Px(14f);
        var hasNotes = ChangelogData.Changelogs.ContainsKey(entry.Ver) || entry.Hotfixes.Count > 0;
        var expanded = hasNotes && expandedVersions.Contains(entry.Ver);

        dl.ChannelsSplit(2);
        dl.ChannelsSetCurrent(1);

        if (ImGui.InvisibleButton($"##unVer{entry.Ver}", new Vector2(width, headerH)) && hasNotes)
        {
            if (!expandedVersions.Remove(entry.Ver))
                expandedVersions.Add(entry.Ver);
        }
        var hovered = hasNotes && ImGui.IsItemHovered();
        var bottom = ImGui.GetItemRectMax().Y;

        var y = start.Y + (headerH - lineH) / 2f;
        var x = start.X + Px(10f);
        if (hasNotes)
        {
            var chevron = (expanded ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight).ToIconString();
            var iconFont = UiScale.IconFont;
            var iconSize = UiScale.SizeOf(iconFont) * 0.65f;
            dl.AddText(iconFont, iconSize, new Vector2(x, start.Y + (headerH - iconSize) / 2f),
                U32(hovered ? UIConstants.Accent : UIConstants.TextMuted), chevron);
        }
        x += 16f;
        dl.AddText(new Vector2(x, y), U32(testing ? UIConstants.Warning : UIConstants.TextPrimary), entry.Ver);
        x += ImGui.CalcTextSize(entry.Ver).X + Px(8f);
        if (latest)
        {
            dl.AddText(new Vector2(x, y), U32(UIConstants.Heading), Lang.LatestBadge);
            x += ImGui.CalcTextSize(Lang.LatestBadge).X + Px(8f);
        }
        var release = testing ? ChangelogData.ReleaseOf(entry.Ver) : null;
        if (testing)
            x = DrawSolidPill(dl, new Vector2(x, y), Lang.TestingTitle.ToUpperInvariant(), FontAwesomeIcon.Flask, UIConstants.Warning) + Px(6f);
        if (release != null)
            x = DrawPill(dl, new Vector2(x, y), Lang.IncludedIn(release), UIConstants.Success) + Px(6f);
        foreach (var (hotfix, _) in entry.Hotfixes)
        {
            var badge = Lang.HotfixBadge(hotfix.TrimStart('v'));
            var bs = ImGui.CalcTextSize(badge);
            var bMin = new Vector2(x, y);
            var bMax = new Vector2(x + bs.X + Px(12f), y + bs.Y);
            dl.AddRect(bMin, bMax, U32(UIConstants.LineStrong), bs.Y / 2f, ImDrawFlags.None, Px(1f));
            dl.AddText(new Vector2(x + Px(6f), y), U32(UIConstants.TextSecondary), badge);
            x = bMax.X + Px(6f);
        }

        var dw = ImGui.CalcTextSize(entry.Date).X;
        dl.AddText(new Vector2(start.X + width - Px(10f) - dw, y), U32(UIConstants.TextMuted), entry.Date);

        if (expanded)
        {
            dl.AddLine(new Vector2(start.X + Px(10f), start.Y + headerH), new Vector2(start.X + width - Px(10f), start.Y + headerH),
                U32(UIConstants.Line), 1f);
            ImGui.Dummy(Px(0, 2f));
            var wrapX = ImGui.GetCursorPosX() + width - Px(12f);
            using (ImRaii.PushIndent(26f, scaled: false))
            {
                if (testing && release == null)
                    DrawTestingNote(dl, start.X + width - Px(12f));
                else if (testing)
                    DrawInfoNote(dl, start.X + width - Px(12f), FontAwesomeIcon.CheckCircle, UIConstants.Success, Lang.IncludedInNote(release!), null, $"##unInc{entry.Ver}");
                else if (ChangelogData.TestingIncludedIn(entry.Ver) is { Count: > 0 } included
                         && DrawInfoNote(dl, start.X + width - Px(12f), FontAwesomeIcon.Flask, UIConstants.Warning,
                             included.Count == 1 ? Lang.IncludesTestingOne(included[0]) : Lang.IncludesTesting(included[0], included[^1]),
                             Lang.ShowTestingTab, $"##unShowTesting{entry.Ver}"))
                {
                    tab = NotesTab.Testing;
                    expandedVersions.Clear();
                    expandedVersions.Add(included[^1]);
                }
                if (ChangelogData.Changelogs.TryGetValue(entry.Ver, out var sections))
                    DrawSections(sections, wrapX, entry.Ver);
                foreach (var (hotfix, date) in entry.Hotfixes)
                {
                    if (!ChangelogData.Changelogs.TryGetValue(hotfix, out var hotfixSections)) continue;
                    ImGui.Dummy(Px(0, 2f));
                    var lineStart = ImGui.GetCursorScreenPos();
                    DrawDashedLine(dl, lineStart.X, start.X + width - Px(12f), lineStart.Y);
                    ImGui.Dummy(Px(0, 4f));
                    SectionTitle(Lang.HotfixHeader(hotfix.TrimStart('v'), date), FontAwesomeIcon.Wrench);
                    DrawSections(hotfixSections, wrapX, hotfix, false);
                }
            }
            ImGui.Dummy(Px(0, 6f));
            bottom = ImGui.GetItemRectMax().Y;
        }

        var end = new Vector2(start.X + width, bottom);
        dl.ChannelsSetCurrent(0);
        var fill = testing ? UIConstants.Mix(UIConstants.PanelRaised, UIConstants.Warning, 0.06f) : UIConstants.PanelRaised;
        dl.AddRectFilled(start, end, U32(hovered ? UIConstants.Mix(fill, UIConstants.Hover, 0.6f) : fill), Px(3f));
        if (testing)
            DrawHazardStripes(dl, start, new Vector2(end.X, start.Y + headerH));
        var border = testing ? UIConstants.WithAlpha(UIConstants.Warning, 0.3f + 0.3f * UIConstants.WarnPulse)
            : latest ? UIConstants.WithAlpha(UIConstants.Heading, 0.35f) : UIConstants.LineStrong;
        dl.AddRect(start, end, U32(border), Px(3f), ImDrawFlags.None, Px(1f));
        if (latest || testing)
            dl.AddRectFilled(new Vector2(start.X, start.Y + Px(4f)), new Vector2(start.X + Px(2f), end.Y - Px(4f)),
                U32(testing ? UIConstants.WithAlpha(UIConstants.Warning, 0.55f + 0.45f * UIConstants.WarnPulse) : UIConstants.Accent));
        dl.ChannelsMerge();

        ImGui.SetCursorScreenPos(new Vector2(start.X, end.Y + Px(5f)));
        ImGui.Dummy(Vector2.Zero);
    }

    private static void DrawDashedLine(ImDrawListPtr dl, float x0, float x1, float y)
    {
        var col = U32(UIConstants.LineStrong);
        for (var x = x0; x < x1; x += Px(7f))
            dl.AddLine(new Vector2(x, y), new Vector2(MathF.Min(x + Px(4f), x1), y), col, Px(1f));
    }

    internal static float DrawSolidPill(ImDrawListPtr dl, Vector2 pos, string text, FontAwesomeIcon icon, Vector4 color)
    {
        var padX = Px(7f);
        var ts = ImGui.CalcTextSize(text);
        var iconFont = UiScale.IconFont;
        var iconSize = UiScale.SizeOf(iconFont) * 0.7f;
        var max = new Vector2(pos.X + padX * 2f + iconSize + Px(5f) + ts.X, pos.Y + ts.Y);
        dl.AddRectFilled(pos, max, U32(color), (max.Y - pos.Y) / 2f);
        UIConstants.DrawShine(dl, pos, max, 0.45f);
        var ink = U32(UIConstants.PanelRaised);
        dl.AddText(iconFont, iconSize, new Vector2(pos.X + padX, pos.Y + (ts.Y - iconSize) / 2f), ink, icon.ToIconString());
        dl.AddText(new Vector2(pos.X + padX + iconSize + Px(5f), pos.Y), ink, text);
        return max.X;
    }

    private static void DrawHazardStripes(ImDrawListPtr dl, Vector2 min, Vector2 max)
    {
        var step = Px(14f);
        var band = Px(6f);
        var h = max.Y - min.Y;
        var col = U32(UIConstants.WithAlpha(UIConstants.Warning, 0.07f));
        var offset = (float)(ImGui.GetTime() * Px(12f) % step);
        dl.PushClipRect(min, max, true);
        for (var x = min.X - h - step + offset; x < max.X; x += step)
        {
            dl.AddQuadFilled(new Vector2(x, max.Y), new Vector2(x + band, max.Y),
                new Vector2(x + band + h, min.Y), new Vector2(x + h, min.Y), col);
        }
        dl.PopClipRect();
    }

    internal static void DrawTestingNote(ImDrawListPtr dl, float right)
    {
        ImGui.Dummy(Px(0, 4f));
        var pos = ImGui.GetCursorScreenPos();
        var pad = Px(8f);
        var iconFont = UiScale.IconFont;
        var iconSize = UiScale.SizeOf(iconFont) * 0.8f;
        var lineH = ImGui.GetTextLineHeight();
        var textX = pos.X + pad + iconSize + Px(8f);
        var linkSize = ImGui.CalcTextSize(Lang.TestingReport);
        var noteW = ImGui.CalcTextSize(Lang.TestingCardNote).X;
        var inline = textX + noteW + Px(12f) + linkSize.X <= right - pad;
        var wrapW = inline ? noteW + Px(1f) : right - pad - textX;
        var textH = ImGui.CalcTextSize(Lang.TestingCardNote, false, wrapW).Y;
        var boxMax = new Vector2(right, pos.Y + pad + (inline ? textH : textH + Px(4f) + linkSize.Y) + pad);

        dl.AddRectFilled(pos, boxMax, U32(UIConstants.WithAlpha(UIConstants.Warning, 0.10f)), Px(3f));
        var pulse = UIConstants.WarnPulse;
        DrawHazardStripes(dl, pos, boxMax);
        dl.AddRect(pos, boxMax, U32(UIConstants.WithAlpha(UIConstants.Warning, 0.3f + 0.4f * pulse)), Px(3f), ImDrawFlags.None, Px(1f));
        dl.AddText(iconFont, iconSize, new Vector2(pos.X + pad, pos.Y + pad + (lineH - iconSize) / 2f),
            U32(UIConstants.WithAlpha(UIConstants.Warning, 0.6f + 0.4f * pulse)), FontAwesomeIcon.ExclamationTriangle.ToIconString());
        dl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), new Vector2(textX, pos.Y + pad), U32(UIConstants.TextPrimary), Lang.TestingCardNote, wrapW);

        var linkPos = inline
            ? new Vector2(right - pad - linkSize.X, pos.Y + pad)
            : new Vector2(textX, pos.Y + pad + textH + Px(4f));
        ImGui.SetCursorScreenPos(linkPos);
        if (ImGui.InvisibleButton("##unTestingReport", linkSize))
            UIConstants.OpenUrl(TestingNoticeWindow.IssuesUrl);
        var linkHovered = ImGui.IsItemHovered();
        if (linkHovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var linkCol = U32(linkHovered ? UIConstants.TextPrimary : UIConstants.Warning);
        dl.AddText(linkPos, linkCol, Lang.TestingReport);
        dl.AddLine(new Vector2(linkPos.X, linkPos.Y + linkSize.Y), new Vector2(linkPos.X + linkSize.X, linkPos.Y + linkSize.Y), linkCol, Px(1f));

        ImGui.SetCursorScreenPos(new Vector2(pos.X, boxMax.Y));
        ImGui.Dummy(Px(0, 4f));
    }

    private static void SectionTitle(string title, FontAwesomeIcon? icon = null)
    {
        ImGui.Dummy(Px(0, 3f));
        if (icon is { } glyph)
        {
            var dl = ImGui.GetWindowDrawList();
            var pos = ImGui.GetCursorScreenPos();
            var lineH = ImGui.GetTextLineHeight();
            var iconFont = UiScale.IconFont;
            var size = UiScale.SizeOf(iconFont) * 0.8f;
            dl.AddText(iconFont, size, new Vector2(pos.X, pos.Y + (lineH - size) / 2f), U32(UIConstants.Accent), glyph.ToIconString());
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + size + Px(7f));
        }
        using (ImRaii.PushColor(ImGuiCol.Text, UIConstants.Heading))
            ImGui.TextUnformatted(title.ToUpperInvariant());
    }

    private static FontAwesomeIcon SectionIcon(string? englishTitle) => englishTitle switch
    {
        null                                       => FontAwesomeIcon.Wrench,
        "New Look"                                 => FontAwesomeIcon.PaintBrush,
        "Directory"                                => FontAwesomeIcon.List,
        "3D Markers"                               => FontAwesomeIcon.Cube,
        "Venues"                                   => FontAwesomeIcon.Store,
        "Festivals"                                => FontAwesomeIcon.Flag,
        "Gardens"                                  => FontAwesomeIcon.Leaf,
        "Location & Map"                           => FontAwesomeIcon.MapMarkedAlt,
        "Events & Schedules"                       => FontAwesomeIcon.CalendarAlt,
        "Security"                                 => FontAwesomeIcon.ShieldAlt,
        "Notifications"                            => FontAwesomeIcon.Bell,
        "Quick Popup"                              => FontAwesomeIcon.Bolt,
        "Venue Details"                            => FontAwesomeIcon.InfoCircle,
        "Owner Verification" or "Owner Setup"      => FontAwesomeIcon.IdCard,
        "Setup Wizard"                             => FontAwesomeIcon.Magic,
        _                                          => FontAwesomeIcon.Star,
    };

    private static int TagOrder(string tag) => tag switch
    {
        "ADDED"    => 0,
        "IMPROVED" => 1,
        "CHANGED"  => 2,
        "FIXED"    => 3,
        "REMOVED"  => 4,
        _          => 5,
    };

    private static string TagWord(string tag) => tag switch
    {
        "ADDED"    => Lang.TagNew,
        "IMPROVED" => Lang.TagBetter,
        "CHANGED"  => Lang.TagChanged,
        "FIXED"    => Lang.TagFixed,
        "REMOVED"  => Lang.TagRemoved,
        _          => "",
    };

    private static readonly Vector4 FixedColor = UIConstants.HexToVec4("#B49CFF");

    private static Vector4 TagColor(string tag) => tag switch
    {
        "ADDED"    => UIConstants.Success,
        "IMPROVED" => UIConstants.Accent,
        "CHANGED"  => UIConstants.Warning,
        "FIXED"    => FixedColor,
        "REMOVED"  => UIConstants.Danger,
        _          => UIConstants.TextMuted,
    };

    private static void TagPill(string tag)
    {
        var word = TagWord(tag);
        if (word.Length == 0) return;
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeight();
        var color = TagColor(tag);
        var font = ImGui.GetFont();
        var size = ImGui.GetFontSize() * 0.82f;
        var textW = ImGui.CalcTextSize(word).X * 0.82f;
        var pillW = TagColumn - Px(10f);
        var min = new Vector2(pos.X, pos.Y + Px(1f));
        var max = new Vector2(pos.X + pillW, pos.Y + lineH);
        dl.AddRectFilled(min, max, U32(UIConstants.WithAlpha(color, 0.14f)), Px(3f));
        dl.AddRect(min, max, U32(UIConstants.WithAlpha(color, 0.35f)), Px(3f), ImDrawFlags.None, Px(1f));
        dl.AddText(font, size, new Vector2(pos.X + (pillW - textW) / 2f, pos.Y + (lineH - size) / 2f + 0.5f), U32(color), word);
        ImGui.Dummy(new Vector2(pillW, lineH));
    }

    private static readonly HashSet<string> CollapsedSections = new();

    private static bool SectionHeader(string id, string title, FontAwesomeIcon icon, int count, bool collapsed, float wrapX)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeight();
        var width = MathF.Max(wrapX - ImGui.GetCursorPosX(), Px(40f));
        var height = lineH + Px(6f);
        var clicked = ImGui.InvisibleButton(id, new Vector2(width, height));
        var hovered = ImGui.IsItemHovered();
        if (hovered)
            dl.AddRectFilled(pos - Px(4f, 0f), pos + new Vector2(width, height), U32(UIConstants.WithAlpha(UIConstants.Hover, 0.7f)), Px(3f));

        var y = pos.Y + (height - lineH) / 2f;
        var iconFont = UiScale.IconFont;
        var iconSize = UiScale.SizeOf(iconFont) * 0.8f;
        dl.AddText(iconFont, iconSize, new Vector2(pos.X, pos.Y + (height - iconSize) / 2f), U32(UIConstants.Accent), icon.ToIconString());
        var x = pos.X + iconSize + Px(7f);
        var text = title.ToUpperInvariant();
        dl.AddText(new Vector2(x, y), U32(UIConstants.Heading), text);
        x += ImGui.CalcTextSize(text).X + Px(8f);
        if (collapsed)
            dl.AddText(new Vector2(x, y), U32(UIConstants.TextMuted), count.ToString());

        var chevron = (collapsed ? FontAwesomeIcon.ChevronRight : FontAwesomeIcon.ChevronDown).ToIconString();
        var chevronSize = UiScale.SizeOf(iconFont) * 0.6f;
        dl.AddText(iconFont, chevronSize, new Vector2(pos.X + width - chevronSize - Px(4f), pos.Y + (height - chevronSize) / 2f),
            U32(hovered ? UIConstants.Accent : UIConstants.TextMuted), chevron);
        return clicked;
    }

    internal static void DrawSections(ChangelogSection[] sections, float wrapX, string key, bool showUntitled = true)
    {
        var german = ChangelogData.CurrentLanguage == "DE";
        var first = true;
        foreach (var section in sections)
        {
            var title = german && section.TitleDE != null ? section.TitleDE : section.Title;
            if (title == null && showUntitled && sections.Length > 1)
                title = Lang.MoreChanges;

            if (!first)
            {
                ImGui.Dummy(Px(0, 2f));
                var linePos = ImGui.GetCursorScreenPos();
                var lineEnd = linePos.X + MathF.Max(wrapX - ImGui.GetCursorPosX(), 0f);
                ImGui.GetWindowDrawList().AddLine(linePos, new Vector2(lineEnd, linePos.Y), U32(UIConstants.LineStrong), Px(1f));
                ImGui.Dummy(Px(0, 2f));
            }
            first = false;

            var sectionKey = $"{key}|{section.Title ?? "more"}";
            var collapsed = CollapsedSections.Contains(sectionKey);
            if (title != null)
            {
                if (SectionHeader($"##sec{sectionKey}", title, SectionIcon(section.Title), section.Entries.Length, collapsed, wrapX))
                {
                    if (!CollapsedSections.Remove(sectionKey))
                        CollapsedSections.Add(sectionKey);
                }
                if (collapsed) continue;
            }

            foreach (var entry in section.Entries.OrderBy(e => TagOrder(e.Tag)))
            {
                var lineStartX = ImGui.GetCursorPosX();
                TagPill(entry.Tag);
                ImGui.SameLine(lineStartX + TagColumn);
                using (ImRaii.Group())
                using (ImRaii.TextWrapPos(wrapX))
                    ImGui.TextColored(UIConstants.TextSecondary, german && entry.TextDE != null ? entry.TextDE : entry.Text);
                ImGui.Dummy(Px(0, 1f));
            }
        }
    }
    private static readonly Credit[] Libraries =
    [
        new("Dalamud", "goatcorp", () => Lang.CreditsDalamud, "https://github.com/goatcorp/Dalamud"),
        new("Pictomancy", "sourpuh", () => Lang.CreditsPictomancy, "https://github.com/sourpuh/ffxiv_pictomancy"),
        new("Lifestream", "NightmareXIV", () => Lang.CreditsLifestream, "https://github.com/NightmareXIV/Lifestream"),
        new("FFXIVClientStructs", "aers", () => Lang.CreditsClientStructs, "https://github.com/aers/FFXIVClientStructs"),
        new("Lumina", "NotAdam", () => Lang.CreditsLumina, "https://github.com/NotAdam/Lumina"),
    ];

    private static readonly Credit[] DataSources =
    [
        new("Partake", null, () => Lang.CreditsPartake, "https://www.partake.gg"),
        new("FFXIVVenues", null, () => Lang.CreditsXivVenues, "https://ffxivvenues.com"),
    ];

    private static readonly Credit Developer =
        new("SunnysOfficial", null, () => "Venue Mapper", "https://github.com/SunnysTTV/VenueMapperXIV");

    private static readonly Credit[] Artwork =
    [
        new("Hultay", null, () => Lang.CreditsLogo, null),
    ];

    private void DrawCredits()
    {
        SectionTitle(Lang.CreditsDeveloper);
        CreditRow(Developer);

        SectionTitle(Lang.CreditsArtwork);
        foreach (var credit in Artwork)
            CreditRow(credit);

        SectionTitle(Lang.CreditsLibraries);
        foreach (var credit in Libraries)
            CreditRow(credit);

        SectionTitle(Lang.CreditsData);
        foreach (var credit in DataSources)
            CreditRow(credit);

        SectionTitle(Lang.CreditsCommunity);
        var width = ImGui.GetContentRegionAvail().X - Px(8f);
        using (ImRaii.TextWrapPos(ImGui.GetCursorPosX() + width))
            ImGui.TextColored(UIConstants.TextSecondary, Lang.CreditsCommunityText);
        ImGui.Dummy(Px(0, 2f));
        if (UIConstants.AccentButton($"{Lang.Website}##unSite", tooltip: SiteLinks.Host))
            UIConstants.OpenUrl(SiteLinks.Home);
        ImGui.SameLine(0, Px(6f));
        if (UIConstants.AccentButton($"{Lang.DiscordServer}##unDiscord"))
            UIConstants.OpenUrl(DiscordUrl);
        ImGui.SameLine(0, Px(6f));
        if (UIConstants.AccentButton($"{Lang.SupportKofi}##unKofi", UIConstants.Rose))
            UIConstants.OpenUrl(KofiUrl);
        ImGui.Dummy(Px(0, 6f));
    }

    private static void CreditRow(Credit credit)
    {
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X - Px(8f);
        var lineH = ImGui.GetTextLineHeight();
        var height = lineH + Px(12f);
        var end = start + new Vector2(width, height);

        var clicked = ImGui.InvisibleButton($"##unCredit{credit.Name}", new Vector2(width, height));
        var hovered = credit.Url != null && ImGui.IsItemHovered();
        if (hovered)
            dl.AddRectFilled(start, end, U32(UIConstants.Hover), Px(3f));

        var y = start.Y + Px(6f);
        dl.AddText(new Vector2(start.X + Px(8f), y), U32(hovered ? UIConstants.Accent : UIConstants.TextPrimary), credit.Name);
        var x = start.X + Px(8f) + ImGui.CalcTextSize(credit.Name).X + Px(6f);
        if (credit.Author != null)
        {
            dl.AddText(new Vector2(x, y), U32(UIConstants.TextMuted), credit.Author);
            x += ImGui.CalcTextSize(credit.Author).X + Px(6f);
        }
        var role = credit.Role();
        dl.AddText(new Vector2(end.X - Px(30f) - ImGui.CalcTextSize(role).X, y), U32(UIConstants.TextSecondary), role);

        if (credit.Url == null) return;

        var link = FontAwesomeIcon.ExternalLinkAlt.ToIconString();
        var iconFont = UiScale.IconFont;
        var iconSize = UiScale.SizeOf(iconFont) * 0.75f;
        dl.AddText(iconFont, iconSize, new Vector2(end.X - Px(10f) - iconSize, start.Y + (height - iconSize) / 2f),
            U32(hovered ? UIConstants.Accent : UIConstants.TextMuted), link);

        if (hovered)
            ImGui.SetTooltip(credit.Url);
        if (clicked)
            UIConstants.OpenUrl(credit.Url);
    }

    private void DrawFooter()
    {
        var dl = ImGui.GetWindowDrawList();
        var winPos = ImGui.GetWindowPos();
        var winW = ImGui.GetWindowSize().X;
        var y = ImGui.GetCursorScreenPos().Y + Px(2f);
        dl.AddLine(new Vector2(winPos.X + PadX, y), new Vector2(winPos.X + winW - PadX, y), U32(UIConstants.Line), Px(1f));

        var buttonW = Px(180f);
        ImGui.SetCursorScreenPos(new Vector2(winPos.X + (winW - buttonW) / 2f, y + Px(9f)));
        if (UIConstants.AccentButton($"{Lang.WhatsNewGotIt}##unGotIt", width: buttonW))
            IsOpen = false;
    }

    public void Dispose() => titleFont.Dispose();
}
