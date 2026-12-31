using Content.Server.Botany.Components;
using Content.Server._SCM.Botany; // SCM
using Content.Shared._SCM.Botany.Selection.Effects; // SCM
using Content.Shared._SCM.Botany.Selection.Map; // SCM
using Content.Shared.FixedPoint; // SCM
using System.Linq; // SCM
using Content.Server.Botany.Systems;
using Content.Server._Mono.Botany.PlantAnalyzer;
using Content.Shared.Atmos;
using Content.Shared.EntityEffects;
using Content.Shared.Random;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Server.Botany;

[Prototype]
public sealed partial class SeedPrototype : SeedData, IPrototype
{
    [IdDataField] public string ID { get; private set; } = default!;
    // SCM-start
    [DataField] public Dictionary<string, SeedChemQuantity> VariantOptions = new();
    [DataField] public List<string> VariantReplaces = new();
    // SCM-end
}

public enum HarvestType : byte
{
    NoRepeat,
    Repeat,
    SelfHarvest
}

/*
    public enum PlantSpread : byte
    {
        NoSpread,
        Creepers,
        Vines,
    }

    public enum PlantMutation : byte
    {
        NoMutation,
        Mutable,
        HighlyMutable,
    }

    public enum PlantCarnivorous : byte
    {
        NotCarnivorous,
        EatPests,
        EatLivingBeings,
    }

    public enum PlantJuicy : byte
    {
        NotJuicy,
        Juicy,
        Slippery,
    }
*/

[DataDefinition]
public partial struct SeedChemQuantity
{
    /// <summary>
    /// Minimum amount of chemical that is added to produce, regardless of the potency
    /// </summary>
    [DataField("Min")] public FixedPoint2 Min; // SCM

    /// <summary>
    /// Maximum amount of chemical that can be produced after taking plant potency into account.
    /// </summary>
    [DataField("Max")] public FixedPoint2 Max; // SCM

    /// <summary>
    /// When chemicals are added to produce, the potency of the seed is divided with this value. Final chemical amount is the result plus the `Min` value.
    /// Example: PotencyDivisor of 20 with seed potency of 55 results in 2.75, 55/20 = 2.75. If minimum is 1 then final result will be 3.75 of that chemical, 55/20+1 = 3.75.
    /// </summary>
    [DataField("PotencyDivisor")] public float PotencyDivisor; // SCM

    /// <summary>
    /// Inherent chemical is one that is NOT result of mutation or crossbreeding. These chemicals are removed if species mutation is executed.
    /// </summary>
    [DataField("Inherent")] public bool Inherent = true;

    // SCM-start
    // Keep an original quantity baseline in the genotype so repeated mutation, cloning and
    // crossbreeding cannot restart the allowed increase budget.
    [DataField] public bool MutationBaselineSet;
    [DataField] public FixedPoint2 MutationBaselineMin;
    [DataField] public FixedPoint2 MutationBaselineMax;
    [DataField] public float MutationBaselineDivisor;
    [DataField] public bool SpeciesOnly;
    [DataField] public SynthesisTerm[]? SynthesisTerms;
    [DataField] public float SynthesisReferenceDivisor;

    public readonly GenomeRecipeQuantity ToGenomeQuantity() => new()
    {
        Min = Min, Max = Max, PotencyDivisor = PotencyDivisor, Inherent = Inherent,
        SpeciesOnly = SpeciesOnly, SynthesisReferenceDivisor = SynthesisReferenceDivisor,
        SynthesisTerms = SynthesisTerms?.ToArray(),
    };

    public static SeedChemQuantity FromGenomeQuantity(GenomeRecipeQuantity q) => new()
    {
        Min = q.Min, Max = q.Max, PotencyDivisor = q.PotencyDivisor,
        Inherent = q.Inherent, SpeciesOnly = q.SpeciesOnly,
        SynthesisReferenceDivisor = q.SynthesisReferenceDivisor,
        SynthesisTerms = q.SynthesisTerms?.ToArray(),
    };

    public readonly bool TryAmount(float potency, out FixedPoint2 amount) =>
        ToGenomeQuantity().TryGetAmount(potency, out amount);

    internal readonly SeedChemQuantity Copy()
    {
        var copy = this;
        copy.SynthesisTerms = SynthesisTerms?.ToArray();
        return copy;
    }

