using Content.Server.Botany.Components;
using Content.Shared.Botany; // SCM
using Content.Shared._SCM.Botany.Selection.Effects; // SCM
using Content.Shared.Chemistry.Components; // SCM
using Content.Shared.EntityEffects;
using Content.Shared.FixedPoint;
using System.Linq; // SCM

namespace Content.Server.Botany.Systems;

public sealed partial class BotanySystem
{
    public void ProduceGrown(EntityUid uid, ProduceComponent produce, PlantSelectionHarvestContext? selection = null) // SCM
    {
        if (!TryGetSeed(produce, out var seed))
            return;

        foreach (var mutation in seed.Mutations)
        {
            if (mutation.AppliesToProduce)
            {
                var args = new EntityEffectBaseArgs(uid, EntityManager);
                mutation.Effect.Effect(args);
            }
        }

        if (!_solutionContainerSystem.EnsureSolution(uid,
                produce.SolutionName,
                out var solutionContainer,
                FixedPoint2.Zero))
            return;

        solutionContainer.RemoveAllSolution();
        foreach (var (chem, amount) in GetProduceChemistry(seed, selection?.PriorHarvests, selection?.ModerateToxins)) // SCM
        {
            if (amount <= FixedPoint2.Zero || (long) solutionContainer.MaxVolume.Value + amount.Value > int.MaxValue) // SCM
                continue; // SCM
            solutionContainer.MaxVolume += amount;
            solutionContainer.AddReagent(chem, amount);
        }
    }

    // SCM-start
    public static IEnumerable<(string Reagent, FixedPoint2 Amount)> GetProduceChemistry(SeedData seed,
        int? priorHarvests = null, bool? moderateToxins = null)
    {
        var derived = GetLearnedChemistry(seed, priorHarvests, moderateToxins);
        if (derived != null)
        {
            foreach (var amount in derived)
                yield return amount;
            yield break;
        }

        foreach (var (chem, quantity) in seed.Chemicals)
            if (quantity.TryAmount(seed.EffectivePotency, out var amount))
                yield return (chem, amount);
    }

    private static (string Reagent, FixedPoint2 Amount)[]? GetLearnedChemistry(SeedData seed,
        int? priorHarvests, bool? moderateToxins)
    {
        if (seed.GenomeProgress is not { } progress || progress.Owned.Count <= 1)
            return null;
        try
        {
            var forecast = GameGenomeAdapter.Forecast(seed.CaptureGenomeBaseline(), progress.Map, progress.Learned,
                priorHarvests, moderateToxins);
            if (forecast.IgnoredStaleSelection || forecast.ChemistryAllocationUnavailable ||
                forecast.AllocatedReagents == null || (float)forecast.Projected.Potency != seed.EffectivePotency)
                return null;
            return forecast.AllocatedReagents.Select(r => (r.Id, r.Amount)).ToArray();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }

    // SCM-end

    // SCM-start: produce stacks
    /// <summary>
    /// Makes a unit split off a produce stack the same as the stack: same seed, mutations, contents and name.
    /// </summary>
    public void CopyProduce(EntityUid source, EntityUid target)
    {
        if (!TryComp<ProduceComponent>(source, out var sourceProduce))
            return;

        var produce = EnsureComp<ProduceComponent>(target);
        produce.Seed = sourceProduce.Seed;
        produce.SeedId = sourceProduce.SeedId;
        ProduceGrown(target, produce);
        _harvestLimit.CopyGrownMarker(source, target); // SCM

        if (sourceProduce.Seed != null)
            _appearance.SetData(target, ProduceVisuals.Potency, sourceProduce.Seed.EffectivePotency); // SCM

        if (_solutionContainerSystem.TryGetSolution(source, sourceProduce.SolutionName, out _, out var sourceSolution)
            && _solutionContainerSystem.TryGetSolution(target, produce.SolutionName, out var targetSolution, out _))
        {
            _solutionContainerSystem.RemoveAllSolution(targetSolution.Value);
            _solutionContainerSystem.SetCapacity(targetSolution.Value, sourceSolution.MaxVolume);
            _solutionContainerSystem.TryAddSolution(targetSolution.Value, new Solution(sourceSolution));
        }

        var meta = MetaData(source);
        _metaData.SetEntityName(target, meta.EntityName);
        _metaData.SetEntityDescription(target, meta.EntityDescription);
    }
    // SCM-end
}
