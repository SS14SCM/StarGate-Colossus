using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;

namespace Content.Client._SCM.Botany.UI;

/// <summary>Retains full clipped selector text in the native tooltip without global style changes.</summary>
internal static class SelectorTypography
{
    internal static void Apply(Control control)
    {
        if (!string.IsNullOrWhiteSpace(control.ToolTip) && control.TooltipSupplier == null)
            UseTooltip(control);

        foreach (var child in control.Children)
            Apply(child);
    }

    internal static void UseTooltip(Control control)
    {
        control.TooltipSupplier = sender =>
        {
            if (string.IsNullOrWhiteSpace(sender.ToolTip))
                return null;
            var tooltip = new Tooltip
            {
                Text = sender.ToolTip,
                Tracking = sender.TrackingTooltip,
                MaxWidth = 340,
            };
            Apply(tooltip);
            return tooltip;
        };
    }
}
