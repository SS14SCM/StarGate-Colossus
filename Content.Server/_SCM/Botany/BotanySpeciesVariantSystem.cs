using System.Linq;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server.Botany;

/// <summary>One actual random recipe per blood/poison lineage. Reading a genotype never rolls a recipe.</summary>
public sealed partial class BotanySpeciesVariantSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IRobustRandom _random = default!;
    private Dictionary<string, SeedPrototype>? _templates;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(args =>
        {
            if (args.TryGetModified<SeedPrototype>(out _))
                _templates = null;
        });
    }

    private SeedPrototype? Template(SeedData seed)
    {
        _templates ??= _prototypes.EnumeratePrototypes<SeedPrototype>()
            .Where(x => x.VariantOptions.Count > 0)
            .ToDictionary(x => x.ID, StringComparer.Ordinal);
        return seed.SpeciesId is { } id ? _templates.GetValueOrDefault(id) : null;
    }

    /// <summary>Call at actual planting/packet/produce materialization or a species transition, never on a scan.</summary>
    public SeedData EnsureVariant(SeedData seed)
    {
        if (seed.SpeciesVariant != null || seed.SynthesisLocked || seed.Immutable ||
            Template(seed) is not { } template)
            return seed;

        var choice = template.VariantOptions.ElementAt(_random.Next(template.VariantOptions.Count));
        var result = seed.Clone();
        foreach (var id in template.VariantReplaces)
            result.Chemicals.Remove(id);
        foreach (var id in template.VariantOptions.Keys)
            result.Chemicals.Remove(id);
        var quantity = choice.Value;
        quantity.SpeciesOnly = true;
        quantity.Inherent = true;
        result.Chemicals[choice.Key] = quantity;
        result.SpeciesVariant = choice.Key;
        return result;
    }

    /// <summary>Alternative options and replaced ingredients cannot return to a rolled variant via ordinary pollen.</summary>
    public Dictionary<string, SeedChemQuantity> FilterPollen(SeedData recipient, Dictionary<string, SeedChemQuantity> pollen)
    {
        if (recipient.SpeciesVariant == null || Template(recipient) is not { } template)
            return pollen;

        return pollen.Where(pair => !template.VariantOptions.ContainsKey(pair.Key) &&
                                     !template.VariantReplaces.Contains(pair.Key)).ToDictionary();
    }
}
