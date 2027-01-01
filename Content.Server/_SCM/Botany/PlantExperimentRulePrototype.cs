using Content.Shared._SCM.Botany;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Stacks;
using Robust.Shared.Localization;
using Robust.Shared.Prototypes;

namespace Content.Server.Botany.Systems;

/// <summary>One opt-in directed species experiment in the native Colossus seed model.</summary>
[Prototype("scmPlantExperiment")]
public sealed partial class PlantExperimentRulePrototype : IPrototype
{
    [IdDataField] public string ID { get; private set; } = default!;
    [DataField(required: true)] public ProtoId<SeedPrototype> Source;
    [DataField(required: true)] public ProtoId<SeedPrototype> Target;
    [DataField(required: true)] public PlantExperimentKind Kind;
    [DataField] public float Threshold;
    [DataField] public float SecondaryThreshold;
    [DataField] public float DurationSeconds;
    [DataField] public int Quantity;
    [DataField] public ProtoId<SeedPrototype>? Pollen;
    [DataField] public ProtoId<ReagentPrototype>? Reagent;

    // Item rules deliberately identify an exact prototype, or a stack type (all genuine stack sizes).
    [DataField] public EntProtoId? Item;
    [DataField] public ProtoId<StackPrototype>? ItemStack;
    [DataField] public PlantExperimentItemUse ItemUse;
    [DataField] public LocId? ItemHint;
}

public enum PlantExperimentItemUse : byte
{
    None, DryCube, BlankPaper, Horn, CrayonCharge, Stack
}
