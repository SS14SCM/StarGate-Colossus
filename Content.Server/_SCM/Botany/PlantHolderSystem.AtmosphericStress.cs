using Content.Server.Botany.Components;
using Content.Shared.Atmos;

namespace Content.Server.Botany.Systems;

public sealed partial class PlantHolderSystem
{
    // At most seven total health lost to pressure and temperature during one ordinary growth cycle.
    private const float MaximumAtmosphericDamage = 7f;

    private static bool IsAtmosphericStressDue(PlantHolderComponent holder, TimeSpan now)
    {
        if (holder.Seed == null || holder.Dead || holder.CycleDelay <= TimeSpan.Zero)
            return false;

        if (holder.NextAtmosphericStress == default)
            holder.NextAtmosphericStress = holder.LastCycle + holder.CycleDelay;
        if (now < holder.NextAtmosphericStress)
            return false;

        // Preserve the phase across off-beat care; after a pause never charge multiple missed periods.
        var lateTicks = (now - holder.NextAtmosphericStress).Ticks % holder.CycleDelay.Ticks;
        holder.NextAtmosphericStress = now + TimeSpan.FromTicks(holder.CycleDelay.Ticks - lateTicks);
        return true;
    }

    private static void ApplyAtmosphericStress(PlantHolderComponent holder, SeedData seed,
        GasMixture environment, float baseDamage, bool severeDue, bool dormant, bool replacePressureDamage = false)
    {
        var pressure = environment.Pressure;
        var outsidePressure = MathF.Max(seed.LowPressureTolerance - pressure, pressure - seed.HighPressureTolerance);
        var range = seed.EffectiveHeatRange;
        var outsideHeat = MathF.Max(range.Min - environment.Temperature, environment.Temperature - range.Max);
        holder.ImproperPressure = outsidePressure > 0;
        holder.ImproperHeat = outsideHeat > 0;
        if (!holder.ImproperPressure && !holder.ImproperHeat)
            return;

        if (holder.DrawWarnings)
            holder.UpdateSpriteAfterUpdate = true;

        // The schedule and warning flags are still updated while dormant.
        if (dormant)
            return;

        // Tiny deviations and care between exposure checks retain the native random 1–2 HP per violated axis.
        var heatDamage = AtmosphericAxisDamage(outsideHeat, baseDamage, severeDue, 2f, 38f, 2f);
        var pressureDamage = replacePressureDamage ? 0f : AtmosphericAxisDamage(outsidePressure, baseDamage, severeDue, 5f, 70f, 2.25f);
        holder.Health -= MathF.Min(MaximumAtmosphericDamage, heatDamage + pressureDamage);
    }

    private static float AtmosphericAxisDamage(float deviation, float baseDamage, bool severeDue,
        float mild, float span, float maxExtra)
    {
        if (deviation <= 0f)
            return 0f;
        if (!severeDue)
            return baseDamage;

        var severity = Math.Clamp((deviation - mild) / span, 0f, 1f);
        return baseDamage * (1f + maxExtra * severity);
    }
}
