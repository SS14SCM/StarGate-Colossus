using System.Numerics;
using Robust.Client.Graphics;
using Content.Client._SCM.UserInterface.Hud;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._SCM.Botany.UI;

/// <summary>Extends the heading rule only into space left by the localized text.</summary>
public sealed class SelectorHeading : Label
{
    private static readonly Color Rule = HudPalette.Border;

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        var start = DesiredPixelSize.X + 9 * UIScale;
        var y = PixelHeight / 2;
        if (start < PixelWidth)
            handle.DrawLine(new Vector2(start, y), new Vector2(PixelWidth, y), Rule);
    }
}

/// <summary>Separate the readings without changing their measured height.</summary>
public sealed class SelectorReadingsTable : BoxContainer
{
    private static readonly Color Rule = HudPalette.LineDim;

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        for (var i = 1; i < ChildCount; i++)
        {
            var previous = GetChild(i - 1);
            if (previous is SelectorHeading)
                continue;

            var y = (previous.PixelRect.Bottom + GetChild(i).PixelRect.Top) / 2;
            handle.DrawLine(new Vector2(0, y), new Vector2(PixelWidth, y), Rule);
        }
    }
}
