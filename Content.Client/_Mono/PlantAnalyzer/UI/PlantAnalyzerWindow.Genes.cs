using System.Numerics;
using Content.Shared._SCM.Botany;
using Content.Shared._Mono.PlantAnalyzer;
using Content.Client._SCM.Botany.UI;
using Content.Client._SCM.UserInterface.Hud;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Timing;

namespace Content.Client._Mono.PlantAnalyzer.UI;

public sealed partial class PlantAnalyzerWindow
{
    public event Action<PlantGeneMessage>? OnGeneAction;
    private readonly AnalyzerGeneDrawer _drawer = new();
    private readonly Dictionary<PlantGene, Control> _traitRows = [];
    private PlantAnalyzerScannedSeedPlantInformation? _geneState;
    private PlantGene? _selectedTrait;

    private bool _drawerChooseDock = true;
    private bool _drawerDockRight;
    private float _drawerCollapsedOffset;
    private Vector2 _drawerViewport;

    private void InitializeGenes()
    {
        Bind(PlantGene.Endurance, EnduranceRow);
        Bind(PlantGene.Yield, YieldRow);
        Bind(PlantGene.Lifespan, LifespanRow);
        Bind(PlantGene.Maturation, MaturationRow);
        Bind(PlantGene.Production, ProductionRow);
        Bind(PlantGene.Potency, PotencyRow);
        Bind(PlantGene.WaterConsumption, WaterConsumptionRow);
        Bind(PlantGene.NutrientConsumption, NutrientConsumptionRow);
        Bind(PlantGene.LowHeatTolerance, Temperature.LowerGeneRow);
        Bind(PlantGene.HighHeatTolerance, Temperature.UpperGeneRow);
        Bind(PlantGene.LowPressureTolerance, Pressure.LowerGeneRow);
        Bind(PlantGene.HighPressureTolerance, Pressure.UpperGeneRow);
        Bind(PlantGene.WeedTolerance, WeedToleranceRow);
        Bind(PlantGene.PestTolerance, PestToleranceRow);
        Bind(PlantGene.ToxinsTolerance, ToxinsToleranceRow);
        _drawer.ActionRequested += message => OnGeneAction?.Invoke(message);
        _drawer.Toggled += () =>
        {
            PositionDrawer(refreshSpace: true);
            RefreshRows();
        };
        OnOpen += () =>
        {
            if (Parent == null || _drawer.Parent != null)
                return;
            // A sibling, not a measured child: opening it cannot resize or move the instrument.
            Parent.AddChild(_drawer);
            PlaceDrawerAboveWindow();
            // BaseWindow.Open(position) places the host after invoking OnOpen.
            // Choose and reveal the dock on the first frame with the final position.
            _drawerChooseDock = true;
        };
        OnVisibilityChanged += _ => _drawer.Visible = VisibleInTree;

        void Bind(PlantGene gene, Control row)
        {
            _traitRows.Add(gene, row);
            row.OnKeyBindDown += args =>
            {
                if (args.Function != EngineKeyFunctions.UIClick ||
                    _geneState?.Genes.ContainsKey(gene) != true)
                    return;
                args.Handle();
                SelectGene(gene);
            };
        }
    }

    private void SelectGene(PlantGene gene)
    {
        if (_geneState is not { } state || !state.Genes.ContainsKey(gene))
            return;
        _selectedTrait = gene;
        _drawer.OpenForGene();
        _drawer.UpdateState(state, gene);
        RefreshRows();
    }

    protected override void ExitedTree()
    {
        _drawer.Orphan();
        base.ExitedTree();
    }

    private void RefreshRows()
    {
        foreach (var (gene, row) in _traitRows)
        {
            var highlighted = _drawer.Expanded && _selectedTrait == gene;
            var interactive = _geneState?.Genes.ContainsKey(gene) == true;
            if (row is AnalyzerGeneRow trait)
            {
                trait.Highlighted = highlighted;
                trait.SetInteractive(interactive);
                if (interactive && gene is PlantGene.LowHeatTolerance or PlantGene.HighHeatTolerance
                    or PlantGene.LowPressureTolerance or PlantGene.HighPressureTolerance)
                    trait.ToolTip = Loc.GetString($"botany-gene-{gene.ToString().ToLowerInvariant()}");
            }
            else if (row is BotanyMetricControl card)
                card.SetGeneInteractive(interactive, highlighted);
        }
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        FitAnalyzerToViewport();
        PlaceOnFirstOpen();
        // The parent is enumerating its children during FrameUpdate. Reordering
        // a sibling here invalidates that live enumerator when the analyzer is raised.
        if (Parent != null && Parent == _drawer.Parent &&
            _drawer.GetPositionInParent() != GetPositionInParent() + 1)
            UserInterfaceManager.DeferAction(PlaceDrawerAboveWindow);
        PositionDrawer();
    }

