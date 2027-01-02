using Content.Shared.Tag;
using Robust.Shared.Prototypes;

namespace Content.Server._SCM.Body;

[RegisterComponent]
public sealed partial class MouseEaterComponent : Component
{
    [DataField] public EntProtoId EatActionId = "ActionEatMouse";
    [DataField] public ProtoId<TagPrototype>? RequiredTag;
    public EntityUid? EatAction;
    public EntityUid? EatActionTarget;
}
