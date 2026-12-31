namespace Content.Server.Botany;

public sealed partial class MutationSystem
{
    // Backstop for random waste tables. Actual swab protection belongs to a quantity's
    // SpeciesOnly marker; an ordinary reagent with the same ID is not a species gene.
    internal static bool IsSpeciesOnlyChemical(string reagent) => reagent is
        "MuteToxin" or                // mimana
        "FrostOil" or                 // chilly pepper
        "Omnizine" or                 // ambrosia deus
        "PolypyryliumOligomers" or    // spaceman's trumpet
        "Phlogiston" or               // pyrotton
        "Artifexium" or                // anomaly berry
        "SCMAurelin" or "SCMFangsap" or "SCMBumanin" or "BananaHonk" or
        "Stimulants" or "SCMBotanicalThermogel";
}
