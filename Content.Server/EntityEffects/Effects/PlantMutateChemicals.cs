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

        if (plantholder.Seed == null || plantholder.Seed.SynthesisCurve != null) // SCM
            return;

        var random = IoCManager.Resolve<IRobustRandom>();
        var prototypeManager = IoCManager.Resolve<IPrototypeManager>();
        var chemicals = plantholder.Seed.Chemicals;
        // SCM-start: Lagoon RC73 chooses uniformly from unique available IDs; YAML weight does
        // not influence this mutation. Never add a species reagent, even if a custom table lists one.
        var allowed = PlantChemistryMutationRules.GetWasteReagents(prototypeManager);

        if (Mode == PlantChemistryMutationMode.AdjustExisting)
        {
            if (chemicals.Count == 0)
                return;
            var id = random.Pick(chemicals.Keys.ToArray());
            var value = chemicals[id];
            var nativeMinimum = value.MutationBaselineSet ? value.MutationBaselineMin : value.Min;
            var preserveSpeciesMinimum = MutationSystem.IsSpeciesOnlyChemical(id) && nativeMinimum >= 1;
            var preserveWasteMinimum = !value.Inherent && allowed.Contains(id);
            chemicals[id] = PlantChemistryMutationRules.Adjust(value, random.Next(3), random.Prob(0.5f),
                preserveSpeciesMinimum || preserveWasteMinimum);
            return;
        }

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
