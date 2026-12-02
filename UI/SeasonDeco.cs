using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using VenueMapper.Models;
using static VenueMapper.UI.UiScale;

namespace VenueMapper.UI;

public static class SeasonDeco
{
    private const int MaxParticles = 48;
    private const float BaseAlpha = 0.75f;

    private static readonly Vector4 MoonColor = new(1f, 0.93f, 0.78f, 1f);
    private static readonly Vector4 GrassColor = new(0.49f, 0.79f, 0.45f, 1f);
    private static readonly Vector4 StemColor = new(0.42f, 0.55f, 0.24f, 1f);
    private static readonly Vector4 FaceColor = new(1f, 0.86f, 0.35f, 1f);

    public static Season? Current { get; private set; }
    public static bool Animated { get; private set; } = true;

    private static string? colorsFor;
    private static Vector4[] palette = [Vector4.One];

    public static void Apply(Season? season, bool animated)
    {
        Current = season;
        Animated = animated;
        if (season == null || season.Id == colorsFor) return;
        colorsFor = season.Id;
        var list = new List<Vector4>();
        foreach (var hex in season.Colors)
        {
            if (string.IsNullOrWhiteSpace(hex) || hex.Length is not (7 or 9) || hex[0] != '#') continue;
            try
            {
                list.Add(UIConstants.HexToVec4(hex));
            }
            catch (FormatException)
            {
            }
        }
        palette = list.Count > 0 ? list.ToArray() : [Vector4.One];
    }

    public static void Draw(ImDrawListPtr dl, Vector2 min, Vector2 max, float alpha = 1f, float cut = 0f)
    {
        var season = Current;
        if (season == null || UIConstants.OverrideMode != ColorOverrideMode.None) return;
        var size = max - min;
        if (size.X < Px(60f) || size.Y < Px(60f)) return;

        var t = Animated ? (float)ImGui.GetTime() : 0f;
        var a = BaseAlpha * alpha;
        var count = Math.Clamp((int)(size.X * size.Y / (Px(85f) * Px(85f))), 10, MaxParticles);

        dl.PushClipRect(min + Px(1f, 1f), max - Px(1f, 1f), true);
        var first = dl.VtxBuffer.Size;
        Tint(dl, min, max, size, a);
        switch (season.Effect)
        {
            case "snow": Snow(dl, min, max, size, t, a, count); break;
            case "bats": Halloween(dl, min, max, size, t, a, count); break;
            case "sparks": Fireworks(dl, min, max, size, t, a, count); break;
            case "hearts": Hearts(dl, min, max, size, t, a, count); break;
            case "petals": Blossoms(dl, min, size, t, a, count); break;
            case "eggs": Easter(dl, min, max, size, t, a); break;
            case "confetti": Birthday(dl, min, max, size, t, a, count); break;
            case "fireflies": Fireflies(dl, min, size, t, a, count); break;
        }
        if (cut > 0f)
            KeepInsideCorners(dl, first, min, max, cut + Px(1f));
        dl.PopClipRect();
    }

    private static void KeepInsideCorners(ImDrawListPtr dl, int first, Vector2 min, Vector2 max, float cut)
    {
        var end = dl.VtxBuffer.Size;
        for (var i = first; i < end; i++)
        {
            ref var vertex = ref dl.VtxBuffer.Ref(i);
            var p = vertex.Pos;
            var topLeft = p.X - min.X + (p.Y - min.Y);
            if (topLeft < cut)
                p += new Vector2((cut - topLeft) / 2f);
            var bottomRight = max.X - p.X + (max.Y - p.Y);
            if (bottomRight < cut)
                p -= new Vector2((cut - bottomRight) / 2f);
            vertex.Pos = p;
        }
    }

    private static void Tint(ImDrawListPtr dl, Vector2 min, Vector2 max, Vector2 size, float a)
    {
        var top = U32(palette[0], a * 0.2f);
        var clear = U32(palette[0], 0f);
        dl.AddRectFilledMultiColor(min, new Vector2(max.X, min.Y + size.Y * 0.3f), top, top, clear, clear);
        var low = U32(palette[^1], a * 0.12f);
        var lowClear = U32(palette[^1], 0f);
        dl.AddRectFilledMultiColor(new Vector2(min.X, max.Y - size.Y * 0.2f), max, lowClear, lowClear, low, low);
    }

