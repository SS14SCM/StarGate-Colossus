using Content.Shared.DoAfter;
using Content.Shared._SCM.Botany; // SCM
using Robust.Shared.Audio;
using Robust.Shared.GameStates;

namespace Content.Shared._Mono.PlantAnalyzer;

[RegisterComponent, NetworkedComponent]
public sealed partial class PlantAnalyzerComponent : Component
{
    [DataRecord]
    public partial struct PlantAnalyzerSettings
    {
        public TimeSpan ScanDelay = TimeSpan.FromSeconds(0.8);

        public PlantAnalyzerSettings()
        {
        }
    }

    [DataField]
    public PlantAnalyzerSettings Settings = new();

    public DoAfterId? DoAfter;

    [DataField]
    public SoundSpecifier? ScanningEndSound;

    public EntityUid? ScannedEntity;

    [DataField]
    public float MaxScanRange = 2.5f;

    public TimeSpan NextUpdate;

    // SCM-start: transient samples belong to the physical analyzer, not to the player or prototype.
    public readonly List<AnalyzerGeneSample> Bank = new();
    public EntityUid? ScanUser;
    public ulong ScanOccupantRevision;
    public string? ScanSpecies;
    public uint GeneRevision;
    // SCM-end
}
