using Content.Server.Botany; // SCM
using Content.Server.Botany.Components;
using Content.Shared.Atmos;
using Content.Shared.EntityEffects;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using System.Linq;

namespace Content.Server.EntityEffects.Effects;

/// <summary>
///     changes the gases that a plant or produce create.
/// </summary>
public sealed partial class PlantMutateExudeGasses : EntityEffect
{
    [DataField]
    public float MinValue = 0.01f;

    [DataField]
    public float MaxValue = 0.5f;

    public override void Effect(EntityEffectBaseArgs args)
    {
        var plantholder = args.EntityManager.GetComponent<PlantHolderComponent>(args.TargetEntity);

        if (plantholder.Seed == null)
            return;

        // SCM-start: bounded/reversible Lagoon gas gene mutation.
        var random = IoCManager.Resolve<IRobustRandom>();
        PlantGasMutationRules.Mutate(plantholder.Seed.ExudeGasses, true,
            random.NextFloat(MinValue, MaxValue), random.Prob(0.5f), random.Prob(0.5f), random.Next);
        // SCM-end
    }

    protected override string? ReagentEffectGuidebookText(IPrototypeManager prototype, IEntitySystemManager entSys)
    {
        return "TODO";
    }
}

/// <summary>
///     changes the gases that a plant or produce consumes.
/// </summary>
public sealed partial class PlantMutateConsumeGasses : EntityEffect
{
    [DataField]
    public float MinValue = 0.01f;

    [DataField]
    public float MaxValue = 0.5f;
    public override void Effect(EntityEffectBaseArgs args)
    {
        var plantholder = args.EntityManager.GetComponent<PlantHolderComponent>(args.TargetEntity);

        if (plantholder.Seed == null)
            return;

        // SCM-start: bounded/reversible Lagoon gas gene mutation.
        var random = IoCManager.Resolve<IRobustRandom>();
        PlantGasMutationRules.Mutate(plantholder.Seed.ConsumeGasses, false,
            random.NextFloat(MinValue, MaxValue), random.Prob(0.5f), random.Prob(0.5f), random.Next);
        // SCM-end
    }

    protected override string? ReagentEffectGuidebookText(IPrototypeManager prototype, IEntitySystemManager entSys)
    {
        return "TODO";
    }
}
