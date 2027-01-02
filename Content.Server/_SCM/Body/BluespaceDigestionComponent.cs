namespace Content.Server._SCM.Body;

[RegisterComponent]
public sealed partial class BluespaceDigestionComponent : Component
{
    public TimeSpan Remaining;
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(30);
}

[RegisterComponent]
public sealed partial class EdibleBluespaceOreComponent : Component;