    public readonly bool SameRecipe(SeedChemQuantity other) =>
        Min == other.Min && Max == other.Max && PotencyDivisor == other.PotencyDivisor &&
        Inherent == other.Inherent && SpeciesOnly == other.SpeciesOnly &&
        SynthesisReferenceDivisor == other.SynthesisReferenceDivisor &&
        ((SynthesisTerms == null && other.SynthesisTerms == null) ||
            SynthesisTerms != null && other.SynthesisTerms != null && SynthesisTerms.SequenceEqual(other.SynthesisTerms));

    internal readonly bool HasSameMutationBaseline(SeedChemQuantity other)
    {
        if (Inherent != other.Inherent || SpeciesOnly != other.SpeciesOnly)
            return false;
        if (!MutationBaselineSet && !other.MutationBaselineSet)
            return true;
        return (MutationBaselineSet ? MutationBaselineMin : Min) ==
               (other.MutationBaselineSet ? other.MutationBaselineMin : other.Min) &&
               (MutationBaselineSet ? MutationBaselineMax : Max) ==
               (other.MutationBaselineSet ? other.MutationBaselineMax : other.Max) &&
               (MutationBaselineSet ? MutationBaselineDivisor : PotencyDivisor) ==
               (other.MutationBaselineSet ? other.MutationBaselineDivisor : other.PotencyDivisor);
    }
    // SCM-end
}

// TODO reduce the number of friends to a reasonable level. Requires ECS-ing things like plant holder component.
[Virtual, DataDefinition]
[Access(typeof(BotanySystem), typeof(PlantHolderSystem), typeof(SeedExtractorSystem), typeof(PlantHolderComponent), typeof(EntityEffect), typeof(MutationSystem), typeof(PlantAnalyzerSystem), typeof(LocalPlantSelectorSystem), typeof(BotanySpeciesVariantSystem), typeof(SCMHarvestLimitSystem))] // SCM
public partial class SeedData
{
    #region Tracking

    /// <summary>
    ///     The name of this seed. Determines the name of seed packets.
    /// </summary>
    [DataField("name")]
    public string Name { get; private set; } = "";

    /// <summary>
    ///     The noun for this type of seeds. E.g. for fungi this should probably be "spores" instead of "seeds". Also
    ///     used to determine the name of seed packets.
    /// </summary>
    [DataField("noun")]
    public string Noun { get; private set; } = "";

    /// <summary>
    ///     Frontier: The localized string used for a set of seeds (or equivalent)
    /// </summary>
    [DataField("packetName")]
    public string PacketName { get; private set; } = "botany-seed-packet-name";

    /// <summary>
    ///     Name displayed when examining the hydroponics tray. Describes the actual plant, not the seed itself.
    /// </summary>
    [DataField("displayName")]
    public string DisplayName { get; private set; } = "";

    [DataField("mysterious")] public bool Mysterious;

    /// <summary>
    ///     If true, the properties of this seed cannot be modified.
    /// </summary>
    [DataField("immutable")] public bool Immutable;

    /// <summary>
    ///     If true, there is only a single reference to this seed and it's properties can be directly modified without
    ///     needing to clone the seed.
    /// </summary>
    [ViewVariables]
    public bool Unique = false; // seed-prototypes or yaml-defined seeds for entity prototypes will not generally be unique.
    #endregion

    #region Output
    /// <summary>
    ///     The entity prototype that is spawned when this type of seed is extracted from produce using a seed extractor.
    /// </summary>
    [DataField("packetPrototype")]
    public EntProtoId PacketPrototype = "SeedBase";

    /// <summary>
    ///     The entity prototype this seed spawns when it gets harvested.
    /// </summary>
    [DataField("productPrototypes")]
    public List<EntProtoId> ProductPrototypes = new();

    [DataField] public Dictionary<string, SeedChemQuantity> Chemicals = new();

    [DataField] public Dictionary<Gas, float> ConsumeGasses = new();

    [DataField] public Dictionary<Gas, float> ExudeGasses = new();

    #endregion

    #region Tolerances

    [DataField] public float NutrientConsumption = 0.75f;

    [DataField] public float WaterConsumption = 0.5f;
    [DataField] public float IdealHeat = 293f;
    [DataField] public float HeatTolerance = 10f;
    [DataField] public float IdealLight = 7f;
    [DataField] public float LightTolerance = 3f;
    [DataField] public float ToxinsTolerance = 4f;

    [DataField] public float LowPressureTolerance = 81f;

    [DataField] public float HighPressureTolerance = 121f;

    [DataField] public float PestTolerance = 5f;

