using System.Linq;
using System.Numerics;
using Content.Shared._SCM.Botany.Selection;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Input;
using Robust.Shared.Timing;

namespace Content.Client._SCM.Botany.UI;

/// <summary>Map coordinates are in world units; all input and camera transforms use UI units, not screen pixels.</summary>
public sealed partial class PlantSelectionCanvas : Control
{
    [Dependency] private IGameTiming _time = default!;
    [Dependency] private IConfigurationManager _configuration = default!;
    public event Action<int, bool>? Clicked;
    public ulong Owned, Planned, Matches;
    public int Selected = -1;
    private static readonly Color Ink = Color.FromHex("#102027");
    private static readonly Color Grid = Color.FromHex("#1D333B");
    private static readonly Color Line = Color.FromHex("#52656C");
    private static readonly Color Learned = Color.FromHex("#73D8A5");
    private static readonly Color Draft = Color.FromHex("#FFD267");
    private static readonly Color Rare = Color.FromHex("#CDA2EA");
    private SelectionMap? _map;
    private Vector2[] _positions = [];
    private string[] _labels = [];
    private Vector2 _center, _start, _cameraAtStart;
    private float _zoom = .32f;
    private bool _down, _drag;
    private int _hover = -1, _lastClick = -1;
    private Vector2 _lastClickPosition;
    private TimeSpan _lastClickTime;

    public PlantSelectionCanvas()
    {
        IoCManager.InjectDependencies(this);
        MouseFilter = MouseFilterMode.Stop;
        RectClipContent = true;
        HorizontalExpand = VerticalExpand = true;
        CanKeyboardFocus = true;
        KeyboardFocusOnClick = true;
    }

    public void SetMap(SelectionMap map, Func<SelectionNode, string> label)
    {
        _map = map;
        _labels = map.Nodes.Select(label).ToArray();
        _positions = map.Nodes.Select(n =>
        {
            var a = n.AngleTenths * (MathF.PI / 1800f);
            return new Vector2(MathF.Cos(a), MathF.Sin(a)) * n.Radius;
        }).ToArray();
        _center = Vector2.Zero;
        _zoom = .32f;
        _hover = Selected = -1;
        ToolTip = null;
        ResetGesture();
    }

    public void ResetGesture()
    {
        _lastClick = -1;
        _down = _drag = false;
    }

    public void CenterNode(int id)
    {
        if ((uint) id < (uint) _positions.Length)
            _center = _positions[id];
    }

    private Vector2 ToScreen(Vector2 world) => (world - _center) * _zoom + Size * .5f;

    private static int Radius(SelectionTier tier) => tier switch
    {
        SelectionTier.Root => 9, SelectionTier.Major => 7, SelectionTier.Keystone => 9, SelectionTier.Unique => 10, _ => 5,
    };

