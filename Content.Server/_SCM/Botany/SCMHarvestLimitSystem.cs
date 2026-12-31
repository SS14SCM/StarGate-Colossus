using Content.Server.Botany;
using System.Linq;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Server.Ghost.Roles.Components;
using NPCImprintingOnSpawnBehaviourComponent = Content.Server.NPC.Components.NPCImprintingOnSpawnBehaviourComponent;
using Content.Shared.Item;
using Content.Shared.GameTicking;
using Content.Shared.Mobs.Components;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._SCM.Botany;

[CVarDefs]
public sealed class SCMHarvestCVars
{
    public static readonly CVarDef<int> LooseLimit = CVarDef.Create("botany.loose_produce_limit", 200, CVar.SERVERONLY);
    public static readonly CVarDef<int> TomatoLimit = CVarDef.Create("botany.grown_killer_tomato_limit", 80, CVar.SERVERONLY);
}

[RegisterComponent]
public sealed partial class SCMGrownHarvestProductComponent : Component
{
    internal EntityUid? CountedGrid;
}

[RegisterComponent]
public sealed partial class SCMGrownTomatoOriginComponent : Component
{
    [DataField] public Guid Identity;
}

[RegisterComponent]
public sealed partial class SCMGrownKillerTomatoComponent : Component
{
    [DataField] public Guid Origin;
    internal bool Counted;
}

/// <summary>Frozen crop, owned only by the living tray specimen. Each actual spawn removes one rolled entry.</summary>
[DataDefinition]
public sealed partial class SCMHarvestBatch
{
    [DataField] public SeedData? Snapshot;
    [DataField] public List<EntProtoId> Products = new();
    [DataField] public int PriorHarvests;
    [DataField] public bool? ModerateToxins;
    [DataField] public int RipeCycles;
    [DataField] public HarvestType Repeat;
    [DataField] public bool CountsTowardCurrentPlant = true;
}

public sealed class SCMHarvestPlan
{
    internal SCMHarvestPlan(SCMHarvestBatch batch, List<(int Index, EntProtoId Product)> admitted)
    {
        Batch = batch;
        Admitted = admitted;
    }

    public SCMHarvestBatch Batch { get; }
    public IReadOnlyList<(int Index, EntProtoId Product)> Admitted { get; }
    internal int Committed;
    public bool Completed => Batch.Products.Count == 0;
}