    [DataField] public float WeedTolerance = 5f;

    [DataField] public float WeedHighLevelThreshold = 10f;

    #endregion

    #region General traits

    [DataField] public float Endurance = 100f;

    [DataField] public int Yield;
    // SCM-start
    [DataField] public string? SpeciesPrototypeId;
    public string? SpeciesId => this is SeedPrototype prototype ? prototype.ID : SpeciesPrototypeId;

    [DataField] public string? SpeciesVariant;

    // Round-scoped learned nodes are neither base genes nor serialized plant data.
    public GenomeLineageProgress? GenomeProgress { get; private set; }
    public bool SynthesisLocked => Chemicals.Values.Any(q => q.SynthesisTerms != null);
    public bool BlocksExistingChemicalMutation => GenomeProgress is { } p &&
        SelectorChemicalStabilityRules.BlocksExistingQuantityChange(p.Map, p.Map.RoundSeed, p.Map.SpeciesId, p.Owned);
    public bool SelectedDormancy => GenomeProgress?.HasProperty("sleep") == true;
    public bool SelectedSelfHarvest => GenomeProgress?.HasProperty("selfharvest") == true;
    public bool SelectedRipeness => GenomeProgress?.HasProperty("ripe") == true;
    public bool SelectedSlowAging => GenomeProgress?.HasProperty("slowaging") == true;
    public bool SelectedSeedless => GenomeProgress?.HasProperty("seedless") == true;

    private (int Yield, float Potency, float Maturation, float Production, float Lifespan,
        float Endurance, float Water, float Nutrient, float Toxin, float Heat, float HeatRange,
        HarvestType Harvest, bool Seedless, GenomeLineageProgress? Progress) RawStats =>
        (Yield, Potency, Maturation, Production, Lifespan, Endurance, WaterConsumption,
            NutrientConsumption, ToxinsTolerance, IdealHeat, HeatTolerance, HarvestRepeat,
            Seedless || PermanentlySeedless, GenomeProgress);

    private (int Yield, float Potency, float Maturation, float Production, float Lifespan,
        float Endurance, float Water, float Nutrient, float Toxin, float Heat, float HeatRange,
        HarvestType Harvest, bool Seedless, GenomeLineageProgress? Progress) _lastStats;
    private GamePlantStats? _projected;

