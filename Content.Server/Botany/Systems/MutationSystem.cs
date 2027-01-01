using Content.Shared.Atmos;
using Content.Shared.EntityEffects;
using Content.Shared.Random;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using System.Linq;

namespace Content.Server.Botany;

public sealed partial class MutationSystem : EntitySystem
{
    private static readonly ProtoId<RandomPlantMutationListPrototype> RandomPlantMutationsId = "RandomPlantMutations";

    [Dependency] private BotanySpeciesVariantSystem _variants = default!; // SCM
    [Dependency] private IRobustRandom _robustRandom = default!;
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    private RandomPlantMutationListPrototype _randomMutations = default!;

    public override void Initialize()
    {
        _randomMutations = _prototypeManager.Index<RandomPlantMutationListPrototype>(RandomPlantMutationsId);
    }

    /// <summary>
    /// For each random mutation, see if it occurs on this plant this check.
    /// </summary>
    /// <param name="seed"></param>
    /// <param name="severity"></param>
    public void CheckRandomMutations(EntityUid plantHolder, ref SeedData seed, float severity)
    {
        if (seed.Immutable || TryComp<Content.Server.Botany.Components.PlantHolderComponent>(plantHolder, out var holder) && holder.Dead)
            return; // SCM
        foreach (var mutation in _randomMutations.mutations)
        {
            if (Random(Math.Min(mutation.BaseOdds * severity, 1.0f)))
            {
                if (mutation.AppliesToPlant)
                {
                    var args = new EntityEffectBaseArgs(plantHolder, EntityManager);
                    mutation.Effect.Effect(args);
                }
                // Stat adjustments do not persist by being an attached effect, they just change the stat.
                // SCM-start: Lagoon reversible slippery trait, with the original ultra-rare
                // independent deletion roll after a successful ordinary mutation event.
                UpdatePersistedMutation(seed.Mutations, mutation);
                if (!seed.SynthesisLocked && !seed.Immutable &&
                    PlantChemistryMutationRules.RareDeletion(_robustRandom.Next))
                {
                    // Preserve species identity even if the donor would choose that key.
                    var ids = seed.Chemicals.Where(pair => !pair.Value.SpeciesOnly).Select(pair => pair.Key).ToArray();
                    if (ids.Length > 0)
                        seed.Chemicals.Remove(_robustRandom.Pick(ids));
                }
                // SCM-end
            }
        }
    }

    // SCM-start
    public static void UpdatePersistedMutation(List<RandomPlantMutation> mutations, RandomPlantMutation mutation)
    {
        if (!mutation.Persists)
            return;
        if (mutation.Name == "Slippery" && mutations.RemoveAll(m => m.Name == mutation.Name) > 0)
            return;
        if (mutations.All(m => m.Name != mutation.Name))
            mutations.Add(mutation);
    }
    // SCM-end

    /// <summary>
    /// Checks all defined mutations against a seed to see which of them are applied.
    /// </summary>
    public void MutateSeed(EntityUid plantHolder, ref SeedData seed, float severity)
    {
        if (!seed.Unique)
        {
            Log.Error($"Attempted to mutate a shared seed");
            return;
        }

        CheckRandomMutations(plantHolder, ref seed, severity);
    }

    public SeedData Cross(SeedData a, SeedData b)
    {
        SeedData result = b.Clone();

        // SCM-start
        // Swabs collect the whole donor genotype. Only eggfruit can accept pollen chemistry.
        // Leave the recipient's chemical quantities intact when crossing other species.
        if (b.SpeciesId == "eggy" && !a.SynthesisLocked && !b.SynthesisLocked)
            CrossChemicals(ref result.Chemicals, _variants.FilterPollen(result, a.Chemicals));
        // SCM-end

        CrossFloat(ref result.NutrientConsumption, a.NutrientConsumption);
        CrossFloat(ref result.WaterConsumption, a.WaterConsumption);
        CrossFloat(ref result.IdealHeat, a.IdealHeat);
        CrossFloat(ref result.HeatTolerance, a.HeatTolerance);
        CrossFloat(ref result.IdealLight, a.IdealLight);
        CrossFloat(ref result.LightTolerance, a.LightTolerance);
        CrossFloat(ref result.ToxinsTolerance, a.ToxinsTolerance);
        CrossFloat(ref result.LowPressureTolerance, a.LowPressureTolerance);
        CrossFloat(ref result.HighPressureTolerance, a.HighPressureTolerance);
        CrossFloat(ref result.PestTolerance, a.PestTolerance);
        CrossFloat(ref result.WeedTolerance, a.WeedTolerance);

        CrossFloat(ref result.Endurance, a.Endurance);
        CrossInt(ref result.Yield, a.Yield);
        CrossFloat(ref result.Lifespan, a.Lifespan);
        CrossFloat(ref result.Maturation, a.Maturation);
        CrossFloat(ref result.Production, a.Production);
        CrossFloat(ref result.Potency, a.Potency);

        CrossBool(ref result.Seedless, a.Seedless);
        CrossBool(ref result.Ligneous, a.Ligneous);
        CrossBool(ref result.TurnIntoKudzu, a.TurnIntoKudzu);
        CrossBool(ref result.CanScream, a.CanScream);

        CrossGasses(ref result.ExudeGasses, a.ExudeGasses);
        CrossGasses(ref result.ConsumeGasses, a.ConsumeGasses);

        // Frontier: ensure clip/swab/seed safety propagates
        result.PreventClipping |= a.PreventClipping;
        result.PreventSwabbing |= a.PreventSwabbing;
        result.PermanentlySeedless |= a.PermanentlySeedless;
        // End Frontier

        // LINQ Explanation
        // For the list of mutation effects on both plants, use a 50% chance to pick each one.
        // Union all of the chosen mutations into one list, and pick ones with a Distinct (unique) name.
        result.Mutations = result.Mutations.Where(m => Random(0.5f)).Union(a.Mutations.Where(m => Random(0.5f))).DistinctBy(m => m.Name).ToList();

        // Hybrids have a high chance of being seedless. Balances very
        // effective hybrid crossings.
        if (a.Name != result.Name && Random(0.7f))
        {
            result.Seedless = true;
        }

        return result;
    }

