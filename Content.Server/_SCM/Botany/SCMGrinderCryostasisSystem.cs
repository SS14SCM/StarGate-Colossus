// SCM
using Content.Shared.Chemistry.EntitySystems;
using Robust.Shared.Containers;

namespace Content.Server._SCM.Botany;

[RegisterComponent]
public sealed partial class SCMGrinderCryostasisComponent : Component { }

public sealed partial class SCMGrinderCryostasisSystem : EntitySystem
{
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SCMGrinderCryostasisComponent, EntInsertedIntoContainerMessage>(OnInsert);
        SubscribeLocalEvent<SCMGrinderCryostasisComponent, EntRemovedFromContainerMessage>(OnRemove);
    }

    private void OnInsert(Entity<SCMGrinderCryostasisComponent> machine, ref EntInsertedIntoContainerMessage ev)
    {
        if (ev.Container.ID == "scmCryostasis")
            SetReactions(machine, false);
    }

    private void OnRemove(Entity<SCMGrinderCryostasisComponent> machine, ref EntRemovedFromContainerMessage ev)
    {
        if (ev.Container.ID == "scmCryostasis")
            SetReactions(machine, true);
    }

    private void SetReactions(EntityUid machine, bool enabled)
    {
        if (!_solutions.TryGetSolution(machine, "output", out var target, out var solution))
            return;

        solution.CanReact = enabled;
        _solutions.UpdateChemicals(target.Value);
    }
}
