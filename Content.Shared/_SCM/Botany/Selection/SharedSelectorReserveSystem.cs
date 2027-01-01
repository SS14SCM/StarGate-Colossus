using System.Collections.Immutable;
using System.Linq;
using Content.Shared.Chemistry.EntitySystems;
using Robust.Shared.GameStates;

namespace Content.Shared._SCM.Botany.Selection;

[RegisterComponent, NetworkedComponent]
public sealed partial class SelectorReserveComponent : Component;

public sealed partial class SharedSelectorReserveSystem : EntitySystem
{
    public static ImmutableArray<string> Reagents { get; } =
        ImmutableArray.CreateRange(new string[] { "UnstableMutagen", "SCMAurelin", "SCMFangsap", "SCMBumanin" });

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SelectorReserveComponent, SolutionTransferAttemptEvent>(OnTransfer);
    }

    private void OnTransfer(Entity<SelectorReserveComponent> ent, ref SolutionTransferAttemptEvent args)
    {
        if (args.To != ent.Owner || args.SourceSolution is not { } solution)
            return;

        if (solution.Contents.Any(c => !Reagents.Contains(c.Reagent.Prototype.Id) || c.Reagent.Data is { Count: > 0 }))
            args.Cancel(Loc.GetString("scm-local-selector-refused"));
    }
}