    private void PlaceDrawerAboveWindow()
    {
        // The deferred callback can run after the window was closed.
        if (Parent == null || Parent != _drawer.Parent)
            return;

        // Keep the drawer adjacent to THIS window, not above an unrelated modal.
        var windowIndex = GetPositionInParent();
        var drawerIndex = _drawer.GetPositionInParent();
        if (drawerIndex != windowIndex + 1)
            _drawer.SetPositionInParent(drawerIndex < windowIndex ? windowIndex : windowIndex + 1);
    }

    private static (Vector2 Position, Vector2 Size) Geometry(PlantAnalyzerWindow window) =>
        (window.Position, new Vector2(window.Width > 0 ? window.Width : window.SetWidth,
            window.Height > 0 ? window.Height : window.SetHeight));

    private void PositionDrawer(bool refreshSpace = false)
    {
        if (_drawer.Parent is not { } parent || parent.Width <= 0 || parent.Height <= 0)
            return;

        var host = Geometry(this);
        _drawer.FitWidth(parent.Width);
        var size = new Vector2(_drawer.DrawerWidth, host.Size.Y);
        if (_drawer.SetSize != size)
            _drawer.SetSize = size;

        var reflow = _drawerChooseDock || refreshSpace || _drawerViewport != parent.Size;
        if (reflow)
        {
            // The selector is independent. Choose the analyzer edge needing
            // the least movement to reveal its own bank, on an explicit toggle
            // or structural layout change, never on an ordinary drag.
            if (_drawer.Expanded || !refreshSpace)
            {
                var wantedWidth = _drawer.Expanded ? size.X : _drawer.ExpandedWidthFor(parent.Width);
                var left = MathF.Abs(DrawerRevealDelta(false, wantedWidth));
                var right = MathF.Abs(DrawerRevealDelta(true, wantedWidth));
                if (left != right)
                    _drawerDockRight = right < left;
            }

            _drawerCollapsedOffset = 0f;
            if (_drawer.Expanded)
            {
                // A full menu is always OUTSIDE the analyzer. If the screen is
                // too narrow, move only the analyzer once, not the drawer over
                // the readings. Do not clamp later drags to the screen.
                ShiftAnalyzer(DrawerRevealDelta(_drawerDockRight, size.X));
            }
            else
            {
                // A 24px collapsed tab may sit on the analyzer's edge when
                // there is physically no outside room. The full bank never
                // overlaps the analyzer.
                var x = DrawerX(_drawerDockRight, size.X);
                var maxX = MathF.Max(0f, parent.Width - size.X);
                var tabX = _drawerDockRight
                    ? Math.Clamp(MathF.Min(x, maxX), host.Position.X, x)
                    : Math.Clamp(MathF.Max(x, 0f), x, host.Position.X + host.Size.X - size.X);
                if (refreshSpace && (tabX < 0f || tabX > maxX))
                {
                    // The expanded tab could still be visible after its host
                    // was dragged off-screen. Closing must leave a reachable tab.
                    ShiftAnalyzer(DrawerRevealDelta(_drawerDockRight, size.X));
                }
                else
                    _drawerCollapsedOffset = tabX - x;
            }
            _drawerViewport = parent.Size;
            _drawerChooseDock = false;
        }

        // A viewport/scale change may reduce the fitted analyzer width.
        // Never allow a cached collapsed inset to exceed the current host.
        _drawerCollapsedOffset = _drawerDockRight
            ? Math.Clamp(_drawerCollapsedOffset, -host.Size.X, 0f)
            : Math.Clamp(_drawerCollapsedOffset, 0f, host.Size.X);
        _drawer.SetDockedRight(_drawerDockRight);
        var pos = new Vector2(DrawerX(_drawerDockRight, size.X) +
            (_drawer.Expanded ? 0f : _drawerCollapsedOffset), host.Position.Y);
        if (_drawer.Position != pos)
            LayoutContainer.SetPosition(_drawer, pos);

        float DrawerX(bool right, float width) =>
            right ? host.Position.X + host.Size.X : host.Position.X - width;

        float DrawerRevealDelta(bool right, float width)
        {
            var maxX = MathF.Max(0f, parent.Width - width);
            // Keep a sliver of the analyzer reachable if the user reveals the
            // bank after moving the instrument beyond either viewport edge.
            var reach = MathF.Min(100f, MathF.Min(host.Size.X, maxX));
            var x = DrawerX(right, width);
            return Math.Clamp(x, right ? reach : 0f, right ? maxX : maxX - reach) - x;
        }

        void ShiftAnalyzer(float delta)
        {
            if (delta == 0f)
                return;
            LayoutContainer.SetPosition(this, host.Position + new Vector2(delta, 0f));
            host = Geometry(this);
        }
    }

