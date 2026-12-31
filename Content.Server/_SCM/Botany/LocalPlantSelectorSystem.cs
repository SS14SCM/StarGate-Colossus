using System.Linq;
using System.Collections.Immutable;
using System.Numerics;
using System.Globalization;
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Server.GameTicking;
using Content.Server.Popups;
using Content.Shared._SCM.Botany.Selection;
using Content.Shared.ActionBlocker;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Examine;
using Content.Shared.FixedPoint;
using Content.Shared.GameTicking;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Verbs;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._SCM.Botany;

[RegisterComponent]
public sealed partial class LocalPlantSelectorComponent : Component
{
    public EntityUid? User, Target;
    public SeedData? Sample;
    public SelectionProgress? Progress;
    public SelectorSampleStats SampleStats;
    public ulong OccupantRevision;
    public int Session;
    public int Serial;
    public int[] Plan = [];
    public SelectionQuote? Quote;
    public string? PlanSynthesis;
    public SelectionSynthesisCurve? QuoteCurve;
    // Integer hundredths retain exact amounts even beyond the physical solution's representable range.
    public readonly Dictionary<string, BigInteger> Reserve = new();
    public int ReserveRound = -1;
    public ulong ReserveVersion, PublishedReserveVersion;
    public TimeSpan NextRefresh;
}

public readonly record struct SelectorSampleStats(int Yield, float Endurance, float Lifespan,
    float Maturation, float Production, float Potency);

public sealed partial class LocalPlantSelectorSystem : EntitySystem
{
    private static readonly IReadOnlyList<string> BankedReagents = SharedSelectorReserveSystem.Reagents;
    private const string Reservoir = "selector";
    private const string Outlet = "return";
    private static readonly FixedPoint2 TransferBatch = FixedPoint2.New(1000);
    private const string StatusChanged = "scm-selector-status-changed-target";
    private const string StatusPurchased = "scm-selector-status-purchased";

    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private SolutionTransferSystem _transfer = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ActionBlockerSystem _action = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private PlantHolderSystem _holders = default!;

