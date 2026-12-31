using Content.Server.Botany.Components;
using Content.Shared._SCM.Botany; // SCM
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Server.Botany.Systems;

public sealed partial class BotanySystem
{
    [Dependency] private BotanySpeciesVariantSystem _variants = default!;

    // A real harvest or seed extraction already knows its lineage before spawning the item.
    // Avoid rolling a transient unrelated direct-spawn recipe during its MapInit.
    private bool _materializingKnownLineage;

    private EntityUid SpawnWithKnownLineage(EntProtoId id, EntityCoordinates coordinates)
    {
        var previous = _materializingKnownLineage;
        _materializingKnownLineage = true;
        try
        {
            return SpawnAtPosition(id, coordinates);
        }
        finally
        {
            _materializingKnownLineage = previous;
        }
    }

    public SeedData NormalizeMaterializedLineage(SeedData seed)
    {
        if (seed.SynthesisLocked && seed.GenomeProgress == null && !seed.Immutable)
        {
            seed = seed.Clone();
            ClearGenome(seed);
        }
        return _variants.EnsureVariant(seed);
    }

    private void OnVariantSeedInit(EntityUid uid, SeedComponent comp, MapInitEvent args)
    {
        if (_materializingKnownLineage || !TryGetSeed(comp, out var seed))
            return;

        var initialized = NormalizeMaterializedLineage(seed);
        // SCM-start
        // Explicit saved lineage may already differ from the original packet entity.
        if (comp.Seed != null && MetaData(uid).EntityPrototype?.ID != initialized.PacketPrototype.Id)
            _appearance.SetData(uid, SeedSpeciesVisuals.PacketPrototype, initialized.PacketPrototype.Id);
        // SCM-end
        if (!ReferenceEquals(seed, initialized))
            comp.Seed = initialized;
    }

    private void OnVariantProduceInit(EntityUid uid, ProduceComponent comp, MapInitEvent args)
    {
        if (_materializingKnownLineage || !TryGetSeed(comp, out var seed))
            return;

        var directSpawn = comp.Seed == null;
        var initialized = NormalizeMaterializedLineage(seed);
        if (ReferenceEquals(seed, initialized))
            return;

        comp.Seed = initialized;
        // Only a new prototype-spawned variant is initialized with its chosen recipe.
        // Never refill a serialized/partially used harvested product while correcting its lineage.
        if (directSpawn)
            ProduceGrown(uid, comp);
    }
}
