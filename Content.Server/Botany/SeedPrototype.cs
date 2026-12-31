using Content.Server.Botany.Components;
using Content.Server._SCM.Botany; // SCM
using Content.Shared._SCM.Botany.Selection; // SCM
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
    [DataField("Min")] public int Min;

    /// <summary>
    /// Maximum amount of chemical that can be produced after taking plant potency into account.
    /// </summary>
    [DataField("Max")] public int Max;

    /// <summary>
    /// When chemicals are added to produce, the potency of the seed is divided with this value. Final chemical amount is the result plus the `Min` value.
    /// Example: PotencyDivisor of 20 with seed potency of 55 results in 2.75, 55/20 = 2.75. If minimum is 1 then final result will be 3.75 of that chemical, 55/20+1 = 3.75.
    /// </summary>
    [DataField("PotencyDivisor")] public int PotencyDivisor;

    /// <summary>
    /// Inherent chemical is one that is NOT result of mutation or crossbreeding. These chemicals are removed if species mutation is executed.
    /// </summary>
    [DataField("Inherent")] public bool Inherent = true;

    // SCM-start
    // Keep an original quantity baseline in the genotype so repeated mutation, cloning and
    // crossbreeding cannot restart the allowed increase budget.
    [DataField] public bool MutationBaselineSet;
    [DataField] public int MutationBaselineMin;
    [DataField] public int MutationBaselineMax;
    [DataField] public int MutationBaselineDivisor;

    internal readonly bool HasSameMutationBaseline(SeedChemQuantity other)
    {
        if (Inherent != other.Inherent)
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
[Access(typeof(BotanySystem), typeof(PlantHolderSystem), typeof(SeedExtractorSystem), typeof(PlantHolderComponent), typeof(EntityEffect), typeof(MutationSystem), typeof(PlantAnalyzerSystem), typeof(LocalPlantSelectorSystem))] // SCM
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

    // Round-scoped runtime state, deliberately not a DataField: saved seeds cannot carry a previous round's tree.
    public SelectionProgress? SelectionProgress { get; private set; }
    public SelectionSynthesisCurve? SynthesisCurve { get; private set; }
    public bool SelectedDormancy { get; private set; }
    public bool SelectedSelfHarvest { get; private set; }
    public HarvestType EffectiveHarvestRepeat => SelectedSelfHarvest ? HarvestType.SelfHarvest : HarvestRepeat;
    private int _selectedYield, _selectedEndurance, _selectedLifespan, _selectedMaturation, _selectedProduction, _selectedPotency;

    public int EffectiveYield => Yield > 0 ? (int) Math.Min(int.MaxValue, (long) Yield + _selectedYield) : Yield;
    public float EffectiveEndurance => Endurance + _selectedEndurance;
    public float EffectiveLifespan => Lifespan + _selectedLifespan;
    public float EffectiveMaturation => Maturation > 0 && _selectedMaturation != 0 ? MathF.Max(1f, Maturation + _selectedMaturation) : Maturation;
    public float EffectiveProduction => Production > 0 && _selectedProduction != 0 ? MathF.Max(1f, Production + _selectedProduction) : Production;
    // Stock readiness uses Production for the first harvest. A purchased maturation reduction advances that
    // initial gate only; thereafter Production remains the harvesting interval.
    public float EffectiveFirstHarvestDelay
    {
        get
        {
            var reduction = MathF.Min(0f, EffectiveMaturation - Maturation);
            return reduction < 0 && EffectiveProduction > 0
                ? MathF.Max(1f, EffectiveProduction + reduction)
                : EffectiveProduction;
        }
    }
    public float EffectivePotency => Potency + _selectedPotency;

    public void SetSelectionProgress(SelectionProgress? progress, SelectionSynthesisCurve? curve = null)
    {
        if (progress != null && !string.Equals(SpeciesId, progress.Map.Key.SpeciesId, StringComparison.Ordinal))
            throw new ArgumentException("Selection belongs to another species.", nameof(progress));

        if (SelectionUnique.Has(progress, SelectionTrait.SelectiveSynthesis) != (curve != null))
            throw new ArgumentException("Synthesis requires a frozen, species-bound recipe.", nameof(curve));

        SelectionProgress = progress;
        SynthesisCurve = curve;
        SelectedDormancy = SelectionUnique.Has(progress, SelectionTrait.Dormancy);
        SelectedSelfHarvest = SelectionUnique.Has(progress, SelectionTrait.SelfHarvest);
        _selectedYield = _selectedEndurance = _selectedLifespan = _selectedMaturation = _selectedProduction = _selectedPotency = 0;
        if (progress == null)
            return;

        foreach (var node in progress.Map.Nodes)
        {
            if (!progress.Owns(node.Id))
                continue;
            var delta = SelectionEffectDelta.ForNode(node);
            switch (node.Trait)
            {
                case SelectionTrait.Yield: _selectedYield += delta; break;
                case SelectionTrait.Endurance: _selectedEndurance += delta; break;
                case SelectionTrait.Lifespan: _selectedLifespan += delta; break;
                case SelectionTrait.Maturation: _selectedMaturation += delta; break;
                case SelectionTrait.Production: _selectedProduction += delta; break;
                case SelectionTrait.Potency: _selectedPotency += delta; break;
            }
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
            Chemicals = new Dictionary<string, SeedChemQuantity>(Chemicals),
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
        newSeed.SetSelectionProgress(SelectionProgress, SynthesisCurve); // SCM
        return newSeed;
    }


    /// <summary>
    /// Handles copying most species defining data from 'other' to this seed while keeping the accumulated mutations intact.
    /// </summary>
    public SeedData SpeciesChange(SeedData other)
    {
        var newSeed = new SeedData
        {
            Name = other.Name,
            Noun = other.Noun,
            DisplayName = other.DisplayName,
            SpeciesPrototypeId = other.SpeciesId, // SCM
            Mysterious = other.Mysterious,

            PacketPrototype = other.PacketPrototype,
            ProductPrototypes = new List<EntProtoId>(other.ProductPrototypes),
            MutationPrototypes = new List<ProtoId<SeedPrototype>>(other.MutationPrototypes),

            Chemicals = new Dictionary<string, SeedChemQuantity>(SynthesisCurve == null ? Chemicals : other.Chemicals), // SCM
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

            Endurance = Endurance,
            Yield = Yield,
            Lifespan = Lifespan,
            Maturation = Maturation,
            Production = Production,
            GrowthStages = other.GrowthStages,
            HarvestRepeat = HarvestRepeat,
            Potency = Potency,

            Mutations = Mutations,

            Seedless = Seedless,
            Viable = Viable,
            Ligneous = Ligneous,

            PreventSwabbing = PreventSwabbing, // Frontier
            PreventClipping = PreventClipping, // Frontier
            PermanentlySeedless = PermanentlySeedless, // Frontier

            PlantRsi = other.PlantRsi,
            PlantIconState = other.PlantIconState,
            CanScream = CanScream,
            TurnIntoKudzu = TurnIntoKudzu,
            SplatPrototype = other.SplatPrototype,

            // Newly cloned seed is unique. No need to unnecessarily clone if repeatedly modified.
            Unique = true,
        };

        // Adding the new chemicals from the new species.
        foreach (var otherChem in other.Chemicals)
        {
            newSeed.Chemicals.TryAdd(otherChem.Key, otherChem.Value);
        }

        // Removing the inherent chemicals from the old species. Leaving mutated/crossbread ones intact.
        foreach (var originalChem in newSeed.Chemicals)
        {
            if (!other.Chemicals.ContainsKey(originalChem.Key) && originalChem.Value.Inherent)
            {
                newSeed.Chemicals.Remove(originalChem.Key);
            }
        }

        return newSeed;
    }
}
