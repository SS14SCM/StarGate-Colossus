using Robust.Shared.Serialization;
using Robust.Shared.Localization;
using Content.Shared.Chemistry.Reagent;
using Robust.Shared.Prototypes;

namespace Content.Shared._SCM.Botany;

[Serializable, NetSerializable]
public enum PlantGene : byte
{
    Endurance, Yield, Lifespan, Maturation, Production, Potency,
    WaterConsumption, NutrientConsumption, LowHeatTolerance, HighHeatTolerance,
    LowPressureTolerance, HighPressureTolerance, WeedTolerance, PestTolerance, ToxinsTolerance, ToxinUptakeDivisor,
}

[Serializable, NetSerializable]
public enum PlantGeneAction : byte { Capture, Apply, Clear }

[Serializable, NetSerializable]
public sealed class PlantGeneMessage(NetEntity target, uint revision, PlantGene gene, PlantGeneAction action, float value = 0)
    : BoundUserInterfaceMessage
{
    public readonly NetEntity Target = target;
    public readonly uint Revision = revision;
    public readonly PlantGene Gene = gene;
    public readonly PlantGeneAction Action = action;
    public readonly float Value = value;
}

[Serializable, NetSerializable]
public readonly record struct AnalyzerGeneSample(PlantGene Gene, float Value, int Count)
{
    public static bool IsOrdinary(PlantGene gene, float value) => float.IsFinite(value) && gene switch
    {
        PlantGene.Endurance => value > 0,
        PlantGene.Maturation or PlantGene.Production => value >= 1,
        PlantGene.Yield => value >= 0 && (double) value <= int.MaxValue && value == MathF.Truncate(value),
        PlantGene.Lifespan or PlantGene.Potency or PlantGene.WaterConsumption or PlantGene.NutrientConsumption or
            PlantGene.LowHeatTolerance or PlantGene.HighHeatTolerance or PlantGene.LowPressureTolerance or
            PlantGene.HighPressureTolerance or PlantGene.PestTolerance or PlantGene.WeedTolerance or
            PlantGene.ToxinsTolerance => value >= 0,
        _ => false,
    };

    public bool CanApply(Dictionary<PlantGene, float> genes) =>
        Count > 0 && IsOrdinary(Gene, Value) && genes.TryGetValue(Gene, out var current) && current != Value
        && FitsRecipientRange(genes);

    // Replacing one bound never silently changes the other bound or consumes an incompatible sample.
    public bool FitsRecipientRange(Dictionary<PlantGene, float> genes) => Gene switch
    {
        PlantGene.LowHeatTolerance => genes.TryGetValue(PlantGene.HighHeatTolerance, out var high) && float.IsFinite(high) && Value <= high,
        PlantGene.HighHeatTolerance => genes.TryGetValue(PlantGene.LowHeatTolerance, out var low) && float.IsFinite(low) && low >= 0 && Value >= low,
        PlantGene.LowPressureTolerance => genes.TryGetValue(PlantGene.HighPressureTolerance, out var high) && float.IsFinite(high) && Value <= high,
        PlantGene.HighPressureTolerance => genes.TryGetValue(PlantGene.LowPressureTolerance, out var low) && float.IsFinite(low) && low >= 0 && Value >= low,
        _ => true,
    };

    public static bool TryCapture(List<AnalyzerGeneSample> bank, PlantGene gene, float value)
    {
        if (!IsOrdinary(gene, value))
            return false;
        var i = bank.FindIndex(s => s.Gene == gene && s.Value == value);
        if (i < 0)
            bank.Add(new(gene, value, 1));
        else if (bank[i].Count < int.MaxValue)
            bank[i] = bank[i] with { Count = bank[i].Count + 1 };
        else
            return false;
        return true;
    }

    public static void SpendOne(List<AnalyzerGeneSample> bank, int i)
    {
        if (bank[i].Count == 1)
            bank.RemoveAt(i);
        else
            bank[i] = bank[i] with { Count = bank[i].Count - 1 };
    }
}

/// <summary>Physical socket shared with the mounted selector.</summary>
public static class PlantAnalyzerSelectorSocket
{
    public const string SlotId = "plant-selector-module";
}

[Serializable, NetSerializable]
public sealed class PlantAnalyzerOpenSelectorMessage(NetEntity target, uint revision) : BoundUserInterfaceMessage
{
    public readonly NetEntity Target = target;
    public readonly uint Revision = revision;
}

[ByRefEvent]
public readonly record struct PlantAnalyzerSpeciesChangedEvent(ulong PreviousOccupantRevision);

[Serializable, NetSerializable]
public enum PlantAnalyzerMountVisuals : byte { Installed }

[Serializable, NetSerializable]
public enum PlantExperimentKind : byte { Hyperzine, Blood, Toxin, Recovery, Nothing, Cross, Pests, Cold, Vacuum, Fire, Absorb, Item }

