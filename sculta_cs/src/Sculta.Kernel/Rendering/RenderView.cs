using System;

namespace Sculta.Kernel.Rendering;

/// <summary>Named orthographic or quad studio camera preset.</summary>
public enum RenderView : byte
{
    Quad = 0,
    Front = 1,
    Back = 2,
    Right = 3,
    Left = 4,
    Top = 5,
    Iso = 6
}

public static class RenderViewExtensions
{
    public static bool TryParse(ReadOnlySpan<char> text, out RenderView view)
    {
        ReadOnlySpan<char> trimmed = text.Trim();
        if (trimmed.IsEmpty || trimmed.Equals("quad", StringComparison.OrdinalIgnoreCase))
        {
            view = RenderView.Quad;
            return true;
        }

        if (trimmed.Equals("front", StringComparison.OrdinalIgnoreCase))
        {
            view = RenderView.Front;
            return true;
        }

        if (trimmed.Equals("back", StringComparison.OrdinalIgnoreCase))
        {
            view = RenderView.Back;
            return true;
        }

        if (trimmed.Equals("right", StringComparison.OrdinalIgnoreCase))
        {
            view = RenderView.Right;
            return true;
        }

        if (trimmed.Equals("left", StringComparison.OrdinalIgnoreCase))
        {
            view = RenderView.Left;
            return true;
        }

        if (trimmed.Equals("top", StringComparison.OrdinalIgnoreCase))
        {
            view = RenderView.Top;
            return true;
        }

        if (trimmed.Equals("iso", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("isometric", StringComparison.OrdinalIgnoreCase))
        {
            view = RenderView.Iso;
            return true;
        }

        view = default;
        return false;
    }

    public static RenderView Parse(ReadOnlySpan<char> text) =>
        TryParse(text, out RenderView view)
            ? view
            : throw new FormatException(
                $"Unknown render view '{text}'. Expected one of: quad, front, back, right, left, top, iso.");
}
