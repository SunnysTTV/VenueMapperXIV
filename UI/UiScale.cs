using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;

namespace VenueMapper.UI;

public static class UiScale
{
    public static readonly float[] Steps = [0.5f, 0.75f, 1f, 1.25f, 1.5f];
    private const float LargeScale = 1.5f;

    private static IFontAtlas? atlas;
    private static IFontHandle? largeText;
    private static IFontHandle? largeIcon;
    private static ImFontPtr frameIconFont;
    private static bool frameIconReady;
    private static IDisposable? pushedFont;
    private static int pushedStyles;
    private static ImFontPtr scaledDefault;
    private static ImFontPtr scaledDefaultIcon;
    private static ImFontPtr scaledLarge;
    private static ImFontPtr scaledLargeIcon;
    private static bool defaultsScaled;
    private static bool largeScaled;
    private static IPluginLog? log;
    private static string lastState = string.Empty;

    public static float User { get; private set; } = 1f;
    public static float S => ImGuiHelpers.GlobalScale * User;
    public static int Revision { get; private set; }

    public static float Px(float value) => value * S;
    public static Vector2 Px(float x, float y) => new(x * S, y * S);
    public static Vector2 Px(Vector2 value) => value * S;

    public static ImFontPtr IconFont
        => frameIconReady ? frameIconFont : UiBuilder.IconFont;

    public static float IconSize => SizeOf(IconFont);

    public static unsafe float SizeOf(ImFontPtr font)
        => font.Handle == null ? 0f : font.FontSize * (font.Scale > 0f ? font.Scale : 1f);

    public static string DebugInfo => lastState.Length > 0 ? lastState : $"{User * 100:0}%";

    public static void Init(IUiBuilder uiBuilder, float scale, IPluginLog pluginLog)
    {
        atlas = uiBuilder.CreateFontAtlas(FontAtlasAutoRebuildMode.Async, true, "VenueMapper interface size");
        log = pluginLog;
        Set(scale);
    }

    public static float Snap(float scale)
    {
        var best = 1f;
        foreach (var step in Steps)
            if (MathF.Abs(step - scale) < MathF.Abs(best - scale)) best = step;
        return best;
    }

    public static void Set(float scale)
    {
        scale = Snap(scale);
        if (scale > 1f) EnsureLarge();
        if (scale == User) return;
        User = scale;
        Revision++;
    }

    public static void Prepare() => EnsureLarge();

    private static void EnsureLarge()
    {
        if (atlas == null || largeText != null) return;
        using (atlas.SuppressAutoRebuild())
        {
            largeText = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk => tk.AddDalamudDefaultFont(-LargeScale)));
            largeIcon = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                tk.AddFontAwesomeIconFont(new SafeFontConfig { SizePx = UiBuilder.DefaultFontSizePx * LargeScale })));
        }
    }

    public static unsafe void Begin()
    {
        frameIconReady = false;
        if (User == 1f)
        {
            TrackState(true);
            return;
        }

        var largeReady = User > 1f && largeText is { Available: true } && largeIcon is { Available: true };
        if (largeReady)
        {
            var factor = User / LargeScale;
            using (largeIcon!.Push())
                scaledLargeIcon = ImGui.GetFont();
            pushedFont = largeText!.Push();
            scaledLarge = ImGui.GetFont();
            scaledLarge.Scale = factor;
            scaledLargeIcon.Scale = factor;
            largeScaled = true;
            ImGui.PushFont(scaledLarge);
            frameIconFont = scaledLargeIcon;
            frameIconReady = true;
        }
        else
        {
            scaledDefault = ImGui.GetFont();
            scaledDefaultIcon = UiBuilder.IconFont;
            if (scaledDefault.Handle != null) scaledDefault.Scale = User;
            if (scaledDefaultIcon.Handle != null && scaledDefaultIcon.Handle != scaledDefault.Handle) scaledDefaultIcon.Scale = User;
            defaultsScaled = true;
            ImGui.PushFont(scaledDefault);
        }
        TrackState(largeReady || User < 1f);

        var style = ImGui.GetStyle();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, style.WindowPadding * User);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, style.FramePadding * User);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, style.ItemSpacing * User);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemInnerSpacing, style.ItemInnerSpacing * User);
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, style.CellPadding * User);
        ImGui.PushStyleVar(ImGuiStyleVar.IndentSpacing, style.IndentSpacing * User);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, style.ScrollbarSize * User);
        ImGui.PushStyleVar(ImGuiStyleVar.GrabMinSize, style.GrabMinSize * User);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, style.WindowMinSize * User);
        pushedStyles = 9;
    }

    public static unsafe void End()
    {
        if (pushedStyles > 0)
        {
            ImGui.PopStyleVar(pushedStyles);
            pushedStyles = 0;
        }
        if (largeScaled)
        {
            ImGui.PopFont();
            scaledLarge.Scale = 1f;
            scaledLargeIcon.Scale = 1f;
            largeScaled = false;
        }
        pushedFont?.Dispose();
        pushedFont = null;
        if (defaultsScaled)
        {
            ImGui.PopFont();
            if (scaledDefault.Handle != null) scaledDefault.Scale = 1f;
            if (scaledDefaultIcon.Handle != null) scaledDefaultIcon.Scale = 1f;
            defaultsScaled = false;
        }
        frameIconReady = false;
    }

    private static void TrackState(bool sharp)
    {
        var state = User == 1f
            ? $"100% (revision {Revision}), default fonts"
            : User < 1f
                ? $"{User * 100:0}% (revision {Revision}), default fonts scaled down"
                : $"{User * 100:0}% (revision {Revision}), {(sharp ? "large font scaled down" : "large font loading, default fonts scaled up")}";
        if (state == lastState) return;
        lastState = state;
        log?.Debug($"[VenueMapper] UI scale {state}");
    }

    public static void Dispose()
    {
        End();
        largeText?.Dispose();
        largeIcon?.Dispose();
        largeText = null;
        largeIcon = null;
        atlas?.Dispose();
        atlas = null;
        User = 1f;
    }
}
