using Content.Server.Botany.Components;
using Content.Server.Crayon;
using Content.Shared._SCM.Botany;
using Content.Shared.Chemistry.Components;
using Content.Shared.FixedPoint;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Paper;
using Content.Shared.Sound.Components;
using Content.Shared.Stacks;

namespace Content.Server.Botany.Systems;

public sealed partial class PlantHolderSystem
{
    [Dependency] private SharedHandsSystem _experimentHands = default!;
    [Dependency] private SharedInteractionSystem _experimentInteraction = default!;
    [Dependency] private SharedStackSystem _experimentStacks = default!;
    [Dependency] private CrayonSystem _experimentCrayons = default!;

    // Handle a deliberate click on this living tray only; never listen to ambient sounds,
    // impacts or hydration reactions. All costs are checked before the species transition.
    private bool TryItemExperiment(EntityUid tray, PlantHolderComponent holder, InteractUsingEvent args)
    {
        if (args.Target != tray || Paused(tray) || TerminatingOrDeleted(tray) ||
            EntityManager.IsQueuedForDeletion(tray) || holder.Seed is not { Immutable: false } seed ||
            holder.Dead || holder.Health <= 0f)
            return false;

        foreach (var rule in Experiments(holder))
        {
            if (rule.Kind != PlantExperimentKind.Item ||
                !seed.MutationPrototypes.Contains(rule.Target) ||
                !_prototype.TryIndex(rule.Target, out var destination) || destination.Immutable)
                continue;

            TryComp<StackComponent>(args.Used, out var stack);
            if (rule.Item is { } item && MetaData(args.Used).EntityPrototype?.ID != item.Id ||
                rule.ItemStack is { } stackType && stack?.StackTypeId != stackType ||
                rule.Item == null && rule.ItemStack == null)
                continue;

            if (!_experimentHands.IsHolding(args.User, args.Used) ||
                !_experimentInteraction.InRangeUnobstructed(args.User, tray))
                return false;

            // Even a refused use of the correct experimental item must not fall through
            // to ordinary crayon drawing, a different tool action or a second debit.
            CrayonComponent? crayon = null;
            EmitSoundOnUseComponent? horn = null;
            var valid = rule.ItemUse switch
            {
                PlantExperimentItemUse.DryCube => HasComp<RehydratableComponent>(args.Used) &&
                    _solutionContainerSystem.GetTotalPrototypeQuantity(args.Used, "Water") == FixedPoint2.Zero,
                PlantExperimentItemUse.BlankPaper => TryComp<PaperComponent>(args.Used, out var paper) &&
                    string.IsNullOrEmpty(paper.Content) && paper.StampedBy.Count == 0 &&
                    paper.StampState == null && !paper.EditingDisabled,
                PlantExperimentItemUse.Horn => TryComp(args.Used, out horn) && horn.Sound != null,
                PlantExperimentItemUse.CrayonCharge => TryComp(args.Used, out crayon) &&
                    crayon.Charges > 0 && crayon.Charges != int.MaxValue,
                PlantExperimentItemUse.Stack => stack is { Count: > 0, Unlimited: false },
                _ => false,
            };
            if (!valid)
                return true;

            if (!TryChangeSpecies(tray, rule.Target, holder))
                return true;

            switch (rule.ItemUse)
            {
                case PlantExperimentItemUse.DryCube:
                case PlantExperimentItemUse.BlankPaper:
                    QueueDel(args.Used);
                    break;
                case PlantExperimentItemUse.Horn:
                    _audio.PlayPvs(horn!.Sound, tray);
                    break;
                case PlantExperimentItemUse.CrayonCharge:
                    _experimentCrayons.TryUseCharge(args.Used, args.User, crayon);
                    break;
                case PlantExperimentItemUse.Stack:
                    _experimentStacks.Use(args.Used, 1, stack);
                    break;
            }
            return true;
        }

        return false;
    }
}
