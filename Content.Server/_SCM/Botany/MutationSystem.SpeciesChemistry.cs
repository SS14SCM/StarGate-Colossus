namespace Content.Server.Botany;

public sealed partial class MutationSystem
{
    // Botanical species reagents. Their native sources are validated by SpeciesChemistryTest.
    // They are not a portable gene. Other (including ordinary medicinal) reagents remain transferable.
    internal static bool IsSpeciesOnlyChemical(string reagent) => reagent is
        "MuteToxin" or                // mimana
        "FrostOil" or                 // chilly pepper
        "Omnizine" or                 // ambrosia deus
        "PolypyryliumOligomers" or    // spaceman's trumpet
        "Phlogiston" or               // pyrotton
        "Artifexium";                 // anomaly berry
}
