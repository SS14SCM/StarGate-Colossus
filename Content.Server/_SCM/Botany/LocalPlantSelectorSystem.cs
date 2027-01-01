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
using Content.Shared._SCM.Botany.Selection.Effects;
using Content.Shared._SCM.Botany.Selection.Map;
using Content.Shared._Mono.PlantAnalyzer;
using Content.Server._Mono.Botany.PlantAnalyzer;
using Content.Shared._SCM.Botany;
using Content.Shared.Containers.ItemSlots;
using System.Diagnostics.CodeAnalysis;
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
using Content.Shared.Materials;
using Content.Shared.Verbs;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._SCM.Botany;

[RegisterComponent]
public sealed partial class LocalPlantSelectorComponent : Component
{
    // Exact hundredths, independent of FixedPoint2's physical transfer capacity.
    public readonly Dictionary<string, BigInteger> Reserve = new();
    public int ReserveRound = -1;
    public ulong ReserveVersion;
}

public sealed partial class LocalPlantSelectorSystem : EntitySystem
{
    private static readonly IReadOnlyList<string> BankedReagents = SharedSelectorReserveSystem.Reagents;
    private const string Mutagen = "UnstableMutagen";
    private const string Reservoir = "selector";
    private const string Outlet = "return";
    private const string SelectorSlot = "plant-selector-module";
    private const PlantSelectorUiKey Key = PlantSelectorUiKey.Key;
    private static readonly FixedPoint2 TransferBatch = FixedPoint2.New(1000);

    // Lagoon recipes, deliberately tied to the adapted real species output IDs.
    private static readonly Dictionary<string, Dictionary<string, int>> UniqueCosts = new(StringComparer.Ordinal)
    {
        ["selfharvest"] = new() { ["SCMAurelin"] = 3000, ["SCMFangsap"] = 3000 },
        ["sleep"] = new() { ["SCMFangsap"] = 3000, ["SCMBumanin"] = 3000 },
        ["synthesis"] = new() { ["SCMAurelin"] = 6000, ["SCMFangsap"] = 6000, ["SCMBumanin"] = 6000 },
    };

    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private SolutionTransferSystem _transfer = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ActionBlockerSystem _action = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private PlantHolderSystem _holders = default!;
    [Dependency] private PlantAnalyzerSystem _analyzer = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private BotanySpeciesVariantSystem _variants = default!;
    [Dependency] private SCMFoodFreshnessSystem _freshness = default!;

    private GenomeRoundCache? _maps;
    private int _roundId = -1;
    private readonly Dictionary<EntityUid, ScanSession> _sessions = new();
    private TimeSpan _nextRefresh;

    private sealed class ScanSession(EntityUid actor, EntityUid host, EntityUid module, EntityUid target)
    {
        public readonly EntityUid Actor = actor;
        public readonly EntityUid Host = host;
        public readonly EntityUid Module = module;
        public readonly EntityUid Target = target;
        public bool Mounted => Host != Module;
        public readonly string Id = Guid.NewGuid().ToString("N");
        public string Revision = Guid.NewGuid().ToString("N");
        public long Version, LastRequest;
        public SeedData? Sample;
        public ulong OccupantRevision;
        public GameGenomeBaseline? Baseline;
        public GenomeLineageProgress? Progress;
        public ulong ReserveVersion;
        public int? PriorHarvests;
        public float? ReadyToxin;
        public PendingPlan? Pending;
    }

