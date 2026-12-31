using Content.Server.Botany.Components;
using Content.Shared.Atmos;

namespace Content.Server.Botany.Systems;

public sealed partial class PlantHolderSystem
{
    /// <summary>One exchange at the actual environmental cadence, after growth damage and soil uptake.</summary>
    private void ExchangePlantGases(PlantHolderComponent holder, GasMixture environment, bool scheduled, bool sleeping)
    {
        if (!scheduled || holder.Seed is not { } seed || holder.Dead || holder.Health <= 0f)
            return;

        var missing = 0;
        if (!sleeping)
        {
            foreach (var (gas, amount) in seed.ConsumeGasses)
            {
                if (!float.IsFinite(amount) || amount <= 0f)
                    continue;
                if (environment.GetMoles(gas) < amount)
                {
                    missing++;
                    continue;
                }

                environment.AdjustMoles(gas, -amount);
            }
        }

        if (holder.MissingGas != missing)
        {
            holder.MissingGas = missing;
            if (holder.DrawWarnings)
                holder.UpdateSpriteAfterUpdate = true;
        }
        holder.Health -= missing * HydroponicsSpeedMultiplier;

        // A dormant, starved, deficient or lethally injured plant cannot produce one final gas pulse.
        if (sleeping || missing > 0 || holder.Health <= 0f ||
            holder.WaterLevel <= 10f || holder.NutritionLevel <= 5f)
            return;

        var count = seed.ExudeGasses.Count;
        foreach (var (gas, amount) in seed.ExudeGasses)
        {
            var emission = PlantGasMutationRules.Emit(gas, amount, seed.EffectivePotency, count);
            if (emission > 0f)
                environment.AdjustMoles(gas, emission);
        }
    }
}