/// <summary>Exact independent budgets for actual loose products and origin-bound killer tomatoes.</summary>
public sealed partial class SCMHarvestLimitSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IPrototypeManager _protos = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private NpcFactionSystem _factions = default!;
    [Dependency] private SCMRareHarvestSystem _rare = default!;

    private static readonly EntProtoId KillerTomato = "MobTomatoKiller";
    private readonly Dictionary<EntityUid, int> _loose = new();
    private readonly Dictionary<Guid, int> _tomatoes = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SCMGrownHarvestProductComponent, ComponentStartup>(Refresh);
        SubscribeLocalEvent<SCMGrownHarvestProductComponent, EntParentChangedMessage>(Refresh);
        SubscribeLocalEvent<SCMGrownHarvestProductComponent, AnchorStateChangedEvent>(Refresh);
        SubscribeLocalEvent<SCMGrownHarvestProductComponent, EntGotInsertedIntoContainerMessage>(Refresh);
        SubscribeLocalEvent<SCMGrownHarvestProductComponent, EntGotRemovedFromContainerMessage>(Refresh);
        SubscribeLocalEvent<SCMGrownHarvestProductComponent, ComponentShutdown>(OnLooseShutdown);
        SubscribeLocalEvent<SCMGrownKillerTomatoComponent, ComponentStartup>(OnTomatoStartup);
        SubscribeLocalEvent<SCMGrownKillerTomatoComponent, ComponentShutdown>(OnTomatoShutdown);
        SubscribeLocalEvent<SCMGrownTomatoOriginComponent, GridSplitEvent>(OnOriginSplit);
        SubscribeLocalEvent<GridRemovalEvent>(args => _loose.Remove(args.EntityUid));
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            _loose.Clear();
            _tomatoes.Clear();
        });
    }

    private EntityUid? Region(EntityUid entity) =>
        HasComp<MapGridComponent>(entity) || HasComp<MapComponent>(entity)
            ? entity : Transform(entity).GridUid ?? Transform(entity).MapUid;

    public int LooseOnGrid(EntityUid region) => _loose.GetValueOrDefault(region);
    public int OutstandingTomatoes(EntityUid region) =>
        TryComp<SCMGrownTomatoOriginComponent>(region, out var identity)
            ? _tomatoes.GetValueOrDefault(identity.Identity) : 0;

    private static void Decrement<TKey>(Dictionary<TKey, int> counts, TKey key) where TKey : notnull
    {
        var count = counts.GetValueOrDefault(key);
        if (count <= 1)
            counts.Remove(key);
        else
            counts[key] = count - 1;
    }

    private void Refresh<T>(Entity<SCMGrownHarvestProductComponent> ent, ref T args)
    {
        var transform = Transform(ent);
        EntityUid? grid = !transform.Anchored && HasComp<MapGridComponent>(transform.ParentUid) &&
            (MetaData(ent).Flags & MetaDataFlags.InContainer) == 0 ? transform.ParentUid : null;
        if (grid == ent.Comp.CountedGrid)
            return;
        Uncount(ent.Comp);
        if (grid is not { } current)
            return;
        _loose[current] = _loose.GetValueOrDefault(current) + 1;
        ent.Comp.CountedGrid = current;
    }

    private void Uncount(SCMGrownHarvestProductComponent marker)
    {
        if (marker.CountedGrid is { } grid)
            Decrement(_loose, grid);
        marker.CountedGrid = null;
    }

    private void OnLooseShutdown(Entity<SCMGrownHarvestProductComponent> ent, ref ComponentShutdown args) =>
        Uncount(ent.Comp);

    private void OnTomatoStartup(Entity<SCMGrownKillerTomatoComponent> ent, ref ComponentStartup args) =>
        CountTomato(ent.Comp);

    private void CountTomato(SCMGrownKillerTomatoComponent marker)
    {
        if (marker.Counted || marker.Origin == Guid.Empty)
            return;
        marker.Counted = true;
        _tomatoes[marker.Origin] = _tomatoes.GetValueOrDefault(marker.Origin) + 1;
    }

    private void OnTomatoShutdown(Entity<SCMGrownKillerTomatoComponent> ent, ref ComponentShutdown args)
    {
        if (!ent.Comp.Counted)
            return;
        ent.Comp.Counted = false;
        Decrement(_tomatoes, ent.Comp.Origin);
    }

    private void OnOriginSplit(Entity<SCMGrownTomatoOriginComponent> ent, ref GridSplitEvent args)
    {
        if (ent.Comp.Identity == Guid.Empty)
            return;
        foreach (var grid in args.NewGrids)
            EnsureComp<SCMGrownTomatoOriginComponent>(grid).Identity = ent.Comp.Identity;
    }

    private bool OccupiesSlot(EntProtoId product)
    {
        var proto = _protos.Index(product);
        return proto.HasComp<ItemComponent>(EntityManager.ComponentFactory) &&
               !proto.HasComp<SeedComponent>(EntityManager.ComponentFactory) &&
               !proto.HasComp<MobStateComponent>(EntityManager.ComponentFactory);
    }

    /// <summary>Roll only once; independently admit each product family in order. Never reroll a blocked crop.</summary>
    public SCMHarvestPlan? PrepareBatch(EntityUid origin, PlantHolderComponent holder, SeedData seed, int requested,
        PlantSelectionHarvestContext context)
    {
        var region = Region(origin);
        if (region is not { } current)
            return null;
        var batch = holder.PendingHarvestBatch;
        if (batch == null)
        {
            if (requested <= 0 || requested > 10_000 || seed.ProductPrototypes.Count == 0)
                return null;
            batch = new()
            {
                Snapshot = seed.Immutable ? seed : seed.Clone(),
                PriorHarvests = context.PriorHarvests,
                ModerateToxins = context.ModerateToxins,
                RipeCycles = context.RipeCycles,
                Repeat = seed.EffectiveHarvestRepeat,
                CountsTowardCurrentPlant = true,
            };
            for (var i = 0; i < requested; i++)
                batch.Products.Add(_random.Pick(seed.ProductPrototypes));
            holder.PendingHarvestBatch = batch;
        }

        if (batch.Snapshot == null)
            return null;
        var looseSlots = HasComp<MapGridComponent>(current)
            ? Math.Max(0, _config.GetCVar(SCMHarvestCVars.LooseLimit) - LooseOnGrid(current))
            : int.MaxValue;
        var tomatoSlots = Math.Max(0, _config.GetCVar(SCMHarvestCVars.TomatoLimit) - OutstandingTomatoes(current));
        var admitted = new List<(int, EntProtoId)>();
        for (var i = 0; i < batch.Products.Count; i++)
        {
            var id = batch.Products[i];
            if (id == KillerTomato)
            {
                if (tomatoSlots == 0)
                    continue;
                tomatoSlots--;
            }
            else if (OccupiesSlot(id))
            {
                if (looseSlots == 0)
                    continue;
                looseSlots--;
            }
            admitted.Add((i, id));
        }

        return new SCMHarvestPlan(batch, admitted);
    }

    /// <summary>Only a successful actual spawn consumes its pending product. Call in admitted order.</summary>
    public void CommitProduct(PlantHolderComponent holder, SCMHarvestPlan plan, int admittedIndex)
    {
        if (holder.PendingHarvestBatch != plan.Batch || admittedIndex != plan.Committed ||
            admittedIndex < 0 || admittedIndex >= plan.Admitted.Count)
            return;
        var (originalIndex, product) = plan.Admitted[admittedIndex];
        var shifted = originalIndex - plan.Committed;
        if (shifted < 0 || shifted >= plan.Batch.Products.Count || plan.Batch.Products[shifted] != product)
            return;
        plan.Batch.Products.RemoveAt(shifted);
        plan.Committed++;
        if (plan.Completed)
            holder.PendingHarvestBatch = null;
    }

    public void RecordGrown(EntityUid product, EntityUid origin, SeedData seed, EntityUid? collector = null)
    {
        if (MetaData(product).EntityPrototype?.ID == KillerTomato.Id &&
            HasComp<MobStateComponent>(product) && Region(origin) is { } actualOrigin)
        {
            // The first actual origin owns this mob for its entire life and corpse.
            if (TryComp<SCMGrownKillerTomatoComponent>(product, out var saved) && saved.Origin != Guid.Empty)
                return;
            var identity = EnsureComp<SCMGrownTomatoOriginComponent>(actualOrigin);
            if (identity.Identity == Guid.Empty)
                identity.Identity = Guid.NewGuid();
            var marker = EnsureComp<SCMGrownKillerTomatoComponent>(product);
            marker.Origin = identity.Identity;
            CountTomato(marker);

            // Cultivated tomatoes have no ghost role and do not attack their actual harvester.
            // Non-cultivated local NPCs keep their existing behavior.
            RemComp<GhostRoleComponent>(product);
            RemComp<GhostTakeoverAvailableComponent>(product);
            RemComp<NPCImprintingOnSpawnBehaviourComponent>(product);
            RemComp<FactionExceptionComponent>(product);
            if (collector is { } friend && !TerminatingOrDeleted(friend))
                _factions.IgnoreEntity(product, friend);
            _rare.ReserveFangsap(product, seed);
            return;
        }

        if (HasComp<ItemComponent>(product) && !HasComp<SeedComponent>(product) &&
            !HasComp<MobStateComponent>(product))
            EnsureComp<SCMGrownHarvestProductComponent>(product);
    }

    public void CopyGrownMarker(EntityUid source, EntityUid target)
    {
        if (HasComp<SCMGrownHarvestProductComponent>(source))
            EnsureComp<SCMGrownHarvestProductComponent>(target);
    }
}