    private static float H(int i, int k)
    {
        unchecked
        {
            var x = (uint)(i * 374761393 + k * 668265263 + 1442695041);
            x = (x ^ (x >> 13)) * 1274126177u;
            x ^= x >> 16;
            return (x & 0xFFFFFF) / (float)0x1000000;
        }
    }

    private static float Fract(float v) => v - MathF.Floor(v);

    private static Vector4 Color(int i) => palette[(i % palette.Length + palette.Length) % palette.Length];

    private static uint U32(Vector4 c, float alpha) => ImGui.ColorConvertFloat4ToU32(UIConstants.WithAlpha(c, Math.Clamp(alpha, 0f, 1f)));

    private static Vector2 Rot(Vector2 v, float angle)
    {
        var (s, c) = MathF.SinCos(angle);
        return new Vector2(v.X * c - v.Y * s, v.X * s + v.Y * c);
    }

    private static void Glow(ImDrawListPtr dl, Vector2 c, float r, Vector4 color, float alpha)
    {
        dl.AddCircleFilled(c, r, U32(color, alpha * 0.12f), 20);
        dl.AddCircleFilled(c, r * 0.65f, U32(color, alpha * 0.16f), 18);
        dl.AddCircleFilled(c, r * 0.35f, U32(color, alpha * 0.22f), 14);
    }

    private static void Ellipse(ImDrawListPtr dl, Vector2 c, float rx, float ry, float angle, uint col, int segments = 20)
    {
        for (var j = 0; j < segments; j++)
        {
            var phi = j / (float)segments * MathF.Tau;
            dl.PathLineTo(c + Rot(new Vector2(MathF.Cos(phi) * rx, MathF.Sin(phi) * ry), angle));
        }
        dl.PathFillConvex(col);
    }

    private static void Drift(ImDrawListPtr dl, Vector2 min, Vector2 max, float height, float amp, float phase, Vector4 top, Vector4 bottom, float alpha)
    {
        var step = Px(5f);
        var topCol = U32(top, alpha);
        var bottomCol = U32(bottom, alpha * 0.55f);
        for (var x = min.X; x < max.X; x += step)
        {
            var rel = (x - min.X) / UiScale.S;
            var h = Px(height) + MathF.Sin(0.007f * rel + phase) * Px(amp) + MathF.Sin(0.019f * rel + 2f * phase) * Px(amp) * 0.4f;
            dl.AddRectFilledMultiColor(new Vector2(x, max.Y - h), new Vector2(x + step + 0.5f, max.Y), topCol, topCol, bottomCol, bottomCol);
        }
    }

    private static void Snowflake(ImDrawListPtr dl, Vector2 c, float r, float angle, uint col, float thickness)
    {
        for (var k = 0; k < 6; k++)
        {
            var dir = Rot(new Vector2(0, -1), angle + k * MathF.PI / 3f);
            var tip = c + dir * r;
            dl.AddLine(c, tip, col, thickness);
            var mid = c + dir * (r * 0.55f);
            dl.AddLine(mid, mid + Rot(dir, 0.75f) * (r * 0.32f), col, thickness);
            dl.AddLine(mid, mid + Rot(dir, -0.75f) * (r * 0.32f), col, thickness);
        }
        dl.AddCircleFilled(c, thickness * 1.2f, col, 8);
    }

