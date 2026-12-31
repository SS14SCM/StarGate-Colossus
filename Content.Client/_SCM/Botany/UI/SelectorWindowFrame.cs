using System.Numerics;
using Content.Client.UserInterface.Controls;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._SCM.Botany.UI;

/// <summary>Independent native selector frame with viewport fitting.</summary>
public abstract class SelectorWindowFrame : FancyWindow
{
    private static readonly Vector2 DefaultMinSize = new(420, 360);
    private Vector2 _requestedSize;
    private Vector2 _lastFittedSize;
    private ScrollContainer _scroll = default!;
    private BoxContainer _columns = default!;

    internal static string Capitalize(string text) =>
        string.IsNullOrEmpty(text) ? text : string.Concat(char.ToUpper(text[0]).ToString(), text.Substring(1));

    protected void InitializeLayout(ScrollContainer scroll, BoxContainer columns, Vector2 size)
    {
        _scroll = scroll;
        _columns = columns;
        _requestedSize = size;
        UseSCMMenuStyle();
        ContentsContainer.Margin = new Thickness(0);

        SetSize = _lastFittedSize = _requestedSize;
        FitToScreen();
    }

    protected override void EnteredTree()
    {
        base.EnteredTree();
        UserInterfaceManager.WindowRoot.OnResized += FitToScreen;
    }

    protected override void ExitedTree()
    {
        UserInterfaceManager.WindowRoot.OnResized -= FitToScreen;
        base.ExitedTree();
    }

    // Retain the original width allowance for existing tray/selector windows.
    protected virtual bool ReserveHiddenVerticalScrollbarWidth => true;

    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        // Allow both columns to keep their minimum width in a narrow viewport.
        if (_columns == null || _scroll == null)
            return base.MeasureOverride(availableSize);
        var width = MathF.Min(availableSize.X, SetWidth);
        var horizontalScroll = width < _columns.MinWidth + _scroll.Margin.SumHorizontal
            + (_scroll.VScrollEnabled || ReserveHiddenVerticalScrollbarWidth ? 16 : 0);
        if (_scroll.HScrollEnabled != horizontalScroll)
            _scroll.HScrollEnabled = horizontalScroll;

        return base.MeasureOverride(availableSize);
    }

    private void FitToScreen()
    {
        var viewport = UserInterfaceManager.WindowRoot.Size;
        if (viewport.X <= 0 || viewport.Y <= 0)
            return;

        if (SetSize != _lastFittedSize)
            _requestedSize = SetSize;

        MinSize = Vector2.Min(DefaultMinSize, viewport);
        MaxSize = viewport;
        SetSize = _lastFittedSize = Vector2.Clamp(_requestedSize, MinSize, MaxSize);

        if (Parent != null)
        {
            var position = Vector2.Clamp(Position, Vector2.Zero, viewport - SetSize);
            LayoutContainer.SetPosition(this, position);
        }
    }
}