    public GameGenomeBaseline CaptureGenomeBaseline(bool includeRecipe = true, decimal? freshness = null)
    {
        var stats = new GamePlantStats(Yield, (decimal) Potency, (decimal) Maturation,
            (decimal) Production, (decimal) Lifespan, (decimal) Endurance,
            (decimal) WaterConsumption, (decimal) NutrientConsumption, (decimal) ToxinsTolerance,
            (GenomeHarvestMode) HarvestRepeat, Seedless || PermanentlySeedless, freshness,
            RecoveryMultiplier: 1m,
            TemperatureRangeK: SelectorEnvironmentRules.ReadNativeTemperatureRange(
                MathF.Max(0, IdealHeat - HeatTolerance), IdealHeat + HeatTolerance));
        var recipe = includeRecipe ? Chemicals.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new RecipeEntry(pair.Key, pair.Value.ToGenomeQuantity(),
                pair.Key is "Nutriment" or "Vitamin" or "Protein")).ToArray() : null;
        return new GameGenomeBaseline(SpeciesId ?? string.Empty, DisplayName, stats, recipe);
    }

    private GamePlantStats? ProjectedStats()
    {
        if (GenomeProgress is not { } progress || progress.Owned.Count <= 1)
            return null;
        var raw = RawStats;
        if (_projected != null && _lastStats == raw)
            return _projected;
        try
        {
            var forecast = GameGenomeAdapter.Forecast(CaptureGenomeBaseline(false), progress.Map, progress.Learned);
            if (forecast.IgnoredStaleSelection || forecast.Projected.Yield > int.MaxValue)
                return null;
            _lastStats = raw;
            return _projected = forecast.Projected;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
        {
            // Invalid native/admin values never grant a derived bonus.
            return null;
        }
    }

    public int EffectiveYield => ProjectedStats() is { } p ? (int) p.Yield : Yield;
    public float EffectiveEndurance => Endurance;
    public float EffectiveLifespan => ProjectedStats() is { } p ? (float) p.Lifespan : Lifespan;
    public float EffectiveMaturation => ProjectedStats() is { } p ? (float) p.Maturation : Maturation;
    public float EffectiveProduction => ProjectedStats() is { } p ? (float) p.Production : Production;
    public float EffectiveFirstHarvestDelay => EffectiveProduction;
    public float EffectivePotency => ProjectedStats() is { } p ? (float) p.Potency : Potency;
    public float EffectiveWaterConsumption => (float?) ProjectedStats()?.WaterConsumption ?? WaterConsumption;
    public float EffectiveNutrientConsumption => (float?) ProjectedStats()?.NutrientConsumption ?? NutrientConsumption;
    public float EffectiveToxinsTolerance => (float?) ProjectedStats()?.ToxinsTolerance ?? ToxinsTolerance;
    public float EffectiveRecovery => (float?) ProjectedStats()?.RecoveryMultiplier ?? 1f;
    public HarvestType EffectiveHarvestRepeat => ProjectedStats()?.HarvestMode is { } mode
        ? (HarvestType) mode : HarvestRepeat;
    public (float Min, float Max) EffectiveHeatRange
    {
        get
        {
            var min = MathF.Max(0, IdealHeat - HeatTolerance);
            var max = IdealHeat + HeatTolerance;
            var bonus = (float?) ProjectedStats()?.TemperatureRangeK - (max - min);
            return SelectorEnvironmentRules.ExpandTemperatureRange(min, max, bonus);
        }
    }

    public void SetGenomeProgress(GenomeLineageProgress? progress)
    {
        if (progress != null && !string.Equals(SpeciesId, progress.Map.SpeciesId, StringComparison.Ordinal))
            throw new ArgumentException("Selection belongs to another species.", nameof(progress));
        GenomeProgress = progress;
        _projected = null;
    }

    public bool TryApplySynthesis(SelectiveSynthesisCurve curve)
    {
        if (Immutable || SynthesisLocked || !Chemicals.ContainsKey(curve.Selected))
            return false;
        var quantity = SeedChemQuantity.FromGenomeQuantity(curve.ToQuantity());
        Chemicals = new Dictionary<string, SeedChemQuantity>(StringComparer.Ordinal) { [curve.Selected] = quantity };
        return true;
    }

    public void ClearGenomeProgress(SeedPrototype? template)
    {
        SetGenomeProgress(null);
        if (!SynthesisLocked)
            return;
        // A synthesized recipe has no original reagent identities. A saved or old-round
        // seed cannot carry selection: restore only its species template/actual variant.
        Chemicals = template?.Chemicals.ToDictionary(pair => pair.Key, pair => pair.Value.Copy())
            ?? new Dictionary<string, SeedChemQuantity>();
        if (template != null && SpeciesVariant is { } variant && template.VariantOptions.TryGetValue(variant, out var quantity))
        {
            foreach (var id in template.VariantOptions.Keys.Concat(template.VariantReplaces))
                Chemicals.Remove(id);
            quantity.SpeciesOnly = true;
            quantity.Inherent = true;
            Chemicals[variant] = quantity.Copy();
        }
    }
    // SCM-end
    [DataField] public float Lifespan;
    [DataField] public float Maturation;
    [DataField] public float Production;
    [DataField] public int GrowthStages = 6;

    [DataField] public HarvestType HarvestRepeat = HarvestType.NoRepeat;

    [DataField] public float Potency = 1f;

    /// <summary>
    ///     If true, cannot be harvested for seeds. Balances hybrids and
    ///     mutations.
    /// </summary>
    [DataField] public bool Seedless = false;

    /// <summary>
    ///     If false, rapidly decrease health while growing. Used to kill off
    ///     plants with "bad" mutations.
    /// </summary>
    [DataField] public bool Viable = true;

    /// <summary>
    ///     If true, a sharp tool is required to harvest this plant.
    /// </summary>
    [DataField] public bool Ligneous;

    // No, I'm not removing these.
    // if you re-add these, make sure that they get cloned.
    //public PlantSpread Spread { get; set; }
    //public PlantMutation Mutation { get; set; }
    //public float AlterTemperature { get; set; }
    //public PlantCarnivorous Carnivorous { get; set; }
    //public bool Parasite { get; set; }
    //public bool Hematophage { get; set; }
    //public bool Thorny { get; set; }
    //public bool Stinging { get; set; }
    // public bool Teleporting { get; set; }
    // public PlantJuicy Juicy { get; set; }

    #endregion

    // Frontier: no fun fields
    #region Frontier
    /// <summary>
    ///     If true, the plant cannot be swabbed.
    /// </summary>
    [DataField] public bool PreventSwabbing;
    /// <summary>
    ///     If true, the plant cannot be clipped.
    /// </summary>
    [DataField] public bool PreventClipping;
    /// <summary>
    ///     If true, the plant will always be seedless.
    /// </summary>
    [DataField] public bool PermanentlySeedless;
    #endregion
    // End Frontier

    #region Cosmetics

    [DataField(required: true)]
    public ResPath PlantRsi { get; set; } = default!;

    [DataField] public string PlantIconState { get; set; } = "produce";

    /// <summary>
    /// Screams random sound from collection SoundCollectionSpecifier
    /// </summary>
    [DataField]
    public SoundSpecifier ScreamSound = new SoundCollectionSpecifier("PlantScreams", AudioParams.Default.WithVolume(-10));

    [DataField("screaming")] public bool CanScream;

    [DataField] public EntProtoId KudzuPrototype = "WeakKudzu";

    [DataField] public bool TurnIntoKudzu;
    [DataField] public string? SplatPrototype { get; set; }

    #endregion

    /// <summary>
    /// The mutation effects that have been applied to this plant.
    /// </summary>
    [DataField] public List<RandomPlantMutation> Mutations { get; set; } = new();

    /// <summary>
    ///     The seed prototypes this seed may mutate into when prompted to.
    /// </summary>
    [DataField]
    public List<ProtoId<SeedPrototype>> MutationPrototypes = new();

    public SeedData Clone()
    {
        DebugTools.Assert(!Immutable, "There should be no need to clone an immutable seed.");

        var newSeed = new SeedData
        {
            Name = Name,
            Noun = Noun,
            PacketName = PacketName, // SCM
            DisplayName = DisplayName,
            Mysterious = Mysterious,

            PacketPrototype = PacketPrototype,
            ProductPrototypes = new List<EntProtoId>(ProductPrototypes),
            MutationPrototypes = new List<ProtoId<SeedPrototype>>(MutationPrototypes),
            Chemicals = Chemicals.ToDictionary(pair => pair.Key, pair => pair.Value.Copy()), // SCM
            ConsumeGasses = new Dictionary<Gas, float>(ConsumeGasses),
            ExudeGasses = new Dictionary<Gas, float>(ExudeGasses),

            NutrientConsumption = NutrientConsumption,
            WaterConsumption = WaterConsumption,
            IdealHeat = IdealHeat,
            HeatTolerance = HeatTolerance,
            IdealLight = IdealLight,
            LightTolerance = LightTolerance,
            ToxinsTolerance = ToxinsTolerance,
            LowPressureTolerance = LowPressureTolerance,
            HighPressureTolerance = HighPressureTolerance,
            PestTolerance = PestTolerance,
            WeedTolerance = WeedTolerance,
            WeedHighLevelThreshold = WeedHighLevelThreshold, // SCM

            Endurance = Endurance,
            Yield = Yield,
            SpeciesPrototypeId = SpeciesId, // SCM
            SpeciesVariant = SpeciesVariant, // SCM
            Lifespan = Lifespan,
            Maturation = Maturation,
            Production = Production,
            GrowthStages = GrowthStages,
            HarvestRepeat = HarvestRepeat,
            Potency = Potency,

            Seedless = Seedless,
            Viable = Viable,
            Ligneous = Ligneous,

            PreventSwabbing = PreventSwabbing, // Frontier
            PreventClipping = PreventClipping, // Frontier
            PermanentlySeedless = PermanentlySeedless, // Frontier

            PlantRsi = PlantRsi,
            PlantIconState = PlantIconState,
            CanScream = CanScream,
            ScreamSound = ScreamSound, // SCM
            TurnIntoKudzu = TurnIntoKudzu,
            KudzuPrototype = KudzuPrototype, // SCM
            SplatPrototype = SplatPrototype,
            Mutations = new List<RandomPlantMutation>(),

            // Newly cloned seed is unique. No need to unnecessarily clone if repeatedly modified.
            Unique = true,
        };

        newSeed.Mutations.AddRange(Mutations);
        newSeed.SetGenomeProgress(GenomeProgress); // SCM
        return newSeed;
    }


    /// <summary>
    /// Handles copying most species defining data from 'other' to this seed while keeping the accumulated mutations intact.
    /// </summary>
    // SCM-start
    public SeedData SpeciesChange(SeedData other, SeedData? sourceTemplate = null)
    {
        // Fresh destination prototype owns its intrinsic stats/traits; only actual
        // ordinary deviations from the source prototype may cross species.
        var result = other.Clone();
        result.SetGenomeProgress(null);
        result.SpeciesVariant = null;
        if (sourceTemplate == null)
            return result;

        if (Endurance != sourceTemplate.Endurance) result.Endurance = Endurance;
        if (Yield != sourceTemplate.Yield) result.Yield = Yield;
        if (Lifespan != sourceTemplate.Lifespan) result.Lifespan = Lifespan;
        if (Maturation != sourceTemplate.Maturation) result.Maturation = Maturation;
        if (Production != sourceTemplate.Production) result.Production = Production;
        if (Potency != sourceTemplate.Potency) result.Potency = Potency;
        if (NutrientConsumption != sourceTemplate.NutrientConsumption) result.NutrientConsumption = NutrientConsumption;
        if (WaterConsumption != sourceTemplate.WaterConsumption) result.WaterConsumption = WaterConsumption;
        if (IdealHeat != sourceTemplate.IdealHeat) result.IdealHeat = IdealHeat;
        if (HeatTolerance != sourceTemplate.HeatTolerance) result.HeatTolerance = HeatTolerance;
        if (IdealLight != sourceTemplate.IdealLight) result.IdealLight = IdealLight;
        if (LightTolerance != sourceTemplate.LightTolerance) result.LightTolerance = LightTolerance;
        if (ToxinsTolerance != sourceTemplate.ToxinsTolerance) result.ToxinsTolerance = ToxinsTolerance;
        if (LowPressureTolerance != sourceTemplate.LowPressureTolerance) result.LowPressureTolerance = LowPressureTolerance;
        if (HighPressureTolerance != sourceTemplate.HighPressureTolerance) result.HighPressureTolerance = HighPressureTolerance;
        if (PestTolerance != sourceTemplate.PestTolerance) result.PestTolerance = PestTolerance;
        if (WeedTolerance != sourceTemplate.WeedTolerance) result.WeedTolerance = WeedTolerance;
        if (HarvestRepeat != sourceTemplate.HarvestRepeat) result.HarvestRepeat = HarvestRepeat;
        if (Seedless != sourceTemplate.Seedless) result.Seedless = Seedless;
        if (Viable != sourceTemplate.Viable) result.Viable = Viable;
        if (Ligneous != sourceTemplate.Ligneous) result.Ligneous = Ligneous;
        if (TurnIntoKudzu != sourceTemplate.TurnIntoKudzu) result.TurnIntoKudzu = TurnIntoKudzu;
        if (CanScream != sourceTemplate.CanScream) result.CanScream = CanScream;

        // Preserve actual local native safety restrictions, not a way around them.
        result.PreventClipping |= PreventClipping;
        result.PreventSwabbing |= PreventSwabbing;
        result.PermanentlySeedless |= PermanentlySeedless;

        foreach (var mutation in Mutations)
            if (!sourceTemplate.Mutations.Any(m => m.Name == mutation.Name) &&
                !result.Mutations.Any(m => m.Name == mutation.Name))
                result.Mutations.Add(mutation);

        OverlayGas(ConsumeGasses, sourceTemplate.ConsumeGasses, result.ConsumeGasses);
        OverlayGas(ExudeGasses, sourceTemplate.ExudeGasses, result.ExudeGasses);
        if (!SynthesisLocked)
        {
            foreach (var (id, quantity) in Chemicals)
            {
                if (quantity.SpeciesOnly || quantity.SynthesisTerms != null)
                    continue;
                var inDestination = result.Chemicals.TryGetValue(id, out var destination);
                if (inDestination && destination.SpeciesOnly)
                    continue;
                if (!quantity.Inherent || inDestination &&
                    sourceTemplate.Chemicals.TryGetValue(id, out var baseline) &&
                    !baseline.SpeciesOnly && !quantity.SameRecipe(baseline))
                    result.Chemicals[id] = quantity.Copy();
            }
        }
        return result;

        static void OverlayGas(Dictionary<Gas, float> actual, Dictionary<Gas, float> baseline, Dictionary<Gas, float> target)
        {
            foreach (var (gas, amount) in actual)
                if (!baseline.TryGetValue(gas, out var original) || original != amount)
                    target[gas] = amount;
            foreach (var gas in baseline.Keys)
                if (!actual.ContainsKey(gas))
                    target.Remove(gas);
        }
    }
    // SCM-end
}