/// <summary>Observations include stored experiment progress, not estimated chance.
/// Numeric readings are display samples; the server's actual condition still controls mutation.</summary>
[Serializable, NetSerializable]
public readonly record struct PlantExperimentReading(
    string TargetName, PlantExperimentKind Kind, int ElapsedSeconds, int DurationSeconds,
    int Count, int GoalCount, float Current, float Threshold,
    float Secondary, float SecondaryThreshold, bool Condition,
    bool RecoveryArmed, bool Queued, string? PollenName = null, string? Reagent = null, string? ItemHint = null)
{
    public string Localize()
    {
        var title = Loc.GetString("botany-analyzer-experiment-title", ("target", Loc.GetString(TargetName)));
        string F(float value) => value.ToString("0.#");
        string Percent(float value) => F(value * 100);
        var time = Loc.GetString("botany-analyzer-experiment-time", ("done", ElapsedSeconds), ("total", DurationSeconds));
        var count = Loc.GetString("botany-analyzer-experiment-count", ("done", Count), ("total", GoalCount));
        var status = Loc.GetString(Queued ? "botany-analyzer-experiment-queued" : Condition
            ? "botany-analyzer-experiment-condition-ok" : "botany-analyzer-experiment-condition-not-met");
        var detail = Kind switch
        {
            PlantExperimentKind.Blood => Loc.GetString("botany-analyzer-experiment-blood", ("count", count)),
            PlantExperimentKind.Absorb when Reagent != null &&
                IoCManager.Resolve<IPrototypeManager>().TryIndex<ReagentPrototype>(Reagent, out var reagent) =>
                Loc.GetString("botany-analyzer-experiment-absorb", ("reagent", reagent.LocalizedName), ("count", count)),
            PlantExperimentKind.Item when ItemHint != null => Loc.GetString(ItemHint),
            PlantExperimentKind.Toxin => Loc.GetString("botany-analyzer-experiment-toxin",
                ("reading", F(Current)), ("limit", F(Threshold)), ("time", time), ("status", status)),
            PlantExperimentKind.Hyperzine => Loc.GetString("botany-analyzer-experiment-hyperzine",
                ("pressure", F(Current)), ("pressureLimit", F(Threshold)), ("gas", Percent(Secondary)),
                ("gasLimit", Percent(SecondaryThreshold)), ("time", time), ("count", count), ("status", status)),
            PlantExperimentKind.Pests => Loc.GetString("botany-analyzer-experiment-pests",
                ("reading", F(Current)), ("limit", F(Threshold)), ("time", time), ("count", count), ("status", status)),
            PlantExperimentKind.Cold => Loc.GetString("botany-analyzer-experiment-cold",
                ("reading", F(Current)), ("limit", F(Threshold)), ("time", time), ("status", status)),
            PlantExperimentKind.Vacuum => Loc.GetString("botany-analyzer-experiment-vacuum",
                ("reading", F(Current)), ("limit", F(Threshold)), ("time", time), ("status", status)),
            PlantExperimentKind.Fire => Loc.GetString("botany-analyzer-experiment-fire", ("time", time), ("status", status)),
            PlantExperimentKind.Nothing => Loc.GetString("botany-analyzer-experiment-nothing", ("count", count)),
            PlantExperimentKind.Recovery => Loc.GetString(RecoveryArmed ? "botany-analyzer-experiment-recovery-heal" :
                "botany-analyzer-experiment-recovery-wound", ("reading", Percent(Current)),
                ("low", Percent(Threshold)), ("high", Percent(SecondaryThreshold)), ("count", count)),
            PlantExperimentKind.Cross when PollenName != null => Loc.GetString("botany-analyzer-experiment-cross",
                ("donor", Loc.GetString(PollenName))),
            _ => status,
        };
        return title + ": " + detail;
    }
}

[Serializable, NetSerializable]
public enum AnalyzerWarningKind : byte { Cold, Hot, LowPressure, HighPressure, Toxins, Weeds, Pests }

[Serializable, NetSerializable]
public readonly record struct AnalyzerWarningReading(AnalyzerWarningKind Kind, float Reading, float Limit)
{
    public string Localize()
    {
        var culture = IoCManager.Resolve<ILocalizationManager>().DefaultCulture;
        var reading = Reading.ToString("0.##", culture);
        var limit = Limit.ToString("0.##", culture);
        // Never round a nonzero pressure to vacuum or make a real inequality look like equality.
        if (reading == limit || Reading != 0f && reading == "0" || Limit != 0f && limit == "0")
        {
            reading = Reading.ToString("R", culture);
            limit = Limit.ToString("R", culture);
        }
        var key = Kind switch
        {
            AnalyzerWarningKind.Cold => "scm-analyzer-cold-reading",
            AnalyzerWarningKind.Hot => "scm-analyzer-hot-reading",
            AnalyzerWarningKind.LowPressure when Reading == 0f => "scm-analyzer-vacuum-reading",
            AnalyzerWarningKind.LowPressure => "scm-analyzer-low-pressure-reading",
            AnalyzerWarningKind.HighPressure => "scm-analyzer-high-pressure-reading",
            AnalyzerWarningKind.Toxins => "scm-analyzer-toxin-reading",
            AnalyzerWarningKind.Weeds => "scm-analyzer-weed-reading",
            _ => "scm-analyzer-pest-reading",
        };
        return Loc.GetString(key, ("reading", reading), ("limit", limit));
    }
}
