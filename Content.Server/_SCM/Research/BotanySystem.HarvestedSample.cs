using Content.Server.Botany.Components;
using Content.Server._SCM.Botany;

namespace Content.Server.Botany.Systems;

public sealed partial class BotanySystem
{
    // A directly spawned fruit may have materialized a real random genotype as well as a SeedId.
    // Only the harvest system issues or copies this marker, so neither kind of seed data alone is proof.
    internal bool IsHarvestedSample(EntityUid uid) =>
        HasComp<SCMGrownHarvestProductComponent>(uid) &&
        TryComp<ProduceComponent>(uid, out var produce) && produce.Seed != null;

    internal string? HarvestSpecies(EntityUid uid) =>
        IsHarvestedSample(uid) ? GetSpecimenKind(uid) : null;

    // A stock fruit can notify the user that it is not eligible. The fallback identifies the
    // kind for the interaction only: HasSpecimenChemistry requires explicit grown provenance.
    internal string? GetSpecimenKind(EntityUid uid) => TryComp<ProduceComponent>(uid, out var item)
        ? item.Seed?.SpeciesId ?? item.SeedId?.Id : null;

    internal bool HasSpecimenChemistry(EntityUid uid, string species)
    {
        if (!HasComp<SCMGrownHarvestProductComponent>(uid) ||
            !TryComp<ProduceComponent>(uid, out var item) || item.Seed is not { } seed ||
            seed.SpeciesId != species ||
            !_solutionContainerSystem.TryGetSolution(uid, item.SolutionName, out _, out var solution))
            return false;

        foreach (var (id, amount) in seed.Chemicals)
            if ((amount.SpeciesOnly || species == "blueTomato" && id == "SpaceLube" && amount.Inherent) &&
                solution.GetTotalPrototypeQuantity(id) >= Content.Shared.FixedPoint.FixedPoint2.FromCents(10))
                return true;

        return false;
    }
}
