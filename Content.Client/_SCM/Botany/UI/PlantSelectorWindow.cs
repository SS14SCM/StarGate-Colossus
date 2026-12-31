using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Content.Client.UserInterface.Controls;
using Content.Shared._SCM.Botany.Selection;
using Content.Shared.Chemistry.Reagent;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Prototypes;

namespace Content.Client._SCM.Botany.UI;

public sealed partial class PlantSelectorWindow : FancyWindow
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private ILocalizationManager _loc = default!;
    public event Action<int, int, int, int[], string?>? Plan;
    public event Action<int, int, int>? Purchase;
    private readonly PlantSelectionCanvas _canvas = new();
    private readonly LineEdit _search = new() { Name = "TraitSearch", HorizontalExpand = true };
    private readonly Button _next = new() { Name = "NextMatch" }, _buy = new() { Name = "BuyPlan" }, _clear = new() { Name = "ClearPlan" };
    private readonly OptionButton _synthesis = new()
    {
        Name = "SynthesisReagent",
        Visible = false,
        HorizontalExpand = true,
        Filterable = true,
    };
    private string[] _synthesisChoices = [];
    private string? _synthesisReagent;
    private readonly RichTextLabel _detail = new(), _price = new(), _stock = new() { Name = "StoredReagents" };
    private PlantSelectorUiState? _state;
    private SelectionMap? _map;
    private SelectionProgress? _progress;
    private ImmutableArray<int> _planned = [], _beforeClick = [];
    private int _serial, _autoCommit, _sent, _lastClick = -1;
    private bool _quoted;

    public PlantSelectorWindow()
    {
        IoCManager.InjectDependencies(this);
        Title = Loc.GetString("scm-selector-title");
        MinSize = new Vector2(430, 350);
        var available = UserInterfaceManager.WindowRoot.Size;
        SetSize = available.X > 0 && available.Y > 0
            ? Vector2.Clamp(available - new Vector2(16), MinSize, new Vector2(690, 480))
            : new Vector2(690, 480);
        UseSCMMenuStyle();
        var body = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, Margin = new Thickness(6), SeparationOverride = 4 };
        var searchRow = new BoxContainer { SeparationOverride = 4 };
        _search.PlaceHolder = Loc.GetString("scm-selector-search");
        _next.Text = Loc.GetString("scm-selector-next");
        _next.Disabled = true;
        searchRow.AddChild(_search);
        searchRow.AddChild(_next);
        body.AddChild(searchRow);
        body.AddChild(_canvas);
        body.AddChild(_synthesis);
        var detailScroll = new ScrollContainer { HScrollEnabled = false, SetHeight = 95 };
        var captions = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 2, HorizontalExpand = true };
        captions.AddChild(_detail);
        captions.AddChild(_price);
        captions.AddChild(_stock);
        detailScroll.AddChild(captions);
        body.AddChild(detailScroll);
        var buttons = new BoxContainer { SeparationOverride = 4 };
        _clear.Text = Loc.GetString("scm-selector-clear");
        _buy.Text = Loc.GetString("scm-selector-confirm");
        _buy.HorizontalExpand = true;
        _clear.Disabled = _buy.Disabled = true;
        buttons.AddChild(_clear);
        buttons.AddChild(_buy);
        body.AddChild(buttons);
        ContentsContainer.AddChild(body);

        _canvas.Clicked += Click;
        _search.OnTextChanged += _ =>
        {
            CancelGesture();
            Search();
        };
        _search.OnTextEntered += _ => Next();
        _next.OnPressed += _ => Next();
        _clear.OnPressed += _ =>
        {
            CancelGesture();
            SetPlan([], false);
        };
        _buy.OnPressed += _ => Commit();
        _synthesis.OnItemSelected += e =>
        {
            if (!IsSynthesisPlan() || !_synthesis.Visible || e.Id < 0 || e.Id > _synthesisChoices.Length)
                return;
            var selected = e.Id == 0 ? null : _synthesisChoices[e.Id - 1];
            if (selected == _synthesisReagent)
                return;
            CancelGesture();
            _synthesisReagent = selected;
            SetPlan(_planned, false);
        };
    }

    public void Update(PlantSelectorUiState state)
    {
        // The server assigns positive session numbers and wraps int.MaxValue to one.
        // Ignore an already-retired sample without storing an ever-growing history of session IDs.
        if (_state is { Session: > 0 } previous && state.Session != previous.Session &&
            (state.Session <= 0 || ((long) state.Session - previous.Session + int.MaxValue) % int.MaxValue > int.MaxValue / 2))
            return;

        if (string.IsNullOrEmpty(state.SpeciesId))
        {
            _state = state;
            _map = null;
            _progress = null;
            _planned = [];
            _synthesisReagent = null;
            RefreshSynthesis();
            _canvas.Visible = false;
            _buy.Disabled = _clear.Disabled = true;
            _detail.SetMessage(state.StatusKey == null ? Loc.GetString("scm-selector-status-changed-target") : Loc.GetString(state.StatusKey));
            _price.SetMessage(string.Empty);
            _stock.SetMessage(string.Empty);
            return;
        }
        var key = new SelectionKey(state.RoundId, state.LayoutSeed, state.SpeciesId);
        if (_state != null && _state.Session == state.Session && _map?.Key == key && state.Revision < _state.Revision)
            return;

        if (_state != null && _state.Session == state.Session && _map?.Key == key &&
            _state.Revision == state.Revision && _state.Owned == state.Owned && state.PlanSerial < _state.PlanSerial)
            return;
        var newMap = _map?.Key != key;
        var newSession = _state?.Session != state.Session || newMap;
        var changed = newSession || _state?.Revision != state.Revision || _state?.Owned != state.Owned;
        if (newMap)
        {
            _map = new RoundSelectionMaps(key.RoundId, key.LayoutSeed, [key.SpeciesId]).Get(key.SpeciesId);
            _canvas.SetMap(_map, NameOf);
        }
        _state = state;
        var plant = !string.IsNullOrEmpty(state.PlantName) && _loc.TryGetString(state.PlantName, out var named) ? named : state.SpeciesId;
        Title = Loc.GetString("scm-selector-plant-title", ("plant", plant));
        _canvas.Visible = true;
        if (changed)
        {
            _serial = newSession ? Math.Max(0, state.PlanSerial) : Math.Max(_serial, state.PlanSerial);
            CancelGesture();
            _planned = [];
            _synthesisReagent = null;
            _sent = 0;
            if (newSession)
                _canvas.Selected = -1;
        }
        if (!SelectionProgress.TryRestore(_map!, state.Owned, state.Revision, out _progress))
        {
            _quoted = false;
            _synthesisReagent = null;
            RefreshSynthesis();
            _canvas.Visible = false;
            _buy.Disabled = _clear.Disabled = true;
            _detail.SetMessage(Loc.GetString("scm-selector-status-invalid"));
            _price.SetMessage(string.Empty);
            return;
        }
        _canvas.Owned = state.Owned;
        // A server refresh can invalidate the formerly selected substance even without a new map.
        if (IsSynthesisPlan() && _synthesisReagent != null &&
            !state.SynthesisChoices.Contains(_synthesisReagent, StringComparer.Ordinal))
        {
            _synthesisReagent = null;
            SetPlan(_planned, false);
        }
        _quoted = _serial > 0 && state.PlanSerial == _serial && state.QuotedNodes.SequenceEqual(_planned) &&
            state.QuotedSynthesis == _synthesisReagent;
        if (_quoted && !state.CanPurchase)
            _sent = 0;

        Search();
        DrawDetails();
        if (_autoCommit == _serial && _autoCommit != 0 && state.PlanSerial == _serial)
        {
            _autoCommit = 0;
            if (_quoted && state.CanPurchase)
                Commit();
        }
    }

    private void Click(int id, bool twice)
    {
        if (_progress == null)
            return;
        _autoCommit = 0;
        _canvas.Selected = id;
        if (_progress.Owns(id))
        {
            DrawDetails();
            return;
        }

        if (twice)
        {
            // The first click toggled the path. Restore its previous set if that click removed the target.
            var source = _planned.Contains(id) ? _planned : _lastClick == id ? _beforeClick : [];
            var route = SelectionDraft.OnlyPath(_progress, source, id);
            if (!route.IsEmpty)
                SetPlan(route, true);
            return;
        }
        _beforeClick = _planned;
        _lastClick = id;
        SetPlan(SelectionDraft.Toggle(_progress, _planned, id), false);
    }

    private void SetPlan(ImmutableArray<int> plan, bool buyAfterQuote)
    {
        if (_state == null || _progress == null)
            return;
        _planned = plan;
        if (!IsSynthesisPlan())
            _synthesisReagent = null;
        _quoted = false;
        _sent = 0;
        _serial++;
        // Unlike a passive stat, selecting a chemical requires an explicit confirmation.
        _autoCommit = buyAfterQuote && !IsSynthesisPlan() ? _serial : 0;
        DrawDetails();
        Plan?.Invoke(_state.Session, _state.Revision, _serial, plan.ToArray(), _synthesisReagent);
    }

    private void Commit()
    {
        if (_state == null || !CanCommit())
            return;
        _sent = _serial;
        _buy.Disabled = true;
        Purchase?.Invoke(_state.Session, _state.Revision, _serial);
    }

    private bool IsSynthesisPlan() => _map != null && _progress != null &&
        SelectionUnique.IsSynthesis(_map, _planned) && !_progress.Owns(_planned[0]);

    private bool CanCommit() => _state != null && _quoted && _state.CanPurchase && !_planned.IsEmpty &&
        _sent != _serial && (!IsSynthesisPlan() ||
            _synthesisReagent != null && _state.SynthesisChoices.Contains(_synthesisReagent, StringComparer.Ordinal));

    private string ReagentName(string id) =>
        _prototypes.TryIndex<ReagentPrototype>(id, out var reagent) ? reagent.LocalizedName : id;

    private void RefreshSynthesis()
    {
        var visible = IsSynthesisPlan();
        if (!visible)
        {
            if (_synthesis.OptionsScroll.Parent is Popup popup)
                popup.Close();
            _synthesis.Visible = false;
            return;
        }
        var actual = _state!.SynthesisChoices.Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (_synthesis.ItemCount == 0 || !_synthesisChoices.SequenceEqual(actual))
        {
            if (_synthesis.OptionsScroll.Parent is Popup popup)
                popup.Close();
            _synthesisChoices = actual;
            _synthesis.Clear();
            _synthesis.AddItem(Loc.GetString("scm-selector-synthesis-choose"), 0);
            for (var i = 0; i < actual.Length; i++)
                _synthesis.AddItem(ReagentName(actual[i]), i + 1);
        }
        var selected = _synthesisReagent == null ? 0 : Array.IndexOf(_synthesisChoices, _synthesisReagent) + 1;
        if (_synthesis.SelectedId != selected)
            _synthesis.SelectId(selected);
        _synthesis.Disabled = actual.Length == 0;
        _synthesis.Visible = true;
    }

    private static string NameOf(SelectionNode node) =>
        Loc.GetString("scm-selector-trait-" + node.Trait.ToString().ToLowerInvariant());

    private static string TierOf(SelectionNode node) =>
        Loc.GetString("scm-selector-tier-" + node.Tier.ToString().ToLowerInvariant());

    private void Search()
    {
        var query = _search.Text.Trim();
        var matches = 0UL;
        if (_map != null && query.Length > 0)
        {
            foreach (var node in _map.Nodes)
                if ((NameOf(node) + " " + TierOf(node)).Contains(query, StringComparison.CurrentCultureIgnoreCase))
                    matches |= 1UL << node.Id;
        }
        _canvas.Matches = matches;
        _next.Disabled = matches == 0;
    }

    private void CancelGesture()
    {
        _canvas.ResetGesture();
        _beforeClick = [];
        _lastClick = -1;
        _autoCommit = 0;
    }

    private void Next()
    {
        CancelGesture();
        if (_map == null || _canvas.Matches == 0)
            return;
        for (var i = 1; i <= _map.Nodes.Length; i++)
        {
            var id = (_canvas.Selected + i) % _map.Nodes.Length;
            if ((_canvas.Matches & 1UL << id) == 0)
                continue;
            _canvas.Selected = id;
            _canvas.CenterNode(id);
            DrawDetails();
            return;
        }
    }

    private string Amounts<T>(Dictionary<string, T> values, Func<T, object> format) => string.Join(", ", values.OrderBy(x => x.Key, StringComparer.Ordinal).Select(p =>
    {
        var name = ReagentName(p.Key);
        return Loc.GetString("scm-selector-amount", ("name", name), ("amount", format(p.Value)));
    }));

    private void DrawDetails()
    {
        if (_state == null || _map == null || _progress == null)
            return;
        _canvas.Planned = _planned.Aggregate(0UL, (mask, id) => mask | 1UL << id);
        _clear.Disabled = _planned.IsEmpty;
        _buy.Disabled = !CanCommit();
        RefreshSynthesis();
        var detail = Loc.GetString("scm-selector-help");
        if ((uint) _canvas.Selected < (uint) _map.Nodes.Length)
        {
            var node = _map.Nodes[_canvas.Selected];
            var delta = _state.Deltas.GetValueOrDefault(node.Id, SelectionEffectDelta.ForNode(node));
            detail = NameOf(node) + (delta == 0 ? "" : $" {delta:+0;-0}") + " · " + TierOf(node);
            if (_progress.Owns(node.Id))
                detail += " · " + Loc.GetString("scm-selector-owned");
            if (node.Tier == SelectionTier.Unique)
            {
                detail += "\n" + Loc.GetString("scm-selector-effect-" + node.Trait.ToString().ToLowerInvariant());
                if (node.Trait == SelectionTrait.SelectiveSynthesis && _progress.Owns(node.Id) &&
                    _state.SelectedSynthesis is { } reagent)
                    detail += "\n" + Loc.GetString("scm-selector-synthesis-current", ("reagent", ReagentName(reagent)));
            }
            if (node.Trait is SelectionTrait.Maturation or SelectionTrait.Production)
                detail += " · " + Loc.GetString("scm-selector-min-cycle");
        }
        _detail.SetMessage(detail);
        var cost = !_quoted ? "…" : _state.Cost.Count == 0 ? "—" : Amounts(_state.Cost, static x => x);
        var line = _planned.IsEmpty ? Loc.GetString("scm-selector-plan-empty") :
            Loc.GetString("scm-selector-plan", ("count", _planned.Length), ("cost", cost));
        if ((_quoted || _planned.IsEmpty) && _state.StatusKey != null && _loc.TryGetString(_state.StatusKey, out var status))
            line += " · " + status;
        if (_quoted && _state.HasProjection)
            line += "\n" + Loc.GetString("scm-selector-projection", ("yield", _state.ProjectedYield), ("end", _state.ProjectedEndurance),
                ("life", _state.ProjectedLifespan), ("mat", _state.ProjectedMaturation), ("prod", _state.ProjectedProduction),
                ("pot", _state.ProjectedPotency));
        _price.SetMessage(line);
        // Preserve arbitrarily large unit totals and their fractional cents without converting through a numeric type.
        var separator = _loc.DefaultCulture?.NumberFormat.NumberDecimalSeparator ?? ".";
        var stored = _state.StoredPrecise.Count > 0 ? Amounts(_state.StoredPrecise, x => x.Replace(".", separator))
            : _state.Stored.Count > 0 ? Amounts(_state.Stored, static x => x) : Loc.GetString("scm-selector-empty");
        _stock.SetMessage(Loc.GetString("scm-selector-stored", ("stock", stored)));
    }
}
