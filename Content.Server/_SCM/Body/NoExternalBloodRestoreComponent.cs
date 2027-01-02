// SCM-start
using Content.Shared.Chemistry.Reagent;
using Robust.Shared.Prototypes;
// SCM-end

namespace Content.Server._SCM.Body;

// -- Кровь не восполняется извне: пакетами крови, физраствором и другими реагентами с ModifyBloodLevel.
// -- Естественное восстановление крови работает как обычно
[RegisterComponent]
public sealed partial class NoExternalBloodRestoreComponent : Component
{
    // SCM-start
    // Without a filter, block all positive ModifyBloodLevel effects.
    [DataField]
    public HashSet<ProtoId<ReagentPrototype>>? BlockedReagents;
    // SCM-end
}
