using Content.Shared.DoAfter;
using Robust.Shared.Serialization;

namespace Content.Shared._SCM.Body;

[Serializable, NetSerializable]
public sealed partial class EatBluespaceOreEvent : SimpleDoAfterEvent;
