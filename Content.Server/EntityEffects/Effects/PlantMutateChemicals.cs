using System.Linq; // SCM
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Shared.EntityEffects;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server.EntityEffects.Effects;

/// <summary>
///     changes the chemicals available in a plant's produce
/// </summary>
public sealed partial class PlantMutateChemicals : EntityEffect
{
    [DataField] public PlantChemistryMutationMode Mode; // SCM

    public override void Effect(EntityEffectBaseArgs args)
    {
        var plantholder = args.EntityManager.GetComponent<PlantHolderComponent>(args.TargetEntity);

        if (plantholder.Seed is not { } seed || seed.Immutable) // SCM
            return;

        // A fertilizer directly metabolized in a tray can run before the ordinary
        // mutation cycle has made the seed unique. Never alter a sibling/pollen/prototype.
        args.EntityManager.System<Content.Server.Botany.Systems.PlantHolderSystem>()
            .EnsureUniqueSeed(args.TargetEntity, plantholder); // SCM
        seed = plantholder.Seed!;

        var random = IoCManager.Resolve<IRobustRandom>();
        var prototypeManager = IoCManager.Resolve<IPrototypeManager>();
        var chemicals = seed.Chemicals;
        // SCM-start: Lagoon RC73 chooses uniformly from unique available IDs; YAML weight does
        // not influence this mutation. Never add a species reagent, even if a custom table lists one.
        var allowed = PlantChemistryMutationRules.GetWasteReagents(prototypeManager);

        if (Mode == PlantChemistryMutationMode.AdjustExisting)
        {
            if (seed.BlocksExistingChemicalMutation || chemicals.Count == 0)
                return;
            var id = random.Pick(chemicals.Keys.ToArray());
            var value = chemicals[id];
            chemicals[id] = PlantChemistryMutationRules.Adjust(value, random.Next(3), random.Prob(0.5f),
                !value.Inherent && allowed.Contains(id));
            return;
        }

        if (Mode == PlantChemistryMutationMode.FoodMin)
        {
            if (plantholder.Dead)
                return;
            var food = chemicals.Where(pair => PlantChemistryMutationRules.IsFood(pair.Key) &&
                pair.Value.Min < pair.Value.Max).Select(pair => pair.Key).ToArray();
            if (food.Length == 0)
                return;
            var id = random.Pick(food);
            chemicals[id] = PlantChemistryMutationRules.ImproveFoodMinimum(chemicals[id]);
            return;
        }

        if (seed.SynthesisLocked)
            return;
        var choices = allowed.Where(id => !chemicals.ContainsKey(id)).ToArray();
        if (choices.Length == 0)
            return;
        var added = random.Pick(choices);
        chemicals.Add(added, PlantChemistryMutationRules.CreateWaste(random.Next(1, 5), random.Next(30, 101)));
        // SCM-end
    }

    protected override string? ReagentEffectGuidebookText(IPrototypeManager prototype, IEntitySystemManager entSys)
    {
        return "TODO";
    }
}