    private static void Snow(ImDrawListPtr dl, Vector2 min, Vector2 max, Vector2 size, float t, float a, int count)
    {
        var white = palette[0];
        var ice = palette.Length > 1 ? palette[1] : palette[0];
        for (var i = 0; i < count; i++)
        {
            var depth = i % 4 == 0 ? 2 : i % 2 == 0 ? 1 : 0;
            var r = depth == 2 ? Px(5f + 4f * H(i, 3)) : depth == 1 ? Px(2.2f + 1.6f * H(i, 3)) : Px(1.2f + 1f * H(i, 3));
            var speed = depth == 2 ? 0.05f : depth == 1 ? 0.032f : 0.02f;
            var fall = Fract(H(i, 2) + t * speed * (0.8f + 0.4f * H(i, 4)));
            var x = min.X + Fract(H(i, 1)) * size.X + MathF.Sin(t * (0.6f + 0.3f * depth) + i) * Px(8f + 10f * H(i, 6));
            var y = min.Y - Px(12f) + fall * (size.Y + Px(24f));
            var col = Color(i);
            if (depth == 2)
            {
                var alpha = a * (0.7f + 0.3f * H(i, 5));
                Glow(dl, new Vector2(x, y), r * 1.6f, col, alpha * 0.4f);
                Snowflake(dl, new Vector2(x, y), r, t * 0.6f + i, U32(col, alpha), Px(1.4f));
            }
            else
            {
                dl.AddCircleFilled(new Vector2(x, y), r, U32(col, a * (0.55f + 0.35f * H(i, 5))), 10);
            }
        }
        Drift(dl, min, max, 30f, 13f, 0.6f, white, ice, a * 0.42f);
        Drift(dl, min, max, 16f, 8f, 2.4f, white, ice, a * 0.6f);
    }

    private static void Bat(ImDrawListPtr dl, Vector2 c, float s, float flap, uint col)
    {
        Ellipse(dl, c, s * 0.16f, s * 0.24f, 0f, col, 14);
        var head = c + new Vector2(0, -s * 0.26f);
        dl.AddCircleFilled(head, s * 0.13f, col, 10);
        dl.AddTriangleFilled(head + new Vector2(-s * 0.11f, -s * 0.04f), head + new Vector2(-s * 0.06f, -s * 0.24f), head + new Vector2(-s * 0.01f, -s * 0.08f), col);
        dl.AddTriangleFilled(head + new Vector2(s * 0.11f, -s * 0.04f), head + new Vector2(s * 0.06f, -s * 0.24f), head + new Vector2(s * 0.01f, -s * 0.08f), col);
        var lift = s * (0.45f * flap - 0.15f);
        for (var side = -1; side <= 1; side += 2)
        {
            var shoulder = c + new Vector2(side * s * 0.1f, -s * 0.12f);
            Vector2 P(float x, float y) => c + new Vector2(side * x * s, y * s - lift * (x / 1.1f));
            var points = new[] { P(1.1f, -0.38f), P(0.92f, 0.12f), P(0.74f, -0.02f), P(0.55f, 0.2f), P(0.36f, 0.04f), P(0.18f, 0.22f) };
            for (var j = 0; j < points.Length - 1; j++)
                dl.AddTriangleFilled(shoulder, points[j], points[j + 1], col);
        }
    }

    private static void Pumpkin(ImDrawListPtr dl, Vector2 c, float r, Vector4 body, float a, float flicker)
    {
        Glow(dl, c, r * 2.4f, body, a * (0.8f + 0.2f * flicker));
        var dark = UIConstants.Vector4Lerp(body, new Vector4(0.2f, 0.08f, 0f, 1f), 0.35f);
        Ellipse(dl, c + new Vector2(-r * 0.42f, 0), r * 0.55f, r * 0.8f, 0f, U32(dark, a), 18);
        Ellipse(dl, c + new Vector2(r * 0.42f, 0), r * 0.55f, r * 0.8f, 0f, U32(dark, a), 18);
        Ellipse(dl, c, r * 0.62f, r * 0.85f, 0f, U32(body, a), 18);
        dl.AddRectFilled(c + new Vector2(-r * 0.09f, -r * 1.05f), c + new Vector2(r * 0.09f, -r * 0.75f), U32(StemColor, a), r * 0.05f);
        var face = U32(FaceColor, a * (0.75f + 0.25f * flicker));
        dl.AddTriangleFilled(c + new Vector2(-r * 0.42f, -r * 0.12f), c + new Vector2(-r * 0.12f, -r * 0.12f), c + new Vector2(-r * 0.27f, -r * 0.38f), face);
        dl.AddTriangleFilled(c + new Vector2(r * 0.12f, -r * 0.12f), c + new Vector2(r * 0.42f, -r * 0.12f), c + new Vector2(r * 0.27f, -r * 0.38f), face);
        dl.PathLineTo(c + new Vector2(-r * 0.5f, r * 0.15f));
        dl.PathLineTo(c + new Vector2(r * 0.5f, r * 0.15f));
        dl.PathLineTo(c + new Vector2(r * 0.25f, r * 0.45f));
        dl.PathLineTo(c + new Vector2(-r * 0.25f, r * 0.45f));
        dl.PathFillConvex(face);
    }

