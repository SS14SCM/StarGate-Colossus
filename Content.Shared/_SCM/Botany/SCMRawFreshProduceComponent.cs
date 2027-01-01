using Robust.Shared.GameObjects;
using Robust.Shared.Serialization.Manager.Attributes;

namespace Content.Shared._SCM.Botany;

/// <summary>Prototype opt-in for fresh raw plant produce. Actual eligibility also
/// requires a real plant prototype, an item/food, no mob/seed/native rot; unit produce stacks preserve their shared expiry.</summary>
[RegisterComponent]
public sealed partial class SCMRawFreshProduceComponent : Component
{
    // Explicit prototype opt-out for industrial outputs inheriting the edible base.
    [DataField] public bool Enabled = true;
}

/// <summary>Only audited cold storage prototypes get this marker. The exact
/// inventory container ID, not arbitrary parent transforms or AntiRotting, pauses food.</summary>
[RegisterComponent]
public sealed partial class SCMFoodColdStorageComponent : Component
{
    [DataField(required: true)] public string ContainerId = string.Empty;
}

/// <summary>Generic spoiled waste; no edible food, reagent solution, recipe input or genetics.</summary>
[RegisterComponent]
public sealed partial class SCMExpiredFoodComponent : Component
{
    // Only the expiration of an actual food item earns this small compost credit.
    // Generic/admin-spawned waste has none; the original reagents are never retained.
    [DataField]
    public float CompostNutrition;
}