    private void CrossChemicals(ref Dictionary<string, SeedChemQuantity> val, Dictionary<string, SeedChemQuantity> other)
    {
        var waste = PlantChemistryMutationRules.GetWasteReagents(_prototypeManager); // SCM
        // Go through chemicals from the pollen in swab
        foreach (var otherChem in other)
        {
            // if both have same chemical, randomly pick potency ratio from the two.
            // SCM-start
            if (val.TryGetValue(otherChem.Key, out var value))
            {
                if (value.SpeciesOnly)
                    continue;
                var inherited = Random(0.5f) ? otherChem.Value.Copy() : value;
                // The amount may come from the pollen, but native/acquired status belongs to the recipient.
                inherited.Inherent = value.Inherent;
                val[otherChem.Key] = waste.Contains(otherChem.Key)
                    ? PlantChemistryMutationRules.KeepAcquiredWastePositive(inherited) : inherited;
            }
            // SCM-end
            // if target plant doesn't have this chemical, has 50% chance to add it.
            else
            {
                if (Random(0.5f))
                {
                    var fixedChem = otherChem.Value.Copy(); // SCM: keep species protection and copy its recipe.
                    fixedChem.Inherent = false;
                    // SCM-start
                    if (waste.Contains(otherChem.Key))
                        fixedChem = PlantChemistryMutationRules.KeepAcquiredWastePositive(fixedChem);
                    // SCM-end
                    val.Add(otherChem.Key, fixedChem);
                }
            }
        }

        // if the target plant has chemical that the pollen in swab does not, 50% chance to remove it.
        foreach (var thisChem in val)
        {
            if (!thisChem.Value.SpeciesOnly && !other.ContainsKey(thisChem.Key)) // SCM
            {
                if (Random(0.5f))
                {
                    if (val.Count > 1)
                    {
                        val.Remove(thisChem.Key);
                    }
                }
            }
        }
    }

    private void CrossGasses(ref Dictionary<Gas, float> val, Dictionary<Gas, float> other)
    {
        // Go through gasses from the pollen in swab
        foreach (var otherGas in other)
        {
            // if both have same gas, randomly pick ammount from the two.
            if (val.ContainsKey(otherGas.Key))
            {
                val[otherGas.Key] = Random(0.5f) ? otherGas.Value : val[otherGas.Key];
            }
            // if target plant doesn't have this gas, has 50% chance to add it.
            else
            {
                if (Random(0.5f))
                {
                    val.Add(otherGas.Key, otherGas.Value);
                }
            }
        }
        // if the target plant has gas that the pollen in swab does not, 50% chance to remove it.
        foreach (var thisGas in val)
        {
            if (!other.ContainsKey(thisGas.Key))
            {
                if (Random(0.5f))
                {
                    val.Remove(thisGas.Key);
                }
            }
        }
    }
    private void CrossFloat(ref float val, float other)
    {
        val = Random(0.5f) ? val : other;
    }

    private void CrossInt(ref int val, int other)
    {
        val = Random(0.5f) ? val : other;
    }

    private void CrossBool(ref bool val, bool other)
    {
        val = Random(0.5f) ? val : other;
    }

    private bool Random(float p)
    {
        return _robustRandom.Prob(p);
    }
}
