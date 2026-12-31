using Content.Server.Botany.Components;
using Content.Server._SCM.Botany; // SCM
using Content.Shared._SCM.Botany; // SCM
using Content.Shared._SCM.Botany.Selection.Effects; // SCM
using Content.Server.Kitchen.Components;
using Content.Shared.Kitchen.Components;
using Content.Server.Popups;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Botany;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Popups;
using Content.Shared.Random;
using Content.Shared.Random.Helpers;
using Robust.Server.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Content.Server._NF.Contraband.Systems; // Frontier

namespace Content.Server.Botany.Systems;

// SCM: these values belong to one physical harvest batch, never to the inherited seed.
public readonly record struct PlantSelectionHarvestContext(int PriorHarvests, bool? ModerateToxins, int RipeCycles,
    EntityUid Origin = default, EntityUid? Collector = null);

public sealed partial class BotanySystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private IRobustRandom _robustRandom = default!;
    [Dependency] private AppearanceSystem _appearance = default!;
    [Dependency] private PopupSystem _popupSystem = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedSolutionContainerSystem _solutionContainerSystem = default!;
    [Dependency] private MetaDataSystem _metaData = default!;
    [Dependency] private RandomHelperSystem _randomHelper = default!;
    [Dependency] private SCMFoodFreshnessSystem _freshness = default!; // SCM
    [Dependency] private SCMHarvestLimitSystem _harvestLimit = default!; // SCM
    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<SeedComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<SeedComponent, MapInitEvent>(OnVariantSeedInit); // SCM
        SubscribeLocalEvent<ProduceComponent, MapInitEvent>(OnVariantProduceInit); // SCM
    }

    public bool TryGetSeed(SeedComponent comp, [NotNullWhen(true)] out SeedData? seed)
    {
        if (comp.Seed != null)
        {
            seed = comp.Seed;
            return true;
        }

        if (comp.SeedId != null
            && _prototypeManager.TryIndex(comp.SeedId, out SeedPrototype? protoSeed))
        {
            seed = protoSeed;
            return true;
        }

        seed = null;
        return false;
    }

    public bool TryGetSeed(ProduceComponent comp, [NotNullWhen(true)] out SeedData? seed)
    {
        if (comp.Seed != null)
        {
            seed = comp.Seed;
            return true;
        }

        if (comp.SeedId != null
            && _prototypeManager.TryIndex(comp.SeedId, out SeedPrototype? protoSeed))
        {
            seed = protoSeed;
            return true;
        }

        seed = null;
        return false;
    }

    private void OnExamined(EntityUid uid, SeedComponent component, ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        if (!TryGetSeed(component, out var seed))
            return;

        using (args.PushGroup(nameof(SeedComponent), 1))
        {
            var name = Loc.GetString(seed.DisplayName);
            args.PushMarkup(Loc.GetString($"seed-component-description", ("seedName", name)));
            args.PushMarkup(Loc.GetString($"seed-component-plant-yield-text", ("seedYield", seed.EffectiveYield))); // SCM
            args.PushMarkup(Loc.GetString($"seed-component-plant-potency-text", ("seedPotency", seed.EffectivePotency))); // SCM
        }
    }

    // SCM-start
    public void ClearRoundSelection()
    {
        foreach (var holder in EntityQuery<PlantHolderComponent>(true))
        {
            holder.SelectionDormant = false;
            holder.SelectionWakeAge = null;
            holder.SelectionHarvests = holder.SelectionReadyCycles = holder.SelectionDeferredHalfTicks = 0;
            holder.SelectionReadyObserved = false;
            holder.PendingHarvestBatch = null;
            holder.PlantingCollector = null;
            if (holder.Seed is { } seed)
                ClearGenome(seed);
        }
        foreach (var packet in EntityQuery<SeedComponent>(true))
            if (packet.Seed is { } seed)
                ClearGenome(seed);
        foreach (var produce in EntityQuery<ProduceComponent>(true))
            if (produce.Seed is { } seed)
                ClearGenome(seed);
        foreach (var swab in EntityQuery<BotanySwabComponent>(true))
            if (swab.SeedData is { } seed)
                ClearGenome(seed);
    }
    private void ClearGenome(SeedData seed)
    {
        if (seed.GenomeProgress == null && !seed.SynthesisLocked)
            return;
        SeedPrototype? template = null;
        if (seed.SpeciesId is { } id)
            _prototypeManager.TryIndex<SeedPrototype>(id, out template);
        seed.ClearGenomeProgress(template);
    }

    public bool TryReplaceSelectorSeedPacket(EntityUid uid, SeedComponent packet, SeedData expected,
        SeedData staged, bool speciesChanged)
    {
        if (TerminatingOrDeleted(uid) || !TryGetSeed(packet, out var current) ||
            !ReferenceEquals(current, expected))
            return false;
        MarkSeedShared(staged);
        packet.Seed = staged;
        if (speciesChanged)
        {
            packet.SeedId = staged.SpeciesId is { } id ? new ProtoId<SeedPrototype>(id) : (ProtoId<SeedPrototype>?) null;
            packet.HealthOverride = null;
            _appearance.SetData(uid, SeedSpeciesVisuals.PacketPrototype, staged.PacketPrototype.Id);
            _metaData.SetEntityName(uid, Loc.GetString(staged.PacketName,
                ("seedName", Loc.GetString(staged.Name)), ("seedNoun", Loc.GetString(staged.Noun))));
            if (_prototypeManager.TryIndex(staged.PacketPrototype, out var prototype))
                _metaData.SetEntityDescription(uid, prototype.Description);
        }
        return true;
    }
    // SCM-end

    // SCM-start
    // A packet or pollen sample can outlive the source plant. Mark all issued snapshots as shared
    // so the normal EnsureUniqueSeed path clones the next time a living plant is changed.
    public static void MarkSeedShared(SeedData? seed)
    {
        if (seed != null)
            seed.Unique = false;
    }
    // SCM-end

    #region SeedPrototype prototype stuff

    /// <summary>
    /// Spawns a new seed packet on the floor at a position, then tries to put it in the user's hands if possible.
    /// </summary>
    public EntityUid SpawnSeedPacket(SeedData proto, EntityCoordinates coords, EntityUid user, float? healthOverride = null)
    {
        proto = _variants.EnsureVariant(proto); // SCM: actual lineage materialization.
        var seed = SpawnWithKnownLineage(proto.PacketPrototype, coords); // Frontier: Spawn<SpawnAtPosition
        var seedComp = EnsureComp<SeedComponent>(seed);
        MarkSeedShared(proto); // SCM
        seedComp.Seed = proto;
        seedComp.HealthOverride = healthOverride;

        var name = Loc.GetString(proto.Name);
        var noun = Loc.GetString(proto.Noun);
        var val = Loc.GetString(proto.PacketName, ("seedName", name), ("seedNoun", noun)); // Frontier: "botany-seed-packet-name"<proto.PacketName
        _metaData.SetEntityName(seed, val);

        // try to automatically place in user's other hand
        _hands.TryPickupAnyHand(user, seed);
        return seed;
    }

    public IEnumerable<EntityUid> AutoHarvest(SeedData proto, EntityCoordinates position, int yieldMod = 1, PlantSelectionHarvestContext? selection = null) // SCM
    {
        if (position.IsValid(EntityManager) &&
            (proto.ProductPrototypes.Count > 0 || HasPendingHarvest(selection))) // SCM
            return GenerateProduct(proto, position, yieldMod, selection); // SCM

        return Enumerable.Empty<EntityUid>();
    }

    public IEnumerable<EntityUid> Harvest(SeedData proto, EntityUid user, int yieldMod = 1, PlantSelectionHarvestContext? selection = null) // SCM
    {
        if (!HasPendingHarvest(selection) && (proto.ProductPrototypes.Count == 0 || proto.EffectiveYield <= 0)) // SCM
        {
            _popupSystem.PopupCursor(Loc.GetString("botany-harvest-fail-message"), user, PopupType.Medium);
            return Enumerable.Empty<EntityUid>();
        }

        var name = Loc.GetString(proto.DisplayName);
        // SCM-start
        var position = Transform(user).Coordinates;
        if (selection is { Origin.Valid: true } batch &&
            Transform(batch.Origin).GridUid != Transform(user).GridUid)
            position = Transform(batch.Origin).Coordinates;
        var products = GenerateProduct(proto, position, yieldMod, selection).ToArray();
        if (selection is { Origin.Valid: true } context && TryComp<PlantHolderComponent>(context.Origin, out var holder) &&
            holder.PendingHarvestBatch is { } pending)
            _popupSystem.PopupCursor(Loc.GetString("scm-harvest-pending",
                ("issued", products.Length), ("remaining", pending.Products.Count)), user, PopupType.Medium);
        else if (products.Length > 0)
            _popupSystem.PopupCursor(Loc.GetString("botany-harvest-success-message", ("name", name)), user, PopupType.Medium);
        return products;
        // SCM-end
    }

    // SCM-start
    private bool HasPendingHarvest(PlantSelectionHarvestContext? selection) =>
        selection is { Origin.Valid: true } context &&
        TryComp<PlantHolderComponent>(context.Origin, out var holder) && holder.PendingHarvestBatch != null;

    public IEnumerable<EntityUid> GenerateProduct(SeedData proto, EntityCoordinates position, int yieldMod = 1,
        PlantSelectionHarvestContext? selection = null)
    {
        proto = _variants.EnsureVariant(proto);
        var totalYield = 0;
        var effectiveYield = proto.EffectiveYield;
        var pending = HasPendingHarvest(selection);
        if (!pending)
        {
            if (proto.GenomeProgress is { Owned.Count: > 1 } && effectiveYield <= 0)
                return Array.Empty<EntityUid>();
            if (effectiveYield > -1)
            {
                var count = (long) effectiveYield * (yieldMod < 0 ? 1 : yieldMod);
                if (count > int.MaxValue)
                    return Array.Empty<EntityUid>();
                totalYield = (int) Math.Max(1L, count);
            }
            if (selection is { } batch)
                totalYield = SelectorRipenessRules.NewBatchAmount(totalYield, batch.RipeCycles, proto.SelectedRipeness);
            if (totalYield <= 0 || proto.ProductPrototypes.Count == 0)
                return Array.Empty<EntityUid>();
        }

        // Real tray batches freeze the rolled products, chemistry, history and harvest mode.
        // When floor/mob capacity is exhausted a later attempt issues the remaining products,
        // never re-rolls them or uses newly purchased/mutated stats.
        SCMHarvestPlan? plan = null;
        PlantHolderComponent? holder = null;
        IReadOnlyList<EntProtoId> choices;
        if (selection is { Origin.Valid: true } context && TryComp(context.Origin, out holder))
        {
            plan = _harvestLimit.PrepareBatch(context.Origin, holder, proto, totalYield, context);
            if (plan?.Batch.Snapshot is not { } frozen)
                return Array.Empty<EntityUid>();
            proto = frozen;
            selection = new PlantSelectionHarvestContext(plan.Batch.PriorHarvests, plan.Batch.ModerateToxins,
                plan.Batch.RipeCycles, context.Origin, context.Collector ?? holder.PlantingCollector);
            choices = plan.Admitted.Select(entry => entry.Product).ToArray();
        }
        else
        {
            var rolled = new EntProtoId[totalYield];
            for (var i = 0; i < totalYield; i++)
                rolled[i] = _robustRandom.Pick(proto.ProductPrototypes);
            choices = rolled;
        }

        var freshness = SelectorFreshnessRules.RawDuration;
        if (proto.GenomeProgress is { } progress &&
            SelectorFreshnessRules.TryEvaluate(progress.Map, progress.Map.RoundSeed, progress.Map.SpeciesId,
                progress.Owned, SelectorFreshnessRules.RawMinutes, out var minutes) &&
            SelectorFreshnessRules.TryDuration(minutes, out var duration))
            freshness = duration;

        var products = new List<EntityUid>();
        if (plan != null || choices.Count > 1 || proto.EffectiveHarvestRepeat != HarvestType.NoRepeat)
            MarkSeedShared(proto);

        for (var i = 0; i < choices.Count; i++)
        {
            var entity = SpawnWithKnownLineage(choices[i], position);
            _randomHelper.RandomOffset(entity, 0.25f);
            // Real harvests cannot use scatter across the ship edge to bypass the origin's loose budget.
            if (selection is { Origin.Valid: true } batch && Transform(batch.Origin).GridUid is { } grid &&
                Transform(entity).GridUid != grid)
                EntityManager.System<TransformSystem>().SetCoordinates(entity, Transform(batch.Origin).Coordinates);
            products.Add(entity);

            var produce = EnsureComp<ProduceComponent>(entity);
            produce.Seed = proto;
            ProduceGrown(entity, produce, selection);
            if (selection.HasValue)
                _freshness.ApplyHarvestFreshness(entity, freshness);
            _appearance.SetData(entity, ProduceVisuals.Potency, proto.EffectivePotency);

            if (proto.Mysterious)
            {
                var metadata = MetaData(entity);
                _metaData.SetEntityName(entity, metadata.EntityName + "?");
                _metaData.SetEntityDescription(entity,
                    metadata.EntityDescription + " " + Loc.GetString("botany-mysterious-description-addon"));
            }

            if (plan != null && holder != null && selection is { } grown)
            {
                _harvestLimit.RecordGrown(entity, grown.Origin, proto, grown.Collector);
                _harvestLimit.CommitProduct(holder, plan, i);
            }
        }

        return products;
    }
    // SCM-end

    public bool CanHarvest(SeedData proto, EntityUid? held = null)
    {
        return !proto.Ligneous || proto.Ligneous && held != null && HasComp<SharpComponent>(held);
    }

    #endregion
}