    private bool _placeOnFirstOpen;

    /// <summary>Open a newly scanned analyzer in the native left-center position, already fitted to the viewport.</summary>
    public void OpenForScan()
    {
        // BaseWindow centers using its pre-open DesiredSize. Fit first so that a
        // narrow viewport cannot choose a negative corner from the desktop size.
        FitAnalyzerToViewport();
        _placeOnFirstOpen = true;
        OpenCenteredLeft();
        PlaceOnFirstOpen();
    }

    private void PlaceOnFirstOpen()
    {
        if (!_placeOnFirstOpen || Parent is not { Width: > 0, Height: > 0 } parent)
            return;

        // If the root was not arranged when the BUI opened, the first usable
        // frame fits and places it instead. Never clamp a later deliberate drag.
        var viewport = parent.Size;
        var corner = viewport * new Vector2(0.25f, 0.5f) - SetSize / 2f;
        LayoutContainer.SetPosition(this, Vector2.Clamp(corner, Vector2.Zero,
            Vector2.Max(Vector2.Zero, viewport - SetSize)));
        _placeOnFirstOpen = false;
    }

    private Vector2 _lastViewport;
    private Vector2 _requestedSize = new(796, 610);
    private Vector2 _fittedSize = new(796, 610);

    private void FitAnalyzerToViewport()
    {
        var viewport = UserInterfaceManager.WindowRoot.Size;
        if (viewport.X <= 0 || viewport.Y <= 0 || viewport == _lastViewport)
            return;
        _lastViewport = viewport;
        if (SetSize != _fittedSize && SetSize.X > 0 && SetSize.Y > 0)
            _requestedSize = SetSize;
        MinSize = Vector2.Min(new Vector2(200, 150), viewport);
        MaxSize = viewport;
        SetSize = _fittedSize = Vector2.Clamp(_requestedSize, MinSize, MaxSize);
        AnalyzerScroll.HScrollEnabled = SetSize.X < 760;
        AnalyzerScroll.VScrollEnabled = SetSize.Y < 560;
    }

    private void UpdateGenes(PlantAnalyzerScannedSeedPlantInformation state)
    {
        _geneState = state;
        if (_selectedTrait is { } gene && !state.Genes.ContainsKey(gene))
            _selectedTrait = null;
        _drawer.UpdateState(state, _selectedTrait);
        RefreshRows();
    }
}

public sealed class AnalyzerGeneRow : BoxContainer
{
    internal bool Highlighted;
    private bool _interactive;
    private bool _hovered;
    private static readonly Color Selection = HudPalette.Border;
    private static readonly Color Hover = HudPalette.PanelHover;

    public AnalyzerGeneRow()
    {
        OnMouseEntered += _ => _hovered = _interactive;
        OnMouseExited += _ => _hovered = false;
    }

    internal void SetInteractive(bool interactive)
    {
        _interactive = interactive;
        MouseFilter = interactive ? MouseFilterMode.Stop : MouseFilterMode.Ignore;
        DefaultCursorShape = interactive ? CursorShape.Hand : CursorShape.Arrow;
        ToolTip = interactive ? Loc.GetString("botany-gene-open") : null;
        if (!interactive)
            _hovered = false;
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        if (Highlighted || _interactive && _hovered)
            handle.DrawRect(UIBox2.FromDimensions(Vector2.Zero, PixelSize), Highlighted ? Selection : Hover);
        base.Draw(handle);
    }
}
