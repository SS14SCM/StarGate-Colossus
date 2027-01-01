using Content.Shared._SCM.Botany;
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
}
