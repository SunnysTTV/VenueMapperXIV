using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static VenueMapper.UI.UiScale;

namespace VenueMapper.UI;

public sealed class TestingNoticeWindow : HudWindow
{
    public const string IssuesUrl = "https://github.com/SunnysTTV/VenueMapperXIV/issues";

    public TestingNoticeWindow(VenueMapperPlugin plugin)
        : base(plugin, "TestingNotice", new Vector2(440, 270))
    {
        IsOpen = false;
    }

    protected override string Title => Lang.TestingTitle;

    protected override void DrawBody()
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var iconSize = Px(26f);
        UIConstants.DrawIconCentered(dl, iconSize, pos + new Vector2(iconSize / 2f, iconSize / 2f), FontAwesomeIcon.Flask,
            ImGui.ColorConvertFloat4ToU32(UIConstants.Warning));
        ImGui.SetCursorScreenPos(new Vector2(pos.X + iconSize + Px(10f), pos.Y + (iconSize - ImGui.GetTextLineHeight()) / 2f));
        ImGui.TextColored(UIConstants.Warning, $"{Lang.TestingHeading} ({ChangelogData.PluginVersion})");
        ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + iconSize + Px(8f)));

        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
        ImGui.TextColored(UIConstants.TextPrimary, Lang.TestingBody);
        ImGui.Spacing();
        ImGui.TextColored(UIConstants.TextSecondary, Lang.TestingBack);
        ImGui.PopTextWrapPos();

        ImGui.Spacing();
        ImGui.Spacing();
        var half = (ImGui.GetContentRegionAvail().X - Px(8f)) / 2f;
        if (UIConstants.AccentButton(Lang.TestingReport, UIConstants.Warning, half))
            UIConstants.OpenUrl(IssuesUrl);
        ImGui.SameLine(0, Px(8f));
        if (UIConstants.AccentButton(Lang.TestingGotIt, UIConstants.Accent, half))
            IsOpen = false;
    }
}