    protected override void Draw(DrawingHandleScreen h)
    {
        base.Draw(h);
        h.DrawRect(new UIBox2(Vector2.Zero, PixelSize), Ink);
        var origin = ToScreen(Vector2.Zero);
        var gap = Math.Max(16f, 64f * _zoom);
        for (var x = (origin.X % gap + gap) % gap; x < Size.X; x += gap)
            h.DrawLine(new Vector2(x, 0) * UIScale, new Vector2(x, Size.Y) * UIScale, Grid);
        for (var y = (origin.Y % gap + gap) % gap; y < Size.Y; y += gap)
            h.DrawLine(new Vector2(0, y) * UIScale, new Vector2(Size.X, y) * UIScale, Grid);
        if (_map == null)
            return;

        var lit = Owned | Planned;
        foreach (var node in _map.Nodes)
        {
            var p = ToScreen(_positions[node.Id]) * UIScale;
            foreach (var next in _map.Neighbors[node.Id])
            {
                if (next <= node.Id)
                    continue;
                var pair = (1UL << node.Id) | (1UL << next);
                var color = (Owned & pair) == pair ? Learned : (lit & pair) == pair ? Draft : Line;
                h.DrawLine(p, ToScreen(_positions[next]) * UIScale, color);
            }
        }

        foreach (var node in _map.Nodes)
        {
            var id = node.Id;
            var bit = 1UL << id;
            var p = ToScreen(_positions[id]) * UIScale;
            var r = Radius(node.Tier) * UIScale;
            var color = (Planned & bit) != 0 ? Draft : (Owned & bit) != 0 ? Learned :
                node.Tier == SelectionTier.Unique ? Rare : Color.LightGray;
            h.DrawCircle(p, r, Ink);
            if (node.Tier == SelectionTier.Unique)
            {
                var a = new Vector2(r, 0);
                var b = new Vector2(0, r);
                h.DrawLine(p + a, p + b, color); h.DrawLine(p + b, p - a, color);
                h.DrawLine(p - a, p - b, color); h.DrawLine(p - b, p + a, color);
            }
            else
                h.DrawCircle(p, r, color, false);
            if ((lit & bit) != 0)
                h.DrawCircle(p, r * .46f, color);
            if (id == Selected || id == _hover || (Matches & bit) != 0)
                h.DrawCircle(p, r + 3 * UIScale, (Matches & bit) != 0 ? Rare : Color.White, false);
            if (id == _hover || id == Selected || _zoom >= .68f && node.Tier != SelectionTier.Minor)
                h.DrawString(UserInterfaceManager.ThemeDefaults.DefaultFont, p + new Vector2(r + 5, -r),
                    _labels[id], UIScale, color);
        }
    }

    private int Hit(Vector2 position)
    {
        if (_map == null)
            return -1;
        var hit = -1;
        var shortest = float.PositiveInfinity;
        foreach (var node in _map.Nodes)
        {
            var d = Vector2.DistanceSquared(ToScreen(_positions[node.Id]), position);
            var radius = Radius(node.Tier) + 4f;
            if (d >= shortest || d > radius * radius)
                continue;
            hit = node.Id;
            shortest = d;
        }
        return hit;
    }

    protected override void MouseWheel(GUIMouseWheelEventArgs args)
    {
        base.MouseWheel(args);
        var anchor = args.RelativePosition - Size * .5f;
        var before = anchor / _zoom;
        _zoom = Math.Clamp(_zoom * MathF.Pow(1.2f, args.Delta.Y), .12f, 1.8f);
        _center += before - anchor / _zoom;
        ClampCamera();
        args.Handle();
    }

    private void ClampCamera() => _center = Vector2.Clamp(_center, new Vector2(-1250f), new Vector2(1250f));

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Function != EngineKeyFunctions.UIClick)
            return;
        _down = true;
        _drag = false;
        _start = args.RelativePosition;
        _cameraAtStart = _center;
        args.Handle();
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        if (_down)
        {
            var delta = args.RelativePosition - _start;
            if (delta.LengthSquared() >= 16) _drag = true;
            if (_drag)
            {
                _center = _cameraAtStart - delta / _zoom;
                ClampCamera();
            }
        }
        var hover = _drag ? -1 : Hit(args.RelativePosition);
        if (_hover != hover)
            ToolTip = hover < 0 ? null : _labels[hover];
        _hover = hover;
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args)
    {
        base.KeyBindUp(args);
        if (!_down || args.Function != EngineKeyFunctions.UIClick)
            return;
        _down = false;
        var clicked = _drag ? -1 : Hit(args.RelativePosition);
        _drag = false;
        if (clicked >= 0)
        {
            var now = _time.RealTime;
            var range = _configuration.GetCVar(CVars.DoubleClickRange);
            var twice = clicked == _lastClick && now - _lastClickTime <= TimeSpan.FromMilliseconds(_configuration.GetCVar(CVars.DoubleClickDelay)) &&
                Vector2.DistanceSquared(args.RelativePosition, _lastClickPosition) * UIScale * UIScale <= range * range;
            _lastClick = twice ? -1 : clicked;
            _lastClickTime = now;
            _lastClickPosition = args.RelativePosition;
            Clicked?.Invoke(clicked, twice);
        }
        else
            _lastClick = -1;
        args.Handle();
    }

    protected override void ControlFocusExited()
    {
        base.ControlFocusExited();
        _down = _drag = false;
    }
}
