using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Content.Shared._SCM.Botany.Selection;

public enum SelectionTrait : byte
{
    None, Yield, Endurance, Lifespan, Maturation, Production, Potency,
    SelfHarvest, Dormancy, SelectiveSynthesis,
}

public enum SelectionTier : byte { Root, Minor, Major, Keystone, Unique }

public readonly record struct SelectionNode(int Id, SelectionTrait Trait, SelectionTier Tier,
    int Radius, int AngleTenths)
{
    // Intrinsic to an ordinary node, unlike the changing purchase counter on a lineage.
    public int MutagenCost { get; init; }
}

public readonly record struct SelectionKey(int RoundId, int LayoutSeed, string SpeciesId);

/// <summary>One instance per running round. The server supplies actual seed prototype IDs, not display names.</summary>
public sealed class RoundSelectionMaps
{
    private readonly int _roundId;
    private readonly int _layoutSeed;
    private readonly ImmutableHashSet<string> _species;
    private readonly ImmutableDictionary<SelectionTrait, ImmutableDictionary<string, int>> _recipes;
    private readonly Dictionary<string, SelectionMap> _maps = new(StringComparer.Ordinal);

    public RoundSelectionMaps(int roundId, int layoutSeed, IEnumerable<string> species,
        IReadOnlyDictionary<SelectionTrait, ImmutableDictionary<string, int>>? uniqueRecipes = null)
    {
        _roundId = roundId;
        _layoutSeed = layoutSeed;
        _species = species.ToImmutableHashSet(StringComparer.Ordinal);
        if (_species.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Expected a seed prototype ID.", nameof(species));

        var recipes = ImmutableDictionary.CreateBuilder<SelectionTrait, ImmutableDictionary<string, int>>();
        if (uniqueRecipes != null)
        {
            foreach (var (trait, price) in uniqueRecipes)
            {
                if (!SelectionMap.IsUnique(trait) || price.Count == 0 ||
                    price.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value <= 0))
                    throw new ArgumentException("Invalid unique selection price.", nameof(uniqueRecipes));
                recipes.Add(trait, price.WithComparers(StringComparer.Ordinal));
            }
        }
        _recipes = recipes.ToImmutable();
    }

    public SelectionMap Get(string speciesId)
    {
        if (!_species.Contains(speciesId))
            throw new ArgumentException("Unknown seed prototype.", nameof(speciesId));

        if (!_maps.TryGetValue(speciesId, out var map))
            _maps.Add(speciesId, map = new SelectionMap(new SelectionKey(_roundId, _layoutSeed, speciesId), _recipes));

        return map;
    }
}

/// <summary>Stable layout and immutable adjacency, shared by every specimen of the species, never its purchases.</summary>
public sealed class SelectionMap
{
    private const int Arms = 8;
    private const int Rings = 5;
    public const int GenerationVersion = 1;
    public SelectionKey Key { get; }
    public ImmutableArray<SelectionNode> Nodes { get; }
    public ImmutableArray<ImmutableArray<int>> Neighbors { get; }
    internal ImmutableDictionary<SelectionTrait, ImmutableDictionary<string, int>> UniquePrices { get; }

    internal static bool IsUnique(SelectionTrait trait) =>
        trait is SelectionTrait.SelfHarvest or SelectionTrait.Dormancy or SelectionTrait.SelectiveSynthesis;

    internal SelectionMap(SelectionKey key,
        ImmutableDictionary<SelectionTrait, ImmutableDictionary<string, int>> uniquePrices)
    {
        Key = key;
        UniquePrices = uniquePrices;
        var random = new LayoutRandom(key);
        var nodes = new List<SelectionNode> { new(0, SelectionTrait.None, SelectionTier.Root, 0, 0) };
        var sides = new List<(int A, int B)>();
        var themes = new[] { SelectionTrait.Yield, SelectionTrait.Endurance, SelectionTrait.Lifespan,
            SelectionTrait.Maturation, SelectionTrait.Production, SelectionTrait.Potency,
            SelectionTrait.Endurance, SelectionTrait.Potency };
        for (var i = themes.Length - 1; i > 0; i--)
        {
            var other = random.Next(i + 1);
            (themes[i], themes[other]) = (themes[other], themes[i]);
        }

        ReadOnlySpan<int> ringCost = [5, 30, 90, 300, 700];
        for (var ring = 1; ring <= Rings; ring++)
        {
            for (var arm = 0; arm < Arms; arm++)
            {
                var id = Slot(ring, arm);
                var tier = ring switch
                {
                    Rings => SelectionTier.Keystone,
                    3 => SelectionTier.Major,
                    _ => SelectionTier.Minor,
                };
                var trait = ring is 2 or 4 && random.Next(3) == 0
                    ? themes[(arm + 1) % Arms] : themes[arm];
                var angle = (arm * 450 + (ring % 2) * 55 + random.Next(91) + 3555) % 3600;
                nodes.Add(new SelectionNode(id, trait, tier, ring * 128 + random.Next(25) - 12, angle) { MutagenCost = ringCost[ring - 1] });
                sides.Add((id, ring == 1 ? 0 : Slot(ring - 1, arm)));
                if (ring == 3 || ring > 1 && random.Next(3) == 0)
                    sides.Add((id, Slot(ring, (arm + 1) % Arms)));
            }
        }

        // All configured types appear on the map even when their local reagent recipe is not yet available.
        var corner = random.Next(4);
        foreach (var trait in new[] { SelectionTrait.SelfHarvest, SelectionTrait.Dormancy, SelectionTrait.SelectiveSynthesis })
            nodes.Add(new SelectionNode(nodes.Count, trait, SelectionTier.Unique, 1140, 450 + 900 * (corner++ % 4)));

        Nodes = nodes.ToImmutableArray();
        var neighbors = nodes.Select(_ => new List<int>()).ToArray();
        foreach (var (a, b) in sides)
        {
            neighbors[a].Add(b);
            neighbors[b].Add(a);
        }
        Neighbors = neighbors.Select(n => n.Order().ToImmutableArray()).ToImmutableArray();
    }

    private static int Slot(int ring, int arm) => 1 + (ring - 1) * Arms + arm;

    // Fixed integer sequence: unlike string.GetHashCode, independent of process and current culture.
    private struct LayoutRandom
    {
        private uint _state;
        public LayoutRandom(SelectionKey key)
        {
            var state = 2166136261U ^ (uint) key.LayoutSeed;
            foreach (var c in key.SpeciesId)
                state = unchecked((state ^ c) * 16777619U);
            _state = state == 0 ? 1U : state;
        }

        public int Next(int maximum)
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return (int) (_state % (uint) maximum);
        }
    }
}