    private RoundSelectionMaps? _maps;
    private int _roundId = -1;
    private int _nextSession;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<LocalPlantSelectorComponent, AfterInteractEvent>(OnAfterInteract);
        SubscribeLocalEvent<LocalPlantSelectorComponent, InteractUsingEvent>(OnBottleInput);
        SubscribeLocalEvent<LocalPlantSelectorComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<LocalPlantSelectorComponent, DroppedEvent>(OnDropped);
        SubscribeLocalEvent<LocalPlantSelectorComponent, SolutionTransferredEvent>(OnTransferred);
        SubscribeLocalEvent<LocalPlantSelectorComponent, GetVerbsEvent<Verb>>(OnReturnVerb);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundCleanup);
        Subs.BuiEvents<LocalPlantSelectorComponent>(PlantSelectorUiKey.Key, subs =>
        {
            subs.Event<PlantSelectorPlanMessage>(OnPlan);
            subs.Event<PlantSelectorPurchaseMessage>(OnPurchase);
            subs.Event<BoundUIClosedEvent>(OnUiClosed);
        });
    }

    private void OnRoundCleanup(RoundRestartCleanupEvent args)
    {
        var query = AllEntityQuery<LocalPlantSelectorComponent>();
        while (query.MoveNext(out var uid, out var component))
        {
            EndSession((uid, component));
            component.Reserve.Clear();
            component.ReserveRound = -1;
            component.ReserveVersion++;
            if (_solutions.TryGetSolution(uid, Reservoir, out var input, out _))
                _solutions.RemoveAllSolution(input.Value);
            if (_solutions.TryGetSolution(uid, Outlet, out var output, out _))
                _solutions.RemoveAllSolution(output.Value);
        }

        _botany.ClearRoundSelection();
        _maps = null;
        _roundId = -1;
    }

    private RoundSelectionMaps Maps()
    {
        if (_maps != null && _roundId == _ticker.RoundId)
            return _maps;

        if (_maps != null)
            _botany.ClearRoundSelection();

        _roundId = _ticker.RoundId;
        var recipes = SelectionUnique.Recipes.Where(pair => pair.Value.Keys.All(id =>
            BankedReagents.Contains(id) && _prototypes.HasIndex<ReagentPrototype>(id)))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        _maps = new RoundSelectionMaps(_roundId, _random.Next(1, int.MaxValue),
            _prototypes.EnumeratePrototypes<SeedPrototype>().Select(seed => seed.ID), recipes);
        return _maps;
    }

    private string? Species(SeedData seed)
    {
        if (seed.SpeciesId is { } id && _prototypes.HasIndex<SeedPrototype>(id))
            return id;

        // Old serialized samples may predate the explicit species identifier. Never guess on ambiguous names.
        var matches = _prototypes.EnumeratePrototypes<SeedPrototype>().Where(p => p.Name == seed.Name).Take(2).ToArray();
        return matches.Length == 1 ? matches[0].ID : null;
    }

    private static bool IsEligible(SeedData? seed) => seed != null && seed.Viable && !seed.Immutable &&
        seed.ProductPrototypes.Count > 0 && seed.Yield > 0 && seed.Yield < int.MaxValue &&
        float.IsFinite(seed.Endurance) && float.IsFinite(seed.Lifespan) &&
        float.IsFinite(seed.Maturation) && float.IsFinite(seed.Production) && float.IsFinite(seed.Potency);

    private static SelectorSampleStats Capture(SeedData seed) =>
        new(seed.Yield, seed.Endurance, seed.Lifespan, seed.Maturation, seed.Production, seed.Potency);

    private SelectionProgress CurrentProgress(SeedData seed, string species)
    {
        var map = Maps().Get(species);
        return seed.SelectionProgress?.Inherit(map) ?? SelectionProgress.Start(map);
    }

    private int NextSession()
    {
        if (_nextSession == int.MaxValue)
            _nextSession = 0;
        return ++_nextSession;
    }

    private static BigInteger Balance(LocalPlantSelectorComponent component, string reagent) =>
        component.Reserve.GetValueOrDefault(reagent);

    private void Deposit(EntityUid uid, LocalPlantSelectorComponent component)
    {
        if (component.ReserveRound != _ticker.RoundId)
        {
            component.Reserve.Clear();
            component.ReserveRound = _ticker.RoundId;
            component.ReserveVersion++;
        }

        if (!_solutions.TryGetSolution(uid, Reservoir, out var input, out var solution))
            return;

        foreach (var reagent in BankedReagents)
        {
            var id = new ReagentId(reagent, null);
            var amount = solution.GetReagentQuantity(id);
            if (amount <= FixedPoint2.Zero || !_solutions.RemoveReagent(input.Value, id, amount))
                continue;

            component.Reserve[reagent] = Balance(component, reagent) + amount.Value;
            component.ReserveVersion++;
        }
    }

    private static Dictionary<string, int> Inventory(LocalPlantSelectorComponent component) =>
        BankedReagents.ToDictionary(id => id,
            id => (int) BigInteger.Min(int.MaxValue, Balance(component, id) / 100));

    private static string ExactAmount(BigInteger cents)
    {
        var whole = BigInteger.DivRem(cents, 100, out var fraction);
        return fraction == 0 ? whole.ToString(CultureInfo.InvariantCulture) :
            whole.ToString(CultureInfo.InvariantCulture) + "." + ((int) fraction).ToString("00", CultureInfo.InvariantCulture);
    }

    private static Dictionary<string, string> ExactInventory(LocalPlantSelectorComponent component) =>
        BankedReagents.ToDictionary(id => id, id => ExactAmount(Balance(component, id)));

    private void OnTransferred(Entity<LocalPlantSelectorComponent> ent, ref SolutionTransferredEvent args)
    {
        if (args.To == ent.Owner)
            Deposit(ent.Owner, ent.Comp);
    }

    private bool CanReach(EntityUid user, EntityUid selector, EntityUid target) =>
        _hands.IsHolding(user, selector) && _action.CanInteract(user, target) &&
        _action.CanUseHeldEntity(user, selector) && _interaction.InRangeUnobstructed(user, target);

    private void OnBottleInput(EntityUid uid, LocalPlantSelectorComponent component, InteractUsingEvent args)
    {
        if (args.Handled || !TryComp<SolutionTransferComponent>(args.Used, out var transfer) || !transfer.CanSend ||
            !_hands.IsHolding(args.User, args.Used) || !_action.CanInteract(args.User, uid) ||
            !_interaction.InRangeUnobstructed(args.User, uid) ||
            !_solutions.TryGetDrainableSolution(args.Used, out var source, out _) ||
            !_solutions.TryGetSolution(uid, Reservoir, out var input, out _))
            return;

        args.Handled = true;
        Deposit(uid, component);
        _transfer.Transfer(args.User, args.Used, source.Value, uid, input.Value, transfer.TransferAmount);
        Deposit(uid, component);
    }

    private void OnAfterInteract(EntityUid uid, LocalPlantSelectorComponent component, AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } target)
            return;

        if (!TryComp<PlantHolderComponent>(target, out var holder))
        {
            // Held selector can import from a barrel directly; the input solution is just a transfer staging area.
            if (CanReach(args.User, uid, target) &&
                _solutions.TryGetDrainableSolution(target, out var source, out _) &&
                _solutions.TryGetSolution(uid, Reservoir, out var input, out _))
            {
                args.Handled = true;
                Deposit(uid, component);
                _transfer.Transfer(args.User, target, source.Value, uid, input.Value, TransferBatch);
                Deposit(uid, component);
            }
            return;
        }

        args.Handled = true;
        Deposit(uid, component);
        if (holder.Dead || !IsEligible(holder.Seed) || !CanReach(args.User, uid, target) ||
            Species(holder.Seed!) is not { } species)
        {
            _popup.PopupEntity(Loc.GetString("scm-local-selector-invalid"), target, args.User);
            return;
        }

        EndSession((uid, component));
        component.User = args.User;
        component.Target = target;
        component.Sample = holder.Seed;
        component.SampleStats = Capture(holder.Seed!);
        component.OccupantRevision = holder.OccupantRevision;
        component.Progress = CurrentProgress(holder.Seed!, species);
        component.Session = NextSession();
        component.NextRefresh = _timing.CurTime;
        component.PublishedReserveVersion = component.ReserveVersion;

        if (!_ui.TryOpenUi(uid, PlantSelectorUiKey.Key, args.User))
        {
            EndSession((uid, component));
            return;
        }

        Publish((uid, component));
    }

    private void OnExamined(EntityUid uid, LocalPlantSelectorComponent component, ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || !_solutions.TryGetSolution(uid, Reservoir, out _, out var solution))
            return;

        var balance = component.ReserveRound == _ticker.RoundId
            ? Balance(component, SelectionProgress.Mutagen) : BigInteger.Zero;
        var pending = solution.GetReagentQuantity(new ReagentId(SelectionProgress.Mutagen, null)).Value;
        args.PushMarkup(Loc.GetString("scm-local-selector-reserve", ("available", ExactAmount(balance + pending))));
    }

    // Return a selected reagent in batches into a held container; a rejected transfer never debits the reserve.
    private void OnReturnVerb(Entity<LocalPlantSelectorComponent> ent, ref GetVerbsEvent<Verb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.Using is not { } container || container == ent.Owner ||
            !_solutions.TryGetRefillableSolution(container, out _, out _))
            return;

        var user = args.User;
        if (_solutions.TryGetSolution(ent.Owner, Reservoir, out _, out var unsettled) && unsettled.Volume > FixedPoint2.Zero)
        {
            args.Verbs.Add(new Verb
            {
                Text = Loc.GetString("scm-local-selector-return-liquid"),
                Act = () => Return(ent, container, user, null),
            });
        }

        if (ent.Comp.ReserveRound != _ticker.RoundId)
            return;
        foreach (var reagent in BankedReagents)
        {
            if (Balance(ent.Comp, reagent) <= 0)
                continue;
            var id = reagent;
            args.Verbs.Add(new Verb
            {
                Text = Loc.GetString("scm-local-selector-withdraw", ("reagent",
                    _prototypes.Index<ReagentPrototype>(id).LocalizedName)),
                Act = () => Return(ent, container, user, id),
            });
        }
    }

    private void Return(Entity<LocalPlantSelectorComponent> ent, EntityUid container, EntityUid user, string? reagent)
    {
        if (!_hands.IsHolding(user, container) || !_action.CanInteract(user, ent.Owner) ||
            !_interaction.InRangeUnobstructed(user, ent.Owner) ||
            !_solutions.TryGetRefillableSolution(container, out var target, out var targetSolution))
            return;

        Deposit(ent.Owner, ent.Comp);
        if (reagent == null)
        {
            if (_solutions.TryGetSolution(ent.Owner, Reservoir, out var input, out _))
                _transfer.Transfer(user, ent.Owner, input.Value, container, target.Value, TransferBatch);
            return;
        }

        if (!BankedReagents.Contains(reagent) || !_solutions.TryGetSolution(ent.Owner, Outlet, out var source, out var output) ||
            output.Volume != FixedPoint2.Zero)
            return;

        var balance = Balance(ent.Comp, reagent);
        var maxCents = Math.Min(TransferBatch.Value, targetSolution.AvailableVolume.Value);
        var cents = (int) BigInteger.Min(balance, maxCents);
        if (cents <= 0)
            return;

        var amount = FixedPoint2.FromCents(cents);
        if (!_solutions.TryAddReagent(source.Value, reagent, amount))
            return;

        var transferred = _transfer.Transfer(user, ent.Owner, source.Value, container, target.Value, amount);
        // Any unsent fluid returns to the abstract reserve because only the successfully transferred quantity is debited.
        _solutions.RemoveAllSolution(source.Value);
        if (transferred <= FixedPoint2.Zero)
            return;

        ent.Comp.Reserve[reagent] = balance - transferred.Value;
        ent.Comp.ReserveVersion++;
    }

    private void OnDropped(EntityUid uid, LocalPlantSelectorComponent component, DroppedEvent args) =>
        EndSession((uid, component));

    private void OnUiClosed(Entity<LocalPlantSelectorComponent> ent, ref BoundUIClosedEvent args)
    {
        if (ent.Comp.User == args.Actor)
        {
            ClearSession(ent.Comp);
            _ui.SetUiState(ent.Owner, PlantSelectorUiKey.Key, null);
        }
    }

    private void EndSession(Entity<LocalPlantSelectorComponent> ent)
    {
        var user = ent.Comp.User;
        ClearSession(ent.Comp);
        if (user != null && Exists(ent.Owner))
        {
            _ui.CloseUi(ent.Owner, PlantSelectorUiKey.Key, user);
            _ui.SetUiState(ent.Owner, PlantSelectorUiKey.Key, null);
        }
    }

    private static void ClearSession(LocalPlantSelectorComponent component)
    {
        component.User = component.Target = null;
        component.Sample = null;
        component.Progress = null;
        component.Session = component.Serial = 0;
        component.Plan = [];
        component.Quote = null;
        component.PlanSynthesis = null;
        component.QuoteCurve = null;
    }

    private bool Validate(Entity<LocalPlantSelectorComponent> ent, EntityUid user,
        out PlantHolderComponent holder)
    {
        holder = default!;
        var component = ent.Comp;
        if (component.User != user || component.Target is not { } target ||
            component.Progress is not { } progress || component.Sample is not { } sample ||
            !_ui.IsUiOpen(ent.Owner, PlantSelectorUiKey.Key, user) ||
            !CanReach(user, ent.Owner, target) || !TryComp<PlantHolderComponent>(target, out var plant) ||
            plant.Dead || plant.OccupantRevision != component.OccupantRevision ||
            !ReferenceEquals(plant.Seed, sample) || !IsEligible(sample))
        {
            if (component.User == user)
                EndSession(ent);
            return false;
        }

        if (progress.Map.Key.RoundId != _ticker.RoundId ||
            Species(sample) != progress.Map.Key.SpeciesId)
        {
            EndSession(ent);
            return false;
        }

        holder = plant;
        // Ordinary mutagen can change base traits in place without replacing SeedData.
        // Old plans cannot be charged against a different forecast.
        if (Capture(sample) != component.SampleStats)
        {
            component.SampleStats = Capture(sample);
            component.Session = NextSession();
            component.Serial = 0;
            component.Plan = [];
            component.Quote = null;
            component.PlanSynthesis = null;
            component.QuoteCurve = null;
            Publish(ent, StatusChanged);
            return false;
        }
        return true;
    }

    private SelectionQuote Quote(EntityUid selector, SelectionProgress progress, int[] plan,
        string? synthesis, out SelectionSynthesisCurve? curve)
    {
        curve = null;
        var component = Comp<LocalPlantSelectorComponent>(selector);
        Deposit(selector, component);
        var inventory = Inventory(component);
        var sample = component.Sample!;
        var actualRecipe = sample.Chemicals;
        if (!SelectionUnique.IsSynthesisChoice(progress, plan, synthesis, actualRecipe.Keys))
            return new SelectionQuote(SelectionError.InvalidPlan, ImmutableDictionary<string, int>.Empty, progress);

        if (SelectionUnique.IsSynthesis(progress.Map, plan))
        {
            if (synthesis == null || !_prototypes.HasIndex<ReagentPrototype>(synthesis) ||
                actualRecipe.Keys.Any(id => !_prototypes.HasIndex<ReagentPrototype>(id)) ||
                !SelectionSynthesisCurve.TryCreate(actualRecipe.ToDictionary(pair => pair.Key, pair =>
                    new SelectionSynthesisTerm(pair.Value.Min, pair.Value.Max, pair.Value.PotencyDivisor)),
                    synthesis, out curve))
                return new SelectionQuote(SelectionError.InvalidPlan, ImmutableDictionary<string, int>.Empty, progress);
        }

        return plan.Length == 1 && (uint) plan[0] < (uint) progress.Map.Nodes.Length &&
            progress.Map.Nodes[plan[0]].Tier == SelectionTier.Unique
            ? progress.QuoteUnique(progress.Stamp, plan[0], inventory)
            : progress.QuotePlan(progress.Stamp, plan, inventory);
    }

    private static bool SameCurve(SelectionSynthesisCurve? left, SelectionSynthesisCurve? right) =>
        left == null ? right == null : left.SameCurve(right);

    private static SelectionSynthesisCurve? CurveFor(SeedData sample, SelectionProgress progress,
        SelectionSynthesisCurve? newlyQuoted) => SelectionUnique.Has(progress, SelectionTrait.SelectiveSynthesis)
        ? newlyQuoted ?? sample.SynthesisCurve : null;

    // A changed chemical recipe invalidates the accepted quote, even when the plant reference and base stats
    // have not changed. The user must create a new quote rather than buy an implicitly refreshed recipe.
    private void InvalidateQuote(Entity<LocalPlantSelectorComponent> ent)
    {
        var component = ent.Comp;
        component.Session = NextSession();
        component.Serial = 0;
        component.Plan = [];
        component.PlanSynthesis = null;
        component.Quote = null;
        component.QuoteCurve = null;
        Publish(ent, StatusChanged);
    }

    private void OnPlan(Entity<LocalPlantSelectorComponent> ent, ref PlantSelectorPlanMessage args)
    {
        var component = ent.Comp;
        if (!Validate(ent, args.Actor, out _) || component.Progress is not { } progress ||
            args.Session != component.Session || args.Revision != progress.Stamp.Revision ||
            args.Serial <= component.Serial || args.Nodes == null)
            return;

        component.Serial = args.Serial;
        component.Plan = args.Nodes.Length < progress.Map.Nodes.Length ? args.Nodes.ToArray() : [];
        component.PlanSynthesis = args.SynthesisReagent;
        component.QuoteCurve = null;
        component.Quote = component.Plan.Length == 0 ? null :
            Quote(ent.Owner, progress, component.Plan, component.PlanSynthesis, out component.QuoteCurve);
        var status = args.Nodes.Length >= progress.Map.Nodes.Length ? "scm-selector-status-invalid" :
            SelectionUnique.IsSynthesis(progress.Map, component.Plan) && component.PlanSynthesis == null
                ? "scm-selector-status-choose-synthesis" : null;
        Publish(ent, status);
    }

    private void OnPurchase(Entity<LocalPlantSelectorComponent> ent, ref PlantSelectorPurchaseMessage args)
    {
        var component = ent.Comp;
        if (!Validate(ent, args.Actor, out var holder) || component.Progress is not { } progress ||
            args.Session != component.Session || args.Revision != progress.Stamp.Revision ||
            args.Serial != component.Serial || component.Quote is not { Error: SelectionError.None } original ||
            component.Plan.Length == 0)
            return;

        var confirmed = Quote(ent.Owner, progress, component.Plan, component.PlanSynthesis, out var confirmedCurve);
        if (!SameCurve(component.QuoteCurve, confirmedCurve))
        {
            InvalidateQuote(ent);
            return;
        }
        component.Quote = confirmed;
        if (confirmed.Error != SelectionError.None ||
            confirmed.Result.Stamp != original.Result.Stamp ||
            !confirmed.Cost.OrderBy(x => x.Key).SequenceEqual(original.Cost.OrderBy(x => x.Key)))
        {
            Publish(ent, confirmed.Error == SelectionError.None ? "scm-selector-status-stale" : null);
            return;
        }

        // A reserve is independent of the physical transfer solution, so validating all costs and
        // debiting them in one event cannot partially consume a multi-reagent purchase.
        foreach (var (reagent, cost) in confirmed.Cost)
        {
            if (cost <= 0 || !BankedReagents.Contains(reagent) || Balance(component, reagent) < (BigInteger) cost * 100)
            {
                Publish(ent, "scm-selector-status-insufficient");
                return;
            }
        }

        var sample = holder.Seed!;
        var selected = sample.Clone();
        selected.SpeciesPrototypeId = progress.Map.Key.SpeciesId;
        selected.SetSelectionProgress(confirmed.Result, CurveFor(sample, confirmed.Result, confirmedCurve));
        foreach (var (reagent, cost) in confirmed.Cost)
            component.Reserve[reagent] = Balance(component, reagent) - (BigInteger) cost * 100;
        component.ReserveVersion++;

        holder.Seed = selected;
        if (component.Target is { } target)
        {
            _holders.CheckLevelSanity(target, holder);
            _holders.UpdateSprite(target, holder);
        }
        component.Sample = selected;
        component.SampleStats = Capture(selected);
        component.Progress = confirmed.Result;
        component.Serial = 0;
        component.Plan = [];
        component.Quote = null;
        component.PlanSynthesis = null;
        component.QuoteCurve = null;
        component.PublishedReserveVersion = component.ReserveVersion;
        Publish(ent, StatusPurchased);
    }

    private void Publish(Entity<LocalPlantSelectorComponent> ent, string? status = null)
    {
        var component = ent.Comp;
        if (component.Progress is not { } progress || component.Sample is not { } sample)
            return;

        var state = new PlantSelectorUiState
        {
            Session = component.Session,
            RoundId = progress.Map.Key.RoundId,
            LayoutSeed = progress.Map.Key.LayoutSeed,
            SpeciesId = progress.Map.Key.SpeciesId,
            PlantName = sample.DisplayName,
            Owned = progress.Stamp.Owned,
            Revision = progress.Stamp.Revision,
            PlanSerial = component.Serial,
            QuotedNodes = component.Plan.ToArray(),
            Stored = Inventory(component),
            StoredPrecise = ExactInventory(component),
            Deltas = progress.Map.Nodes.ToDictionary(node => node.Id, SelectionEffectDelta.ForNode),
            StatusKey = status,
            SynthesisChoices = sample.SynthesisCurve == null
                ? sample.Chemicals.Keys.Where(id => _prototypes.HasIndex<ReagentPrototype>(id)).OrderBy(id => id, StringComparer.Ordinal).ToArray()
                : [],
            SelectedSynthesis = sample.SynthesisCurve?.Selected,
            QuotedSynthesis = component.QuoteCurve?.Selected,
        };

        if (component.Quote is { } quote)
        {
            state.Cost = quote.Cost.ToDictionary(x => x.Key, x => x.Value);
            state.CanPurchase = quote.Error == SelectionError.None && quote.Cost.Count > 0 && status == null;
            state.StatusKey ??= PlantSelectorUiState.ErrorKey(quote.Error);
            if (state.CanPurchase)
            {
                var preview = sample.Clone();
                preview.SpeciesPrototypeId = progress.Map.Key.SpeciesId;
                preview.SetSelectionProgress(quote.Result, CurveFor(sample, quote.Result, component.QuoteCurve));
                state.HasProjection = true;
                state.ProjectedYield = preview.EffectiveYield;
                state.ProjectedEndurance = preview.EffectiveEndurance;
                state.ProjectedLifespan = preview.EffectiveLifespan;
                state.ProjectedMaturation = preview.EffectiveMaturation;
                state.ProjectedProduction = preview.EffectiveProduction;
                state.ProjectedPotency = preview.EffectivePotency;
            }
        }

        component.PublishedReserveVersion = component.ReserveVersion;
        _ui.SetUiState(ent.Owner, PlantSelectorUiKey.Key, state);
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<LocalPlantSelectorComponent>();
        var now = _timing.CurTime;
        while (query.MoveNext(out var uid, out var component))
        {
            if (component.User is not { } user || component.NextRefresh > now)
                continue;

            component.NextRefresh = now + TimeSpan.FromMilliseconds(250);
            var ent = (uid, component);
            if (!Validate(ent, user, out _) || component.Progress is not { } progress)
                continue;

            Deposit(uid, component);
            if (component.PublishedReserveVersion == component.ReserveVersion && component.QuoteCurve == null)
                continue;

            if (component.Plan.Length > 0)
            {
                var quote = Quote(uid, progress, component.Plan, component.PlanSynthesis, out var curve);
                if (!SameCurve(component.QuoteCurve, curve))
                {
                    InvalidateQuote(ent);
                    continue;
                }
                if (component.PublishedReserveVersion == component.ReserveVersion)
                    continue;
                component.Quote = quote;
            }
            Publish(ent);
        }
    }
}
