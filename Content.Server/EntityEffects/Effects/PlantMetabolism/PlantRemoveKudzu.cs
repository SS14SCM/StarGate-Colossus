using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Shared.EntityEffects;
using JetBrains.Annotations;
using Robust.Shared.Prototypes;

namespace Content.Server.EntityEffects.Effects.PlantMetabolism;

[UsedImplicitly]
[DataDefinition]
public sealed partial class PlantRemoveKudzu : EntityEffect
{
    public override void Effect(EntityEffectBaseArgs args)
    {
        if (!args.EntityManager.TryGetComponent(args.TargetEntity, out PlantHolderComponent? holder) ||
            holder.Dead || holder.Seed is not { TurnIntoKudzu: true, Immutable: false })
            return;

        // A cutting, pollen sample or another plant may still share this genotype.
        args.EntityManager.System<PlantHolderSystem>().EnsureUniqueSeed(args.TargetEntity, holder);
        holder.Seed!.TurnIntoKudzu = false;
    }

    protected override string? ReagentEffectGuidebookText(IPrototypeManager prototype, IEntitySystemManager entSys) =>
        Loc.GetString("reagent-effect-guidebook-plant-kudzu-remove");
}