    private sealed record PendingPlan(long Request, long Version, PurchaseQuote Quote, string[] Plan, string? PathTarget);

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantAnalyzerComponent, ReclaimAttemptEvent>(OnAnalyzerReclaimAttempt);
        SubscribeLocalEvent<LocalPlantSelectorComponent, ReclaimAttemptEvent>(OnSelectorReclaimAttempt);
        SubscribeLocalEvent<LocalPlantSelectorComponent, AfterInteractEvent>(OnAfterInteract);
        SubscribeLocalEvent<LocalPlantSelectorComponent, InteractUsingEvent>(OnBottleInput);
        SubscribeLocalEvent<PlantAnalyzerComponent, InteractUsingEvent>(OnMountedBottleInput);
        SubscribeLocalEvent<PlantAnalyzerComponent, GetVerbsEvent<Verb>>(OnMountedReturnVerb);
        SubscribeLocalEvent<LocalPlantSelectorComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<LocalPlantSelectorComponent, DroppedEvent>(OnDropped);
        SubscribeLocalEvent<LocalPlantSelectorComponent, SolutionTransferredEvent>(OnTransferred);
        SubscribeLocalEvent<LocalPlantSelectorComponent, GetVerbsEvent<Verb>>(OnReturnVerb);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundCleanup);
        Subs.BuiEvents<LocalPlantSelectorComponent>(Key, subs =>
        {
            subs.Event<SelectorPlanMessage>((Entity<LocalPlantSelectorComponent> ent, ref SelectorPlanMessage msg) => OnPlan(ent.Owner, msg));
            subs.Event<SelectorUniqueStudyMessage>((Entity<LocalPlantSelectorComponent> ent, ref SelectorUniqueStudyMessage msg) => StudyUnique(ent.Owner, msg));
            subs.Event<BoundUIClosedEvent>((Entity<LocalPlantSelectorComponent> ent, ref BoundUIClosedEvent msg) => OnClosed(ent.Owner, msg.Actor));
        });
        Subs.BuiEvents<PlantAnalyzerComponent>(Key, subs =>
        {
            subs.Event<SelectorPlanMessage>((Entity<PlantAnalyzerComponent> ent, ref SelectorPlanMessage msg) => OnPlan(ent.Owner, msg));
            subs.Event<SelectorUniqueStudyMessage>((Entity<PlantAnalyzerComponent> ent, ref SelectorUniqueStudyMessage msg) => StudyUnique(ent.Owner, msg));
            // The analyzer owns the general BoundUIClosedEvent on this component.
        });
    }

    private void OnAnalyzerReclaimAttempt(Entity<PlantAnalyzerComponent> ent, ref ReclaimAttemptEvent args)
    {
        if (_slots.TryGetSlot(ent.Owner, SelectorSlot, out var slot) && slot.Item != null)
            args.Reason = "scm-reclaimer-detach-selector";
    }

    private void OnSelectorReclaimAttempt(Entity<LocalPlantSelectorComponent> ent, ref ReclaimAttemptEvent args)
    {
        // Never rebuild or convert the arbitrary-sized reserve into a physical solution here.
        if (ent.Comp.ReserveRound == _ticker.RoundId && ent.Comp.Reserve.Values.Any(value => value > 0) ||
            _solutions.TryGetSolution(ent.Owner, Reservoir, out _, out var input) && input.Volume > FixedPoint2.Zero ||
            _solutions.TryGetSolution(ent.Owner, Outlet, out _, out var output) && output.Volume > FixedPoint2.Zero)
            args.Reason = "scm-reclaimer-empty-selector";
    }

    private void OnRoundCleanup(RoundRestartCleanupEvent args)
    {
        foreach (var session in _sessions.Values.ToArray())
            EndSession(session);
        var query = AllEntityQuery<LocalPlantSelectorComponent>();
        while (query.MoveNext(out var uid, out var component))
        {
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

    private bool FreshnessSupported(SeedData seed) => seed.ProductPrototypes.Count > 0 &&
        seed.ProductPrototypes.All(_freshness.IsSupportedRawPrototype);
    private decimal? Freshness(SeedData seed) => FreshnessSupported(seed) ? SelectorFreshnessRules.RawMinutes : null;

    private GenomeRoundCache Maps()
    {
        if (_maps != null && _roundId == _ticker.RoundId)
            return _maps;
        if (_maps != null)
            _botany.ClearRoundSelection();
        _roundId = _ticker.RoundId;
        var templates = _prototypes.EnumeratePrototypes<SeedPrototype>().Where(seed => !seed.Immutable).ToArray();
        var ids = templates.Select(seed => seed.ID).ToHashSet(StringComparer.Ordinal);
        var transitions = templates.SelectMany(seed => seed.MutationPrototypes
            .Where(target => ids.Contains(target.Id)).Select(target => new SpeciesTransition(seed.ID, target.Id)));
        var freshnessEffects = EffectCatalog.All.Where(effect => effect.Terms.Any(t => t.Target == EffectTarget.FreshnessMinutes))
            .Select(effect => effect.Id).ToHashSet(StringComparer.Ordinal);
        var excluded = templates.Where(seed => !FreshnessSupported(seed))
            .ToDictionary(seed => seed.ID, _ => (IReadOnlySet<string>) freshnessEffects, StringComparer.Ordinal);
        var uniques = EffectCatalog.UniqueProperties.Where(property => UniqueCosts.TryGetValue(property.Id, out var costs) &&
            costs.Keys.All(id => BankedReagents.Contains(id) &&
                _prototypes.TryIndex<ReagentPrototype>(id, out var reagent) && !reagent.Abstract)).ToArray();
        return _maps = new GenomeRoundCache(Guid.NewGuid().ToString("N"), ids, transitions,
            EffectCatalog.GeneratorProperties, excluded, uniques);
    }

    private string? Species(SeedData seed)
    {
        if (seed.SpeciesId is { } id && _prototypes.HasIndex<SeedPrototype>(id))
            return id;
        var matches = _prototypes.EnumeratePrototypes<SeedPrototype>().Where(p => p.Name == seed.Name).Take(2).ToArray();
        return matches.Length == 1 ? matches[0].ID : null;
    }

    private static bool IsEligible(SeedData? seed) => seed != null && !seed.Immutable &&
        seed.ProductPrototypes.Count > 0 && seed.Yield >= 0 && seed.Yield < int.MaxValue &&
        float.IsFinite(seed.Endurance) && float.IsFinite(seed.Lifespan) &&
        float.IsFinite(seed.Maturation) && float.IsFinite(seed.Production) && float.IsFinite(seed.Potency);

    private bool TryRead(EntityUid target, [NotNullWhen(true)] out SeedData? seed,
        out ulong revision, out int? priorHarvests, out float? readyToxin)
    {
        revision = 0;
        priorHarvests = null;
        readyToxin = null;
        seed = null;
        if (TerminatingOrDeleted(target) || EntityManager.IsQueuedForDeletion(target))
            return false;
        if (TryComp<PlantHolderComponent>(target, out var holder))
        {
            if (holder.Dead || holder.Health <= 0)
                return false;
            seed = holder.Seed;
            revision = holder.OccupantRevision;
            priorHarvests = holder.SelectionHarvests;
            readyToxin = holder.Harvest ? holder.Toxins : null;
        }
        else if (TryComp<SeedComponent>(target, out var packet))
            _botany.TryGetSeed(packet, out seed);
        return IsEligible(seed) && seed != null && Species(seed) != null;
    }

    private bool CanAccess(ScanSession s) =>
        !TerminatingOrDeleted(s.Host) && !TerminatingOrDeleted(s.Module) &&
        CanReach(s.Actor, s.Host, s.Target) &&
        (!s.Mounted ||
            TryComp<PlantAnalyzerComponent>(s.Host, out var analyzer) &&
            analyzer.ScanUser == s.Actor && analyzer.ScannedEntity == s.Target &&
            _ui.IsUiOpen(s.Host, PlantAnalyzerUiKey.Key, s.Actor) &&
            _slots.TryGetSlot(s.Host, SelectorSlot, out var slot) && slot.Item == s.Module);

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

    private static string ExactAmount(BigInteger cents)
    {
        var whole = BigInteger.DivRem(cents, 100, out var fraction);
        return fraction == 0 ? whole.ToString(CultureInfo.InvariantCulture) :
            whole.ToString(CultureInfo.InvariantCulture) + "." + ((int) fraction).ToString("00", CultureInfo.InvariantCulture);
    }

    private void OnTransferred(Entity<LocalPlantSelectorComponent> ent, ref SolutionTransferredEvent args)
    {
        if (args.To == ent.Owner)
            Deposit(ent.Owner, ent.Comp);
    }

    private bool CanReach(EntityUid user, EntityUid selector, EntityUid target) =>
        _hands.GetActiveItem(user) == selector && _action.CanInteract(user, target) &&
        _action.CanUseHeldEntity(user, selector) && _interaction.InRangeAndAccessible(user, target);

    private void OnBottleInput(EntityUid uid, LocalPlantSelectorComponent component, InteractUsingEvent args) =>
        BottleInput(uid, uid, component, args);

    private void OnMountedBottleInput(EntityUid host, PlantAnalyzerComponent _, InteractUsingEvent args)
    {
        if (_analyzer.TryGetMountedSelector(host, out var module))
            BottleInput(host, module, Comp<LocalPlantSelectorComponent>(module), args);
    }

    private void BottleInput(EntityUid host, EntityUid module, LocalPlantSelectorComponent component, InteractUsingEvent args)
    {
        if (args.Handled || !TryComp<SolutionTransferComponent>(args.Used, out var transfer) || !transfer.CanSend ||
            !_hands.IsHolding(args.User, args.Used) || !_action.CanInteract(args.User, host) ||
            !_interaction.InRangeAndAccessible(args.User, host))
            return;

        args.Handled = Fill(module, component, args.User, args.Used, transfer.TransferAmount);
    }

    // Access checks belong to the clicked/held device; the solution and its filter always belong to the module.
    private bool Fill(EntityUid module, LocalPlantSelectorComponent component, EntityUid user, EntityUid container, FixedPoint2 amount)
    {
        if (!_solutions.TryGetDrainableSolution(container, out var source, out _) ||
            !_solutions.TryGetSolution(module, Reservoir, out var input, out _))
            return false;

        Deposit(module, component);
        _transfer.Transfer(user, container, source.Value, module, input.Value, amount);
        return true;
    }

    public bool TryFillMounted(EntityUid host, EntityUid user, EntityUid container) =>
        _analyzer.TryGetMountedSelector(host, out var module) && CanReach(user, host, container) &&
        Fill(module, Comp<LocalPlantSelectorComponent>(module), user, container, TransferBatch);


    private void OnAfterInteract(EntityUid uid, LocalPlantSelectorComponent component, AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } target || !CanReach(args.User, uid, target))
            return;
        if (HasComp<PlantHolderComponent>(target) || HasComp<SeedComponent>(target))
        {
            args.Handled = true;
            if (!Open(new ScanSession(args.User, uid, uid, target)))
                _popup.PopupEntity(Loc.GetString("scm-local-selector-invalid"), target, args.User);
            return;
        }
        args.Handled = Fill(uid, component, args.User, target, TransferBatch);
    }

    public bool TryOpenFromAnalyzer(EntityUid selector, EntityUid analyzer, EntityUid actor, EntityUid target) =>
        HasComp<LocalPlantSelectorComponent>(selector) && HasComp<PlantAnalyzerComponent>(analyzer) &&
        Open(new ScanSession(actor, analyzer, selector, target));

    public void CloseMountedSelector(EntityUid analyzer, EntityUid actor)
    {
        if (_sessions.TryGetValue(analyzer, out var session) && session.Actor == actor && session.Mounted)
            EndSession(session);
    }

    private bool Open(ScanSession session)
    {
        if (!CanAccess(session) || !TryComp<LocalPlantSelectorComponent>(session.Module, out var component))
            return false;
        Deposit(session.Module, component);
        if (!Refresh(session, component, true, false))
            return false;
        // A module can serve at most one bound specimen at a time.
        foreach (var previous in _sessions.Values.Where(s => s.Host == session.Host || s.Module == session.Module).ToArray())
            EndSession(previous);
        _sessions.Add(session.Host, session);
        if (!_ui.TryOpenUi(session.Host, Key, session.Actor))
        {
            EndSession(session);
            return false;
        }
        Publish(session, component);
        return _sessions.TryGetValue(session.Host, out var current) && ReferenceEquals(current, session);
    }

    private void OnExamined(EntityUid uid, LocalPlantSelectorComponent component, ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || !_solutions.TryGetSolution(uid, Reservoir, out _, out var solution))
            return;
        var balance = component.ReserveRound == _ticker.RoundId ? Balance(component, Mutagen) : BigInteger.Zero;
        var pending = solution.GetReagentQuantity(new ReagentId(Mutagen, null)).Value;
        args.PushMarkup(Loc.GetString("scm-local-selector-reserve", ("available", ExactAmount(balance + pending))));
    }

    // Return a selected reagent in batches into a held container; a rejected transfer never debits the reserve.
    private void OnReturnVerb(Entity<LocalPlantSelectorComponent> ent, ref GetVerbsEvent<Verb> args) =>
        AddReturnVerbs(ent.Owner, ent, ref args);

    private void OnMountedReturnVerb(Entity<PlantAnalyzerComponent> host, ref GetVerbsEvent<Verb> args)
    {
        if (_analyzer.TryGetMountedSelector(host.Owner, out var module))
            AddReturnVerbs(host.Owner, (module, Comp<LocalPlantSelectorComponent>(module)), ref args);
    }

    private void AddReturnVerbs(EntityUid host, Entity<LocalPlantSelectorComponent> ent, ref GetVerbsEvent<Verb> args)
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
                Act = () => Return(host, ent, container, user, null),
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
                Act = () => Return(host, ent, container, user, id),
            });
        }
    }

    private void Return(EntityUid host, Entity<LocalPlantSelectorComponent> ent, EntityUid container, EntityUid user, string? reagent)
    {
        if (TerminatingOrDeleted(host) || TerminatingOrDeleted(ent.Owner) ||
            (host != ent.Owner && (!_analyzer.TryGetMountedSelector(host, out var current) || current != ent.Owner)) ||
            !_hands.IsHolding(user, container) || !_action.CanInteract(user, host) ||
            !_interaction.InRangeAndAccessible(user, host) ||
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


    private void OnDropped(EntityUid uid, LocalPlantSelectorComponent component, DroppedEvent args)
    {
        foreach (var session in _sessions.Values.Where(s => s.Module == uid).ToArray())
            EndSession(session);
    }

    private void OnClosed(EntityUid host, EntityUid actor)
    {
        if (_sessions.TryGetValue(host, out var s) && s.Actor == actor)
            EndSession(s);
    }

    private void EndSession(ScanSession session)
    {
        if (!_sessions.Remove(session.Host))
            return;
        session.Pending = null;
        if (Exists(session.Host))
        {
            _ui.CloseUi(session.Host, Key, session.Actor);
            _ui.SetUiState(session.Host, Key, null);
        }
    }

    private static bool RecipeMatches(IReadOnlyList<RecipeEntry>? a, IReadOnlyList<RecipeEntry>? b)
    {
        if (a == null || b == null)
            return a == b;
        if (a.Count != b.Count)
            return false;
        for (var i = 0; i < a.Count; i++)
        {
            var left = a[i];
            var right = b[i];
            var l = left.Quantity;
            var r = right.Quantity;
            if (left.Id != right.Id || left.Food != right.Food || l.Min != r.Min || l.Max != r.Max ||
                l.PotencyDivisor != r.PotencyDivisor || l.Inherent != r.Inherent || l.SpeciesOnly != r.SpeciesOnly ||
                l.SynthesisReferenceDivisor != r.SynthesisReferenceDivisor ||
                (l.SynthesisTerms == null) != (r.SynthesisTerms == null) ||
                l.SynthesisTerms != null && !l.SynthesisTerms.SequenceEqual(r.SynthesisTerms!))
                return false;
        }
        return true;
    }

    // One immutable, server-owned baseline per issued quote. In-place mutagen,
    // a replaced seed packet, replanted same-species tray and changed payment all invalidate.
    private bool Refresh(ScanSession s, LocalPlantSelectorComponent component, bool force, bool publish)
    {
        if (!TryRead(s.Target, out var sample, out var occupant, out var prior, out var toxin) ||
            Species(sample) is not { } species || !Maps().TryGet(species, out var map))
            return false;
        if (s.Sample != null && s.OccupantRevision != occupant && !force)
            return false;
        try
        {
            var baseline = sample.CaptureGenomeBaseline(true, Freshness(sample)) with { SpeciesId = species };
            var progress = sample.GenomeProgress?.Inherit(map) ?? GenomeLineageProgress.Start(map);
            var genotypeChanged = s.Baseline == null || !ReferenceEquals(sample, s.Sample) ||
                s.Progress == null || !progress.SameSelectionAs(s.Progress) ||
                s.Baseline.Stats != baseline.Stats || !RecipeMatches(s.Baseline.Recipe, baseline.Recipe);
            var viewChanged = genotypeChanged || s.ReserveVersion != component.ReserveVersion ||
                s.PriorHarvests != prior || s.ReadyToxin != toxin;
            if (!force && !viewChanged)
                return true;
            s.Sample = sample;
            s.OccupantRevision = occupant;
            s.Baseline = baseline;
            s.Progress = progress;
            s.ReserveVersion = component.ReserveVersion;
            s.PriorHarvests = prior;
            s.ReadyToxin = toxin;
            s.Pending = null;
            if (genotypeChanged)
                s.Revision = Guid.NewGuid().ToString("N");
            if (publish)
                Publish(s, component);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
        {
            return false;
        }
    }

    private bool Validate(EntityUid host, EntityUid actor, [NotNullWhen(true)] out ScanSession? s,
        [NotNullWhen(true)] out LocalPlantSelectorComponent? module)
    {
        module = null;
        if (!_sessions.TryGetValue(host, out s) || s.Actor != actor)
            return false;
        if (!CanAccess(s) || !_ui.IsUiOpen(host, Key, actor) ||
            !TryComp<LocalPlantSelectorComponent>(s.Module, out module))
        {
            EndSession(s);
            return false;
        }
        Deposit(s.Module, module);
        if (!Refresh(s, module, false, true))
        {
            EndSession(s);
            return false;
        }
        return _sessions.TryGetValue(host, out var current) && ReferenceEquals(current, s);
    }

    private static SelectorStatsWire Wire(GamePlantStats s) => new((double)s.Yield, (double)s.Potency,
        (double)s.Maturation, (double)s.Production, (double)s.Lifespan, (double)s.Endurance,
        (double?)s.WaterConsumption, (double?)s.NutrientConsumption, (double?)s.ToxinsTolerance,
        s.HarvestMode, s.ExistingSeedlessTrait, (double?)s.FreshnessMinutes, (double?)s.SeedsPerHarvest,
        (double?)s.RecoveryMultiplier, (double?)s.TemperatureRangeK);

    private SelectorNodeWire NodeWire(GenomeNode node)
    {
        if (node.PropertyId is { } property && EffectCatalog.ById.TryGetValue(property, out var effect))
            return new(node.Id, (SelectorWireKind)node.Kind, node.Position.Arm, node.Position.Ring,
                node.Position.AngleTenths, node.Position.Radius, node.PropertyId, node.TargetSpeciesId,
                effect.NameLocId, true, effect.DescriptionLocId, true);
        var species = node.TargetSpeciesId is { } target && _prototypes.TryIndex<SeedPrototype>(target, out var proto)
            ? proto.DisplayName : null;
        return new(node.Id, (SelectorWireKind)node.Kind, node.Position.Arm, node.Position.Ring,
            node.Position.AngleTenths, node.Position.Radius, node.PropertyId, node.TargetSpeciesId,
            species ?? node.Id, species != null, string.Empty);
    }

    private void Publish(ScanSession s, LocalPlantSelectorComponent module)
    {
        if (s.Progress is not { } progress || s.Baseline is not { } baseline)
            return;
        GameGenomeForecast forecast;
        try
        {
            forecast = GameGenomeAdapter.ForecastObservedToxins(baseline, progress.Map, progress.Learned, s.PriorHarvests, s.ReadyToxin);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
        {
            EndSession(s);
            return;
        }
        var state = new BotanySelectorState
        {
            SessionId = s.Id, Target = GetNetEntity(s.Target), RoundSeed = progress.Map.RoundSeed,
            SpeciesId = progress.Map.SpeciesId, Revision = s.Revision, StateVersion = ++s.Version,
            NameLocId = baseline.NameLocId, Nodes = progress.Map.Nodes.Select(NodeWire).ToArray(),
            Edges = progress.Map.Edges.Select(e => new SelectorEdgeWire(e.From, e.To)).ToArray(),
            Owned = progress.Owned.Order(StringComparer.Ordinal).ToArray(),
            HarvestModeOverride = progress.HarvestModeOverride,
            Baseline = Wire(baseline.Stats), Current = Wire(progress.Owned.Count > 1 ? forecast.Projected : baseline.Stats),
            Recipe = baseline.Recipe?.Select(SelectorRecipeWire.FromRecipe).ToArray(),
            CurrentFoodTotal = (double?)forecast.ProjectedFoodTotal, CurrentOtherTotal = (double?)forecast.ProjectedOtherTotal,
            CurrentChemistryAllocationUnavailable = forecast.ChemistryAllocationUnavailable,
            PriorHarvests = s.PriorHarvests, ReadyToxinLevel = s.ReadyToxin,
            UniquePrices = progress.Map.Nodes.Where(n => n.Kind == NodeKind.Unique && n.PropertyId != null &&
                UniqueCosts.ContainsKey(n.PropertyId)).SelectMany(n => UniqueCosts[n.PropertyId!]
                    .Select(cost => new SelectorUniquePriceWire(n.Id, cost.Key, cost.Value))).ToArray(),
            PaymentAvailable = true, AvailableMutagen = (Balance(module, Mutagen) / 100).ToString(CultureInfo.InvariantCulture),
            StoredMutagenCents = Balance(module, Mutagen).ToString(CultureInfo.InvariantCulture),
            StoredReagents = BankedReagents.Select(id => new SelectorStoredWire(id,
                Balance(module, id).ToString(CultureInfo.InvariantCulture))).ToArray(),
            CanPurchase = true,
        };
        _ui.SetUiState(s.Host, Key, state);
    }

    private bool Matches(ScanSession s, SelectorPlanMessage msg) =>
        msg.SessionId == s.Id && msg.Target == GetNetEntity(s.Target) && msg.Revision == s.Revision &&
        msg.StateVersion == s.Version && s.Progress is { } p &&
        msg.RoundSeed == p.Map.RoundSeed && msg.SpeciesId == p.Map.SpeciesId;

    private static bool Expected(SelectorPlanMessage msg, PurchaseQuote quote) =>
        msg.ExpectedCost is { Length: > 0 and <= 64 } &&
        BigInteger.TryParse(msg.ExpectedCost, NumberStyles.None, CultureInfo.InvariantCulture, out var expected) &&
        expected == quote.Cost && msg.ExpectedOrderedPath != null &&
        msg.ExpectedOrderedPath.SequenceEqual(quote.Steps.Select(step => step.NodeId), StringComparer.Ordinal);

    private void Reply(ScanSession s, SelectorPlanMessage msg, PurchaseQuote quote, bool accepted,
        bool committed, bool expectedMatches, string? error = null)
    {
        var reply = new SelectorQuoteMessage
        {
            RequestId = msg.RequestId, SessionId = msg.SessionId, Target = msg.Target,
            RoundSeed = msg.RoundSeed, SpeciesId = msg.SpeciesId, Revision = msg.Revision,
            Confirmation = msg.Confirm || msg.ExecuteImmediately, Accepted = accepted, Committed = committed,
            Error = error ?? quote.Error.ToString(), Cost = quote.Cost.ToString(CultureInfo.InvariantCulture),
            Steps = quote.Steps.Select(step => new SelectorStepWire(step.NodeId, step.Cost.ToString(CultureInfo.InvariantCulture))).ToArray(),
            NewOwned = quote.NewOwned.ToArray(), TargetSpeciesId = quote.TargetSpeciesId, ExpectedQuoteMatches = expectedMatches,
        };
        if (quote.Accepted && quote.TargetSpeciesId == null && s.Progress?.StudyOrdinary(quote) is { } projected && s.Baseline != null)
        {
            try
            {
                var forecast = GameGenomeAdapter.ForecastObservedToxins(s.Baseline, projected.Map,
                    projected.Learned, s.PriorHarvests, s.ReadyToxin);
                reply.Projected = Wire(forecast.Projected);
                reply.ProjectedFoodTotal = (double?)forecast.ProjectedFoodTotal;
                reply.ProjectedOtherTotal = (double?)forecast.ProjectedOtherTotal;
                reply.PendingEffects = forecast.PendingGameplayEffects.Select(effect => effect.EffectId).Distinct().ToArray();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException) {}
        }
        _ui.ServerSendUiMessage(s.Host, Key, reply, s.Actor);
    }

    private void OnPlan(EntityUid host, SelectorPlanMessage msg)
    {
        if (!Validate(host, msg.Actor, out var session, out var module) || !Matches(session, msg) ||
            session.Progress is not { } progress || msg.OrderedPlan == null || msg.OrderedPlan.Length > progress.Map.Nodes.Count)
            return;

        if (msg.Confirm)
        {
            var pending = session.Pending;
            session.Pending = null; // One-use, even if the exact confirmation fails.
            if (msg.ExecuteImmediately || pending == null || pending.Request != msg.RequestId ||
                pending.Version != session.Version || msg.PathTarget != pending.PathTarget ||
                !msg.OrderedPlan.SequenceEqual(pending.Plan, StringComparer.Ordinal) || !Expected(msg, pending.Quote))
                return;
            var current = Quote(progress, module, msg);
            var exact = current.Accepted && current.Cost == pending.Quote.Cost &&
                current.Steps.SequenceEqual(pending.Quote.Steps);
            var success = exact && CommitOrdinary(session, module, progress, current);
            Reply(session, msg, current, success, success, exact, success ? null : current.Error == PurchaseError.None ? "QuoteChanged" : current.Error.ToString());
            if (success)
                RefreshAfterCommit(session, module);
            return;
        }

        if (msg.RequestId <= session.LastRequest)
            return;
        session.LastRequest = msg.RequestId;
        session.Pending = null;
        var quote = Quote(progress, module, msg);
        var expected = quote.Accepted && Expected(msg, quote);
        if (msg.ExecuteImmediately)
        {
            // Explicit study intent only, with the exact path and cost the client displayed.
            var success = expected && msg.OrderedPlan.SequenceEqual(msg.ExpectedOrderedPath, StringComparer.Ordinal) &&
                CommitOrdinary(session, module, progress, quote);
            Reply(session, msg, quote, success, success, expected, success ? null : quote.Error == PurchaseError.None ? "QuoteChanged" : quote.Error.ToString());
            if (success)
                RefreshAfterCommit(session, module);
            return;
        }

        var ready = expected && (quote.TargetSpeciesId == null || CanTransition(session, quote.TargetSpeciesId));
        if (ready)
            session.Pending = new PendingPlan(msg.RequestId, session.Version, quote, msg.OrderedPlan.ToArray(), msg.PathTarget);
        Reply(session, msg, quote, ready, false, ready);
    }

    private static PurchaseQuote Quote(GenomeLineageProgress progress, LocalPlantSelectorComponent module, SelectorPlanMessage msg)
    {
        var balance = Balance(module, Mutagen) / 100;
        return msg.PathTarget == null ? progress.Quote(msg.OrderedPlan, balance) :
            GenomePurchase.QuotePath(progress.Map, progress.Owned, msg.OrderedPlan, msg.PathTarget, balance);
    }

    private bool CanTransition(ScanSession s, string destination) =>
        s.Sample is { } old && Species(old) is { } source &&
        _prototypes.HasIndex<SeedPrototype>(source) &&
        _prototypes.TryIndex<SeedPrototype>(destination, out var target) && !target.Immutable &&
        old.MutationPrototypes.Any(id => id.Id == destination) && Maps().TryGet(destination, out _);

    private SeedData? StageTransition(ScanSession s, string destination)
    {
        if (!CanTransition(s, destination) || s.Sample is not { } old || Species(old) is not { } source)
            return null;
        try
        {
            return _variants.EnsureVariant(old.SpeciesChange(
                _prototypes.Index<SeedPrototype>(destination), _prototypes.Index<SeedPrototype>(source)));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }

    private bool CommitOrdinary(ScanSession s, LocalPlantSelectorComponent module,
        GenomeLineageProgress progress, PurchaseQuote quote)
    {
        if (!quote.Accepted || quote.Cost <= 0 || Balance(module, Mutagen) < quote.Cost * 100 || s.Sample is not { } sample)
            return false;
        SeedData? staged;
        if (quote.TargetSpeciesId is { } target)
            staged = StageTransition(s, target);
        else if (progress.StudyOrdinary(quote) is { } learned)
        {
            staged = sample.Clone();
            staged.SpeciesPrototypeId = progress.Map.SpeciesId;
            staged.SetGenomeProgress(learned);
        }
        else
            return false;
        return staged != null && Commit(s, module, staged,
            new Dictionary<string, BigInteger> { [Mutagen] = quote.Cost * 100 }, quote.TargetSpeciesId != null);
    }

    private void StudyUnique(EntityUid host, SelectorUniqueStudyMessage msg)
    {
        if (!Validate(host, msg.Actor, out var s, out var module) || s.Id != msg.Session ||
            s.Version != msg.Version || s.Revision != msg.Revision || s.Progress is not { } progress ||
            s.Sample is not { } sample || s.Baseline is not { } baseline ||
            !progress.Map.NodesById.TryGetValue(msg.Node, out var node) || node.Kind != NodeKind.Unique ||
            node.PropertyId == null || !UniqueCosts.TryGetValue(node.PropertyId, out var costs) ||
            progress.StudyUnique(msg.Node) is not { } learned)
            return;
        foreach (var (id, cost) in costs)
        {
            var missing = cost - Balance(module, id);
            if (missing <= 0)
                continue;
            if (_prototypes.TryIndex<ReagentPrototype>(id, out var reagent))
                _popup.PopupEntity(Loc.GetString("plant-selector-unique-missing",
                    ("name", reagent.LocalizedName), ("amount", ExactAmount(missing))), s.Host, s.Actor);
            return;
        }
        var staged = sample.Clone();
        staged.SpeciesPrototypeId = progress.Map.SpeciesId;
        if (node.PropertyId == "synthesis")
        {
            if (msg.Reagent == null || baseline.Recipe == null ||
                !_prototypes.HasIndex<ReagentPrototype>(msg.Reagent) ||
                !SelectiveSynthesisCurve.TryCreate(baseline.Recipe, msg.Reagent, out var curve) ||
                !staged.TryApplySynthesis(curve))
                return;
        }
        else if (msg.Reagent != null)
            return;
        staged.SetGenomeProgress(learned);
        if (Commit(s, module, staged, costs.ToDictionary(pair => pair.Key, pair => (BigInteger) pair.Value), false))
            RefreshAfterCommit(s, module);
    }

    private bool Commit(ScanSession s, LocalPlantSelectorComponent module, SeedData staged,
        Dictionary<string, BigInteger> costs, bool speciesChanged)
    {
        if (!CanAccess(s) || !TryRead(s.Target, out var current, out var occupant, out _, out _) ||
            !ReferenceEquals(current, s.Sample) || occupant != s.OccupantRevision ||
            s.ReserveVersion != module.ReserveVersion ||
            costs.Any(pair => pair.Value <= 0 || !BankedReagents.Contains(pair.Key) || Balance(module, pair.Key) < pair.Value))
            return false;

        // Compute all balances and the staged genotype before swapping either.
        var next = costs.ToDictionary(pair => pair.Key, pair => Balance(module, pair.Key) - pair.Value);
        if (TryComp<PlantHolderComponent>(s.Target, out var tray))
        {
            foreach (var (id, value) in next)
                module.Reserve[id] = value;
            module.ReserveVersion++;
            if (speciesChanged)
                _holders.ApplySpeciesReplacement(s.Target, tray, staged);
            else
            {
                tray.Seed = staged;
                _holders.CheckLevelSanity(s.Target, tray);
                _holders.UpdateSprite(s.Target, tray);
            }
        }
        else if (TryComp<SeedComponent>(s.Target, out var packet) &&
            _botany.TryReplaceSelectorSeedPacket(s.Target, packet, current, staged, speciesChanged))
        {
            foreach (var (id, value) in next)
                module.Reserve[id] = value;
            module.ReserveVersion++;
        }
        else
            return false;
        s.Pending = null;
        return true;
    }

    private void RefreshAfterCommit(ScanSession s, LocalPlantSelectorComponent module)
    {
        if (s.Mounted)
            _analyzer.RefreshAfterSelectorCommit(s.Host, s.Actor, s.Target);
        if (_sessions.ContainsKey(s.Host) && !Refresh(s, module, true, true))
            EndSession(s);
    }

    public override void Update(float frameTime)
    {
        if (_nextRefresh > _timing.CurTime)
            return;
        _nextRefresh = _timing.CurTime + TimeSpan.FromMilliseconds(250);
        foreach (var session in _sessions.Values.ToArray())
            Validate(session.Host, session.Actor, out _, out _);
    }
}