    private static void Halloween(ImDrawListPtr dl, Vector2 min, Vector2 max, Vector2 size, float t, float a, int count)
    {
        var orange = palette[0];
        var purple = palette.Length > 1 ? palette[1] : palette[0];

        var moonR = Math.Clamp(size.X * 0.06f, Px(22f), Px(46f));
        var moon = new Vector2(max.X - moonR * 2.2f, min.Y + moonR * 2.4f);
        Glow(dl, moon, moonR * 3f, MoonColor, a * (0.9f + (Animated ? 0.1f * MathF.Sin(t * 0.8f) : 0f)));
        dl.AddCircleFilled(moon, moonR, U32(MoonColor, a * 0.85f), 32);
        var crater = U32(UIConstants.Vector4Lerp(MoonColor, purple, 0.35f), a * 0.35f);
        dl.AddCircleFilled(moon + new Vector2(-moonR * 0.3f, -moonR * 0.2f), moonR * 0.22f, crater, 14);
        dl.AddCircleFilled(moon + new Vector2(moonR * 0.25f, moonR * 0.1f), moonR * 0.16f, crater, 12);
        dl.AddCircleFilled(moon + new Vector2(-moonR * 0.1f, moonR * 0.35f), moonR * 0.12f, crater, 10);

        var bats = Math.Clamp(count / 5, 4, 9);
        var batCol = U32(UIConstants.Vector4Lerp(purple, new Vector4(0.08f, 0.04f, 0.12f, 1f), 0.45f), a * 1.1f);
        for (var i = 0; i < bats; i++)
        {
            var s = Px(16f + 14f * H(i, 3));
            var dir = H(i, 6) < 0.5f ? -1f : 1f;
            var travel = Fract(H(i, 1) + t * 0.02f * (0.6f + H(i, 4)));
            var x = dir > 0 ? min.X - s + travel * (size.X + 2 * s) : max.X + s - travel * (size.X + 2 * s);
            var y = min.Y + size.Y * (0.12f + 0.38f * H(i, 2)) + (Animated ? MathF.Sin(t * 1.1f + i) * Px(10f) : 0f);
            var flap = Animated ? 0.5f + 0.5f * MathF.Sin(t * 9f + i * 2f) : 0.6f;
            Glow(dl, new Vector2(x, y), s * 1.3f, purple, a * 0.5f);
            Bat(dl, new Vector2(x, y), s, flap, batCol);
        }

        var pumpkins = Math.Clamp((int)(size.X / Px(170f)), 2, 6);
        for (var j = 0; j < pumpkins; j++)
        {
            var r = Px(11f + 6f * H(j, 8));
            var x = min.X + (j + 0.5f) / pumpkins * size.X + (H(j, 9) - 0.5f) * Px(40f);
            var flicker = Animated ? 0.5f + 0.5f * MathF.Sin(t * 6f + j * 2.3f) * MathF.Sin(t * 2.3f + j) : 0.7f;
            Pumpkin(dl, new Vector2(x, max.Y - r * 0.95f), r, orange, a, flicker);
        }
    }

    private static void Fireworks(ImDrawListPtr dl, Vector2 min, Vector2 max, Vector2 size, float t, float a, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var p = min + new Vector2(H(i, 1) * size.X, H(i, 2) * size.Y * 0.75f);
            var twinkle = Animated ? 0.3f + 0.7f * (0.5f + 0.5f * MathF.Sin(t * 2.4f + i * 1.7f)) : 0.7f;
            var l = Px(2.5f + 3.5f * H(i, 3));
            var col = U32(Color(i), a * twinkle);
            dl.AddLine(p - new Vector2(l, 0), p + new Vector2(l, 0), col, Px(1.2f));
            dl.AddLine(p - new Vector2(0, l), p + new Vector2(0, l), col, Px(1.2f));
            dl.AddCircleFilled(p, Px(1.3f), col, 6);
        }

