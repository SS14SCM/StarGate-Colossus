using Content.Shared._SCM.Botany;

namespace Content.Server._SCM.Botany;

/// <summary>One living specimen can supply each ordinary gene once, across all analyzers.</summary>
[RegisterComponent]
public sealed partial class AnalyzerGeneExtractionComponent : Component
{
    public ulong OccupantRevision;
    public string? Species;
    public readonly HashSet<PlantGene> Extracted = new();
}
