using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using VenueMapper.Services;

namespace VenueMapper.UI;

public abstract class VmWindow : Window
{
    private int seenRevision = -1;
    private float seenScale = 1f;
    private Vector2? baseSize;
    private Vector2? appliedSize;
    private ImGuiCond baseCondition;
    private bool restoreCondition;
    private WindowSizeConstraints? baseConstraints;
    private WindowSizeConstraints? appliedConstraints;

    protected VmWindow(string name, ImGuiWindowFlags flags = ImGuiWindowFlags.None, bool forceMainWindow = false)
        : base(name, flags, forceMainWindow)
    {
    }

    public sealed override void PreDraw()
    {
        FrameTimer.WindowStart();
        ScaleSize();
        OnPreDraw();
    }

    public sealed override void PostDraw()
    {
        OnPostDraw();
        RestoreSize();
        FrameTimer.WindowEnd(WindowName);
    }

    protected virtual void OnPreDraw()
    {
    }

    protected virtual void OnPostDraw()
    {
    }

    private void ScaleSize()
    {
        var user = UiScale.User;
        baseSize = Size;
        baseConstraints = SizeConstraints;
        restoreCondition = false;

        if (seenRevision != UiScale.Revision)
        {
            var ratio = user / seenScale;
            var first = seenRevision < 0;
            seenRevision = UiScale.Revision;
            seenScale = user;
            if (!first && ratio != 1f && !Flags.HasFlag(ImGuiWindowFlags.AlwaysAutoResize))
            {
                var current = ImGuiP.FindWindowByName(WindowName);
                if (!current.IsNull)
                {
                    baseCondition = SizeCondition;
                    restoreCondition = true;
                    Size = current.Size * ratio / (ImGuiHelpers.GlobalScale * user);
                    SizeCondition = ImGuiCond.Always;
                }
            }
        }

        if (user != 1f && Size is { } size)
            Size = size * user;
        if (user != 1f && SizeConstraints is { } c)
            SizeConstraints = new WindowSizeConstraints { MinimumSize = Limit(c.MinimumSize, user), MaximumSize = Limit(c.MaximumSize, user) };
        appliedSize = Size;
        appliedConstraints = SizeConstraints;
    }

    private static Vector2 Limit(Vector2 value, float user)
        => new(value.X < 100000f ? value.X * user : value.X, value.Y < 100000f ? value.Y * user : value.Y);

    private void RestoreSize()
    {
        if (Size == appliedSize)
            Size = baseSize;
        if (restoreCondition && SizeCondition == ImGuiCond.Always && Size == baseSize)
            SizeCondition = baseCondition;
        if (Equals(SizeConstraints, appliedConstraints))
            SizeConstraints = baseConstraints;
    }
}