        const float period = 3.6f;
        var slots = Math.Clamp((int)(size.X / Px(260f)), 2, 4);
        for (var slot = 0; slot < slots; slot++)
        {
            var phase = Animated ? Fract(t / period + slot / (float)slots) : 0.55f + 0.12f * slot;
            var cycle = Animated ? (int)MathF.Floor(t / period + slot / (float)slots) * 7 + slot : slot;
            var target = min + new Vector2((0.12f + 0.76f * H(cycle, 7)) * size.X, (0.15f + 0.35f * H(cycle, 8)) * size.Y);
            var color = Color(cycle);
            if (phase < 0.3f)
            {
                var q = phase / 0.3f;
                var start = new Vector2(target.X + (H(cycle, 9) - 0.5f) * Px(30f), max.Y);
                var pos = Vector2.Lerp(start, target, 1f - (1f - q) * (1f - q));
                dl.AddLine(pos, Vector2.Lerp(pos, start, 0.12f), U32(color, a * 0.8f), Px(1.6f));
                dl.AddCircleFilled(pos, Px(2f), U32(Vector4.One, a), 8);
                continue;
            }
            var b = (phase - 0.3f) / 0.7f;
            var radius = (1f - (1f - b) * (1f - b)) * Px(60f + 30f * H(cycle, 10));
            var fade = 1f - b;
            if (b < 0.25f) Glow(dl, target, radius * 1.4f, color, a * (1f - b * 4f));
            const int rays = 22;
            for (var j = 0; j < rays; j++)
            {
                var angle = j / (float)rays * MathF.Tau + H(cycle, 11);
                var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                var drop = new Vector2(0, b * b * Px(26f));
                var tip = target + dir * radius + drop;
                var tail = target + dir * (radius * 0.72f) + drop * 0.7f;
                dl.AddLine(tail, tip, U32(color, a * fade), Px(1.6f));
                dl.AddCircleFilled(tip, Px(1.8f), U32(Vector4.Lerp(color, Vector4.One, 0.4f), a * fade), 6);
            }
        }
    }

    private static void Heart(ImDrawListPtr dl, Vector2 c, float s, uint col)
    {
        dl.AddCircleFilled(c + new Vector2(-s * 0.5f, -s * 0.25f), s * 0.55f, col, 14);
        dl.AddCircleFilled(c + new Vector2(s * 0.5f, -s * 0.25f), s * 0.55f, col, 14);
        dl.AddTriangleFilled(c + new Vector2(-s * 1.03f, -s * 0.08f), c + new Vector2(s * 1.03f, -s * 0.08f), c + new Vector2(0, s * 1.15f), col);
    }

    private static void Hearts(ImDrawListPtr dl, Vector2 min, Vector2 max, Vector2 size, float t, float a, int count)
    {
        var hearts = Math.Max(8, count * 2 / 3);
        for (var i = 0; i < hearts; i++)
        {
            var big = i % 5 == 0;
            var s = big ? Px(11f + 5f * H(i, 3)) : Px(5f + 4f * H(i, 3));
            var rise = Fract(H(i, 2) + t * 0.022f * (0.7f + H(i, 4)));
            var x = min.X + H(i, 1) * size.X + MathF.Sin(t * 0.8f + i) * Px(10f);
            var y = max.Y + s - rise * (size.Y + 2 * s);
            var fade = Animated ? Math.Clamp(rise * 4f, 0f, 1f) * Math.Clamp((1f - rise) * 4f, 0f, 1f) : 0.8f;
            var beat = Animated && big ? 1f + 0.08f * MathF.Max(0f, MathF.Sin(t * 5f + i)) : 1f;
            var col = Color(i);
            if (big) Glow(dl, new Vector2(x, y), s * 2.2f, col, a * fade);
            Heart(dl, new Vector2(x, y), s * beat, U32(col, a * fade));
        }
    }

    private static void Blossom(ImDrawListPtr dl, Vector2 c, float r, float angle, Vector4 color, float a)
    {
        var petal = U32(color, a);
        for (var k = 0; k < 5; k++)
        {
            var dir = angle + k * MathF.Tau / 5f;
            Ellipse(dl, c + Rot(new Vector2(0, -r * 0.55f), dir), r * 0.36f, r * 0.55f, dir, petal, 12);
        }
        var heart = UIConstants.Vector4Lerp(color, new Vector4(0.85f, 0.3f, 0.45f, 1f), 0.6f);
        dl.AddCircleFilled(c, r * 0.22f, U32(heart, a), 10);
    }

    private static void Blossoms(ImDrawListPtr dl, Vector2 min, Vector2 size, float t, float a, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var flower = i % 3 == 0;
            var r = flower ? Px(7f + 4f * H(i, 3)) : Px(4f + 2.5f * H(i, 3));
            var x = min.X + Fract(H(i, 1) + 0.03f * MathF.Sin(t * 0.5f + i)) * size.X;
            var y = min.Y - r * 2 + Fract(H(i, 2) + t * (0.016f + 0.018f * H(i, 4))) * (size.Y + r * 4);
            var angle = t * (0.5f + 0.8f * H(i, 5)) + i;
            var col = Color(i);
            if (flower)
                Blossom(dl, new Vector2(x, y), r, angle, col, a);
            else
                Ellipse(dl, new Vector2(x, y), r * 0.45f, r, angle, U32(col, a * 0.9f), 12);
        }
    }

    private static void Egg(ImDrawListPtr dl, Vector2 c, float w, float h, float angle, Vector4 body, Vector4 trim, float a)
    {
        const int segments = 22;
        for (var j = 0; j < segments; j++)
        {
            var phi = j / (float)segments * MathF.Tau;
            var y = -MathF.Cos(phi);
            var narrow = y < 0 ? 0.8f : 1f;
            dl.PathLineTo(c + Rot(new Vector2(MathF.Sin(phi) * w * narrow, y * h), angle));
        }
        dl.PathFillConvex(U32(body, a));
        var band = U32(trim, a * 0.9f);
        const int zig = 6;
        for (var j = 0; j < zig; j++)
        {
            var x0 = -w * 0.92f + j / (float)zig * w * 1.84f;
            var x1 = -w * 0.92f + (j + 1) / (float)zig * w * 1.84f;
            var y0 = j % 2 == 0 ? -h * 0.05f : h * 0.12f;
            var y1 = j % 2 == 0 ? h * 0.12f : -h * 0.05f;
            dl.AddLine(c + Rot(new Vector2(x0, y0), angle), c + Rot(new Vector2(x1, y1), angle), band, Px(1.4f));
        }
        dl.AddCircleFilled(c + Rot(new Vector2(-w * 0.3f, -h * 0.45f), angle), w * 0.12f, band, 8);
        dl.AddCircleFilled(c + Rot(new Vector2(w * 0.3f, -h * 0.45f), angle), w * 0.12f, band, 8);
        dl.AddCircleFilled(c + Rot(new Vector2(0, h * 0.5f), angle), w * 0.13f, band, 8);
    }

    private static void Easter(ImDrawListPtr dl, Vector2 min, Vector2 max, Vector2 size, float t, float a)
    {
        var blades = (int)(size.X / Px(4f));
        for (var j = 0; j < blades; j++)
        {
            var x = min.X + j * Px(4f) + H(j, 1) * Px(3f);
            var h = Px(8f + 12f * H(j, 2));
            var sway = Animated ? MathF.Sin(t * 1.4f + j * 0.35f) * Px(2.5f) : (H(j, 3) - 0.5f) * Px(3f);
            dl.AddLine(new Vector2(x, max.Y), new Vector2(x + sway, max.Y - h), U32(GrassColor, a * (0.45f + 0.3f * H(j, 4))), Px(1.6f));
        }

        var eggs = Math.Clamp((int)(size.X / Px(110f)), 3, 9);
        for (var j = 0; j < eggs; j++)
        {
            var w = Px(9f + 4f * H(j, 3));
            var h = w * 1.3f;
            var x = min.X + (j + 0.5f) / eggs * size.X + (H(j, 1) - 0.5f) * Px(24f);
            var y = max.Y - h - Px(3f);
            var wobble = Animated ? MathF.Sin(t * 2f + j * 1.3f) * 0.16f : (H(j, 2) - 0.5f) * 0.3f;
            Egg(dl, new Vector2(x, y), w, h, wobble, Color(j), Vector4.One, a);
        }
    }

    private static void Balloon(ImDrawListPtr dl, Vector2 c, float r, float sway, Vector4 color, float a)
    {
        Ellipse(dl, c, r * 0.82f, r, sway * 0.1f, U32(color, a), 22);
        dl.AddCircleFilled(c + new Vector2(-r * 0.3f, -r * 0.4f), r * 0.18f, U32(Vector4.One, a * 0.45f), 10);
        var knot = c + new Vector2(0, r * 1.02f);
        dl.AddTriangleFilled(knot + new Vector2(-r * 0.12f, r * 0.12f), knot + new Vector2(r * 0.12f, r * 0.12f), knot, U32(color, a));
        var prev = knot + new Vector2(0, r * 0.12f);
        var line = U32(Vector4.One, a * 0.4f);
        for (var k = 1; k <= 6; k++)
        {
            var p = knot + new Vector2(MathF.Sin(k * 0.9f + sway * 3f) * r * 0.18f, r * 0.12f + k * r * 0.4f);
            dl.AddLine(prev, p, line, Px(1f));
            prev = p;
        }
    }

    private static void Birthday(ImDrawListPtr dl, Vector2 min, Vector2 max, Vector2 size, float t, float a, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var l = Px(3.6f + 1.8f * H(i, 3));
            var x = min.X + Fract(H(i, 1) + 0.02f * MathF.Sin(t * 0.9f + i)) * size.X;
            var y = min.Y - l + Fract(H(i, 2) + t * (0.045f + 0.03f * H(i, 4))) * (size.Y + 2 * l);
            var angle = t * (1.5f + 2f * H(i, 5)) + i;
            var c = new Vector2(x, y);
            var flip = Animated ? MathF.Abs(MathF.Cos(t * (2f + 2f * H(i, 6)) + i)) : 0.7f;
            var hw = new Vector2(l, l * 0.5f * (0.3f + 0.7f * flip));
            dl.AddQuadFilled(c + Rot(new Vector2(-hw.X, -hw.Y), angle), c + Rot(new Vector2(hw.X, -hw.Y), angle),
                c + Rot(new Vector2(hw.X, hw.Y), angle), c + Rot(new Vector2(-hw.X, hw.Y), angle), U32(Color(i), a));
        }

        var balloons = Math.Clamp((int)(size.X / Px(180f)), 2, 5);
        for (var j = 0; j < balloons; j++)
        {
            var r = Px(14f + 6f * H(j, 7));
            var rise = Fract(H(j, 8) + t * 0.018f * (0.7f + 0.5f * H(j, 9)));
            var sway = Animated ? MathF.Sin(t * 0.9f + j * 1.7f) : 0f;
            var x = min.X + (j + 0.5f) / balloons * size.X + sway * Px(12f);
            var y = Animated ? max.Y + r * 4f - rise * (size.Y + r * 6f) : min.Y + size.Y * (0.3f + 0.4f * H(j, 8));
            Balloon(dl, new Vector2(x, y), r, sway, Color(j + 1), a * 0.9f);
        }
    }

    private static void Fireflies(ImDrawListPtr dl, Vector2 min, Vector2 size, float t, float a, int count)
    {
        var flies = Math.Max(10, count * 3 / 4);
        for (var i = 0; i < flies; i++)
        {
            var x = Fract(H(i, 1) + 0.05f * MathF.Sin(t * 0.3f * (0.5f + H(i, 3)) + i));
            var y = 0.25f + 0.7f * H(i, 2) + 0.05f * MathF.Cos(t * 0.25f * (0.5f + H(i, 4)) + i * 2f);
            var p = min + new Vector2(x * size.X, y * size.Y);
            var glow = Animated ? MathF.Max(0f, MathF.Sin(t * 1.4f * (0.6f + H(i, 5)) + i * 3f)) : 0.6f;
            var col = Color(i);
            Glow(dl, p, Px(12f), col, a * glow);
            dl.AddCircleFilled(p, Px(2.2f), U32(Vector4.Lerp(col, Vector4.One, 0.5f), a * (0.35f + 0.65f * glow)), 8);
        }
    }
}
