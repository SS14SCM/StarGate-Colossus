using System.Linq;
using Content.Shared.Atmos;

namespace Content.Server.Botany;

/// <summary>Lagoon atmospheric genes, adapted to the local gas enum (no Smoke gas in Colossus).</summary>
public static class PlantGasMutationRules
{
    private static readonly Gas[] Pool =
    [
        Gas.Oxygen, Gas.Nitrogen, Gas.CarbonDioxide, Gas.Plasma, Gas.Tritium,
        Gas.WaterVapor, Gas.Ammonia, Gas.NitrousOxide, Gas.Frezon, Gas.BZ,
        Gas.Healium, Gas.Nitrium, Gas.Pluoxium,
    ];

    public static float Cap(Gas gas) => gas switch
    {
        Gas.Oxygen or Gas.Nitrogen or Gas.CarbonDioxide or Gas.WaterVapor or
        Gas.Ammonia or Gas.NitrousOxide => 25f,
        Gas.Plasma or Gas.Pluoxium or Gas.Tritium => 10f,
        Gas.Frezon or Gas.BZ => 5f,
        Gas.Healium => 2.5f,
        Gas.Nitrium => 1.25f,
        _ => 0f,
    };

    public static float Emit(Gas gas, float amount, float potency, int count)
    {
        if (!float.IsFinite(amount) || !float.IsFinite(potency) || amount <= 0f || potency <= 0f || count <= 0)
            return 0f;
        return (float) Math.Min(Cap(gas), (double) amount * potency / count);
    }

    /// <summary>Add a new gas, or change/remove one existing gas. No symbiosis state.</summary>
    public static bool Mutate(Dictionary<Gas, float> gases, bool exude, float amount,
        bool add, bool increase, Func<int, int> pick)
    {
        if (!float.IsFinite(amount) || amount <= 0f)
            return false;
        add |= gases.Count == 0;
        var choices = Pool.Where(gas => gases.ContainsKey(gas) != add).ToArray();
        if (choices.Length == 0)
            return false;
        var gas = choices[pick(choices.Length)];
        var limit = exude ? Cap(gas) / 100f : float.MaxValue;
        if (add)
        {
            gases.Add(gas, Math.Min(amount, limit));
            return true;
        }

        var old = gases[gas];
        var next = (float) Math.Clamp((double) old + (increase ? amount : -amount), 0d, limit);
        if (!float.IsFinite(next))
            return false;
        if (next <= 0f)
            return gases.Remove(gas);
        if (next == old)
            return false;
        gases[gas] = next;
        return true;
    }
}
