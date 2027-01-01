using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Server.Ghost.Roles.Components;
using NPCImprintingOnSpawnBehaviourComponent = Content.Server.NPC.Components.NPCImprintingOnSpawnBehaviourComponent;
using Content.Shared.Item;
using Content.Shared.Mobs.Components;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._SCM.Botany;

[RegisterComponent]
public sealed partial class SCMGrownHarvestProductComponent : Component
{
}

/// <summary>Legacy saved grid marker. New crops do not assign an origin quota.</summary>
[RegisterComponent]
public sealed partial class SCMGrownTomatoOriginComponent : Component
{
    [DataField] public Guid Identity;
}

[RegisterComponent]
public sealed partial class SCMGrownKillerTomatoComponent : Component
{
    // Retained for old saves; new crops no longer track an origin quota.
    [DataField] public Guid Origin;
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

/// <summary>Roll and commit real crop batches, and record their provenance for food and rare harvests.</summary>
public sealed partial class SCMHarvestLimitSystem : EntitySystem
{
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private NpcFactionSystem _factions = default!;
    [Dependency] private SCMRareHarvestSystem _rare = default!;

    private const int KillerTomatoHarvestMaximum = 12;
    private static readonly EntProtoId KillerTomato = "MobTomatoKiller";

    /// <summary>Roll only once; issue every remaining product in order. Never reroll a previously formed crop.</summary>
    public SCMHarvestPlan? PrepareBatch(PlantHolderComponent holder, SeedData seed, int requested,
        PlantSelectionHarvestContext context)
    {
        var batch = holder.PendingHarvestBatch;
        if (batch == null)
        {
            if (requested <= 0 || requested > 10_000 || seed.ProductPrototypes.Count == 0)
                return null;
            // Bound only newly rolled killer-tomato crops, after yield and ripeness bonuses.
            if (seed.SpeciesId == "killerTomato")
                requested = Math.Min(requested, KillerTomatoHarvestMaximum);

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
        var admitted = new List<(int, EntProtoId)>(batch.Products.Count);
        for (var i = 0; i < batch.Products.Count; i++)
            admitted.Add((i, batch.Products[i]));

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

    public void RecordGrown(EntityUid product, SeedData seed, EntityUid? collector = null)
    {
        if (MetaData(product).EntityPrototype?.ID == KillerTomato.Id &&
            HasComp<MobStateComponent>(product))
        {
            // Mark each real grown NPC only once, independently of grid or corpse location.
            if (HasComp<SCMGrownKillerTomatoComponent>(product))
                return;
            EnsureComp<SCMGrownKillerTomatoComponent>(product);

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
