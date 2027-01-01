namespace Content.Server._SCM.Salvage;

[RegisterComponent, UnsavedComponent]
public sealed partial class SCMExpeditionPlanetComponent : Component
{
    [DataField]
    public float Range = 2000f;
}
