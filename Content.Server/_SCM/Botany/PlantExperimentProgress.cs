using Content.Shared.FixedPoint;

namespace Content.Server.Botany.Systems;

/// <summary>Mutable runtime state of a single living specimen, never inherited by its genetics.</summary>
internal sealed class PlantExperimentProgress
{
    public TimeSpan? Started { get; private set; }
    public FixedPoint2 Consumed { get; private set; }
    public int StressCycles { get; private set; }
    public int Recoveries { get; private set; }
    public bool RecoveryArmed { get; private set; }
    private float? _recoveryEndurance;

    public void Observe(bool condition, TimeSpan now)
    {
        if (!condition)
        {
            Started = null;
            Consumed = FixedPoint2.Zero;
            StressCycles = 0;
            return;
        }

        Started ??= now;
    }

    public void OffsetPausedTime(TimeSpan paused)
    {
        if (Started is { } start)
            Started = start + paused;
    }

    // Count actual removed reagent volume, not number of partial-dosage callbacks.
    public void Consume(FixedPoint2 amount) => Consumed += amount;
    public void Stress() => StressCycles++;
    public void Recovery(float health, float endurance, float low, float high)
    {
        if (!float.IsFinite(health) || !float.IsFinite(endurance) || endurance <= 0f)
            return;
        if (_recoveryEndurance is { } old && old != endurance)
            RecoveryArmed = false;
        _recoveryEndurance = endurance;

        var fraction = health / endurance;
        if (fraction < low)
            RecoveryArmed = true;
        else if (RecoveryArmed && fraction > high)
        {
            Recoveries++;
            RecoveryArmed = false;
        }
    }

    public bool Elapsed(TimeSpan now, float seconds) =>
        Started is { } start && now - start >= TimeSpan.FromSeconds(seconds);

    public static float HyperzineDamage(float endurance, float recoveryMultiplier) =>
        MathF.Ceiling(endurance / 12f) + 5f + 4f * MathF.Max(1f, recoveryMultiplier);
}
