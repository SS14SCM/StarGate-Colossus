using Robust.Shared.Serialization;

namespace Content.Shared._SCM.Botany.Selection;

[Serializable, NetSerializable]
public enum PlantSelectorUiKey : byte { Key }

[Serializable, NetSerializable]
public sealed class PlantSelectorUiState : BoundUserInterfaceState
{
    public int Session;
    public int RoundId;
    public int LayoutSeed;
    public string SpeciesId = string.Empty;
    public string PlantName = string.Empty;
    public ulong Owned = 1;
    public int Revision;
    public int PlanSerial;
    public int[] QuotedNodes = [];
    public Dictionary<string, int> Cost = new();
    public Dictionary<string, int> Stored = new();
    // Exact invariant units for display only. Never used to authorize or price a plan.
    public Dictionary<string, string> StoredPrecise = new();
    public Dictionary<int, int> Deltas = new();
    public string[] SynthesisChoices = [];
    public string? SelectedSynthesis;
    public string? QuotedSynthesis;
    public bool CanPurchase;
    public bool HasProjection;
    public float ProjectedYield, ProjectedEndurance, ProjectedLifespan, ProjectedMaturation, ProjectedProduction, ProjectedPotency;
    public string? StatusKey;

    public static string? ErrorKey(SelectionError error) => error switch
    {
        SelectionError.None => null,
        SelectionError.Stale => "scm-selector-status-stale",
        SelectionError.AlreadyOwned => "scm-selector-status-already-owned",
        SelectionError.Disconnected => "scm-selector-status-disconnected",
        SelectionError.SpecialPurchase => "scm-selector-status-unique-only",
        SelectionError.Unavailable => "scm-selector-status-unavailable",
        SelectionError.InsufficientReagents => "scm-selector-status-insufficient",
        _ => "scm-selector-status-invalid",
    };
}

[Serializable, NetSerializable]
public sealed class PlantSelectorPlanMessage(int session, int revision, int serial, int[] nodes, string? synthesisReagent = null)
    : BoundUserInterfaceMessage
{
    public readonly int Session = session;
    public readonly int Revision = revision;
    public readonly int Serial = serial;
    public readonly int[] Nodes = nodes;
    public readonly string? SynthesisReagent = synthesisReagent;
}

[Serializable, NetSerializable]
public sealed class PlantSelectorPurchaseMessage(int session, int revision, int serial) : BoundUserInterfaceMessage
{
    public readonly int Session = session;
    public readonly int Revision = revision;
    public readonly int Serial = serial;
}
