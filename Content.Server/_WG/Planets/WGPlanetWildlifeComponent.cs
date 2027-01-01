using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._WG.Planets;

/// <summary>Ambient animals that may retire only while wild and far from every observer.</summary> // SCM
[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class WGPlanetWildlifeComponent : Component
{
    [DataField] public EntityUid Ground;
    [DataField] public bool Protected;
    [DataField] public bool VerdaRoamer; // SCM: extended grace for released wildlife, never for a player-controlled animal.
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan LastNearby;
}
