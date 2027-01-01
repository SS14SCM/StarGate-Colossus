using System.Linq;
using Content.Server.Botany.Components;
using Content.Shared._SCM.Botany;
using Content.Shared.Atmos;
using Content.Shared.Chemistry.Reagent;
using Robust.Shared.Prototypes;

namespace Content.Server.Botany.Systems;

public sealed partial class PlantHolderSystem
{
    private Dictionary<string, PlantExperimentRulePrototype[]>? _experimentRules;
    private const int HyperzineStressCycles = 12;
    private const int KillerTomatoStressCycles = 20;

    private PlantExperimentRulePrototype[] Experiments(PlantHolderComponent holder)
    {
        if (holder.Seed?.SpeciesId is not { } species || holder.Dead || holder.Health <= 0f)
            return [];
        _experimentRules ??= _prototype.EnumeratePrototypes<PlantExperimentRulePrototype>()
            .GroupBy(rule => rule.Source.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        return _experimentRules.GetValueOrDefault(species) ?? [];
    }

    private static PlantExperimentProgress State(PlantHolderComponent holder, PlantExperimentRulePrototype rule)
    {
        holder.ExperimentProgress ??= new(StringComparer.Ordinal);
        if (!holder.ExperimentProgress.TryGetValue(rule.ID, out var state))
            holder.ExperimentProgress[rule.ID] = state = new();
        return state;
    }

    private static bool IsTimed(PlantExperimentKind kind) => kind is PlantExperimentKind.Hyperzine or
        PlantExperimentKind.Blood or PlantExperimentKind.Toxin or PlantExperimentKind.Pests or
        PlantExperimentKind.Cold or PlantExperimentKind.Vacuum or PlantExperimentKind.Fire;

    private bool Condition(EntityUid uid, PlantHolderComponent holder, PlantExperimentRulePrototype rule,
        out float current, out float secondary, GasMixture? environment = null)
    {
        current = secondary = 0;
        switch (rule.Kind)
        {
            case PlantExperimentKind.Blood:
                return (current = holder.NutritionLevel) <= rule.Threshold;
            case PlantExperimentKind.Toxin:
                return (current = holder.Toxins) >= rule.Threshold;
            case PlantExperimentKind.Pests:
                return (current = holder.PestLevel) >= rule.Threshold;
            case PlantExperimentKind.Fire:
                var transform = Transform(uid);
                return transform.GridUid is { } grid && transform.ParentUid == grid &&
                       _atmosphere.IsHotspotActive(grid, _transform.GetGridOrMapTilePosition(uid, transform));
        }

        environment ??= _atmosphere.GetContainingMixture(uid, true, false) ?? GasMixture.SpaceGas;
        switch (rule.Kind)
        {
            case PlantExperimentKind.Hyperzine:
                current = environment.Pressure;
                secondary = environment.TotalMoles > 0f
                    ? environment.GetMoles(Gas.NitrousOxide) / environment.TotalMoles : 0f;
                // Lagoon's hyperzine experiment specifically excludes the learned sleep
                // property, not merely a plant that happens to be sleeping at this moment.
                // Other experiments intentionally retain their own independent conditions.
                return holder.Seed?.SelectedDormancy != true &&
                       current >= rule.Threshold && secondary >= rule.SecondaryThreshold;
            case PlantExperimentKind.Cold:
                current = environment.Temperature;
                return environment.TotalMoles > 0f && current <= rule.Threshold;
            case PlantExperimentKind.Vacuum:
                return (current = environment.Pressure) <= rule.Threshold;
            default:
                return false;
        }
    }

    private void ObserveExperiments(EntityUid uid, PlantHolderComponent holder, bool scheduled)
    {
        foreach (var rule in Experiments(holder))
        {
            if (holder.Seed?.MutationPrototypes.Contains(rule.Target) != true)
                continue;
            if (rule.Kind == PlantExperimentKind.Recovery)
            {
                var healing = State(holder, rule);
                healing.Recovery(holder.Health, holder.Seed.EffectiveEndurance, rule.Threshold, rule.SecondaryThreshold);
                if (healing.Recoveries >= rule.Quantity)
                    holder.PendingExperiment ??= rule;
                continue;
            }

            // Existing real hotspot pulse tracking owns fire; toxin must be sampled before scheduled
            // uptake rather than reset by that cycle's own natural toxin consumption.
            if (!IsTimed(rule.Kind) || rule.Kind == PlantExperimentKind.Fire ||
                rule.Kind == PlantExperimentKind.Toxin && !scheduled)
                continue;
            var state = State(holder, rule);
            var active = Condition(uid, holder, rule, out _, out _);
            state.Observe(active, _gameTiming.CurTime);
            if (!active && holder.PendingExperiment == rule)
                holder.PendingExperiment = null;
            if (!state.Elapsed(_gameTiming.CurTime, rule.DurationSeconds))
                continue;
            if (rule.Kind == PlantExperimentKind.Blood)
            {
                if (state.Consumed >= rule.Quantity)
                    holder.PendingExperiment ??= rule;
            }
            else if (scheduled && rule.Kind is not (PlantExperimentKind.Hyperzine or PlantExperimentKind.Pests))
                holder.PendingExperiment ??= rule;
        }
    }

    private void ObserveMetabolizedReagent(EntityUid uid, PlantHolderComponent holder, ReagentQuantity entry, float beforeNutrition)
    {
        foreach (var rule in Experiments(holder))
        {
            if (rule.Kind == PlantExperimentKind.Blood)
            {
                var state = State(holder, rule);
                var eligible = beforeNutrition <= rule.Threshold && holder.NutritionLevel <= rule.Threshold;
                state.Observe(eligible, _gameTiming.CurTime);
                if (!eligible && holder.PendingExperiment == rule)
                    holder.PendingExperiment = null;
                if (eligible && entry.Reagent.Prototype == "Blood")
                    state.Consume(entry.Quantity.Float());
                if (eligible && state.Consumed >= rule.Quantity &&
                    state.Elapsed(_gameTiming.CurTime, rule.DurationSeconds))
                    holder.PendingExperiment ??= rule;
            }
            else if (rule.Kind == PlantExperimentKind.Nothing && entry.Reagent.Prototype == "Nothing")
            {
                var state = State(holder, rule);
                state.Consume(entry.Quantity.Float());
                if (state.Consumed >= rule.Quantity)
                    holder.PendingExperiment ??= rule;
            }
        }
        // Actual damage/healing in a soil pass can arm or complete one recovery.
        ObserveExperiments(uid, holder, false);
    }

    public void OnExperimentalPollination(EntityUid uid, PlantHolderComponent holder, SeedData pollen)
    {
        foreach (var rule in Experiments(holder))
        {
            if (rule.Kind == PlantExperimentKind.Cross &&
                rule.Pollen?.Id == pollen.SpeciesId)
            {
                holder.PendingExperiment = rule;
                CompleteExperiment(uid, holder, false);
                break;
            }
        }
    }

    private bool TryHyperzineStress(EntityUid uid, PlantHolderComponent holder, GasMixture atmosphere,
        bool scheduled, bool sleeping)
    {
        if (!scheduled || sleeping || holder.Seed is not { SelectedDormancy: false } seed)
            return false;
        var rule = Experiments(holder).FirstOrDefault(candidate => candidate.Kind == PlantExperimentKind.Hyperzine);
        if (rule == null || !Condition(uid, holder, rule, out _, out _, atmosphere))
            return false;
        var state = State(holder, rule);
        state.Observe(true, _gameTiming.CurTime);
        state.Stress();
        holder.Health -= PlantExperimentProgress.HyperzineDamage(seed.EffectiveEndurance, seed.EffectiveRecovery);
        if (state.StressCycles >= HyperzineStressCycles &&
            state.Elapsed(_gameTiming.CurTime, rule.DurationSeconds))
            holder.PendingExperiment ??= rule;
        return true;
    }

    private float PestDamage(EntityUid uid, PlantHolderComponent holder, bool scheduled, float normal)
    {
        if (!scheduled)
            return normal;
        var rule = Experiments(holder).FirstOrDefault(candidate => candidate.Kind == PlantExperimentKind.Pests);
        if (rule == null || !Condition(uid, holder, rule, out _, out _))
            return normal;
        var state = State(holder, rule);
        state.Observe(true, _gameTiming.CurTime);
        state.Stress();
        if (state.StressCycles >= KillerTomatoStressCycles &&
            state.Elapsed(_gameTiming.CurTime, rule.DurationSeconds))
            holder.PendingExperiment ??= rule;
        return rule.SecondaryThreshold;
    }

    private void CompleteExperiment(EntityUid uid, PlantHolderComponent holder, bool afterGrowth)
    {
        if (holder.PendingExperiment is not { } rule)
            return;
        // Final environmental stress and toxin damage must run before publishing a mutation.
        if (!afterGrowth && rule.Kind is PlantExperimentKind.Hyperzine or PlantExperimentKind.Toxin or
            PlantExperimentKind.Pests or PlantExperimentKind.Cold or PlantExperimentKind.Vacuum)
            return;
        // Preserve a completed one-shot dose / cross across an actual map pause.
        if (Paused(uid))
            return;
        holder.PendingExperiment = null;
        if (holder.Seed?.MutationPrototypes.Contains(rule.Target) != true || holder.Dead || holder.Health <= 0f ||
            TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid))
            return;
        if (!_prototype.TryIndex<PlantExperimentRulePrototype>(rule.ID, out var current) || !ReferenceEquals(current, rule))
            return;
        if (IsTimed(rule.Kind) && rule.Kind != PlantExperimentKind.Toxin &&
            !Condition(uid, holder, rule, out _, out _))
            return;
        var progress = holder.ExperimentProgress?.GetValueOrDefault(rule.ID);
        if (rule.Kind != PlantExperimentKind.Cross &&
            (progress == null || IsTimed(rule.Kind) && !progress.Elapsed(_gameTiming.CurTime, rule.DurationSeconds) ||
             (rule.Kind is PlantExperimentKind.Blood or PlantExperimentKind.Nothing) && progress.Consumed < rule.Quantity ||
             rule.Kind == PlantExperimentKind.Recovery && progress.Recoveries < rule.Quantity ||
             rule.Kind == PlantExperimentKind.Hyperzine && progress.StressCycles < HyperzineStressCycles ||
             rule.Kind == PlantExperimentKind.Pests && progress.StressCycles < KillerTomatoStressCycles))
            return;
        TryChangeSpecies(uid, rule.Target, holder);
    }

    private void OnExperimentPaused(Entity<PlantHolderComponent> ent, ref EntityPausedEvent args)
    {
        ent.Comp.ExperimentPausedAt = _gameTiming.CurTime;
    }

    private void OnExperimentUnpaused(Entity<PlantHolderComponent> ent, ref EntityUnpausedEvent args)
    {
        ent.Comp.ExperimentPausedAt = null;
        if (ent.Comp.ExperimentProgress is not { } progress)
            return;
        foreach (var state in progress.Values)
            state.OffsetPausedTime(args.PausedTime);
    }

    private static void ClearExperiments(PlantHolderComponent holder)
    {
        holder.ExperimentProgress = null;
        holder.PendingExperiment = null;
        holder.ExperimentPausedAt = null;
    }

    public IReadOnlyList<PlantExperimentReading> GetExperimentReadings(EntityUid uid)
    {
        if (!TryComp<PlantHolderComponent>(uid, out var holder) || holder.Seed is not { } seed || holder.Dead)
            return [];

        var readings = new List<PlantExperimentReading>();
        foreach (var rule in Experiments(holder))
        {
            if (!seed.MutationPrototypes.Contains(rule.Target) || !_prototype.TryIndex(rule.Target, out var target))
                continue;
            // A scan reads progress and atmosphere but never creates, advances or heals state.
            var progress = holder.ExperimentProgress?.GetValueOrDefault(rule.ID);
            var duration = Math.Max(0, (int) Math.Ceiling(rule.DurationSeconds));
            var elapsed = progress?.Started is { } start
                ? (int) Math.Clamp(((holder.ExperimentPausedAt ?? _gameTiming.CurTime) - start).TotalSeconds, 0, duration) : 0;
            if (rule.Kind == PlantExperimentKind.Fire && holder.HeatCulture is { } fire)
                elapsed = (int) Math.Clamp(fire.Duration.TotalSeconds, 0, duration);
            var count = rule.Kind switch
            {
                PlantExperimentKind.Hyperzine or PlantExperimentKind.Pests => progress?.StressCycles ?? 0,
                PlantExperimentKind.Recovery => progress?.Recoveries ?? 0,
                _ => (int) (progress?.Consumed ?? 0),
            };
            var goal = rule.Kind switch
            {
                PlantExperimentKind.Hyperzine => HyperzineStressCycles,
                PlantExperimentKind.Pests => KillerTomatoStressCycles,
                _ => rule.Quantity,
            };
            float current = 0f, secondary = 0f;
            var condition = IsTimed(rule.Kind) && Condition(uid, holder, rule, out current, out secondary);
            if (rule.Kind == PlantExperimentKind.Recovery && seed.EffectiveEndurance > 0f)
                current = holder.Health / seed.EffectiveEndurance;
            string? pollenName = null;
            if (rule.Pollen is { } pollenId && _prototype.TryIndex(pollenId, out var pollen))
                pollenName = pollen.Name;
            float Display(float value, bool fraction = false) => float.IsFinite(value)
                ? MathF.Round(value, fraction ? 3 : 1) : 0f;
            readings.Add(new(target.Name, rule.Kind, elapsed, duration,
                Math.Clamp(count, 0, Math.Max(goal, 0)), Math.Max(goal, 0),
                Display(current, rule.Kind == PlantExperimentKind.Recovery), rule.Threshold,
                Display(secondary, true), rule.SecondaryThreshold, condition, progress?.RecoveryArmed ?? false,
                holder.PendingExperiment == rule, pollenName));
        }
        return readings;
    }
}
