using Content.Server.Botany.Components;
using Content.Server._SCM.Botany; // SCM
using Content.Server._SCM.Stacks; // SCM
using Content.Shared._SCM.Botany.Selection.Effects; // SCM
using Content.Shared.Stacks; // SCM
using Content.Server.Construction;
using Content.Server.Popups;
using Content.Server.Power.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Robust.Shared.Player;
using Robust.Shared.Random;

namespace Content.Server.Botany.Systems;

public sealed partial class SeedExtractorSystem : EntitySystem
{
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private PopupSystem _popupSystem = default!;
    [Dependency] private BotanySystem _botanySystem = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<SeedExtractorComponent, InteractUsingEvent>(OnInteractUsing);
        SubscribeLocalEvent<SeedExtractorComponent, RefreshPartsEvent>(OnRefreshParts);
        SubscribeLocalEvent<SeedExtractorComponent, UpgradeExamineEvent>(OnUpgradeExamine);
    }

    private void OnInteractUsing(EntityUid uid, SeedExtractorComponent seedExtractor, InteractUsingEvent args)
    {
        if (!this.IsPowered(uid, EntityManager))
            return;

        if (!EntityManager.System<SCMFoodFreshnessSystem>().CanUseIngredient(args.Used)) // SCM
            return; // SCM
        if (!TryComp(args.Used, out ProduceComponent? produce)) return;
        if (!_botanySystem.TryGetSeed(produce, out var seed) || seed.Seedless || seed.PermanentlySeedless || seed.SelectedSeedless) // Frontier: add permanently seedless
        {
            _popupSystem.PopupCursor(Loc.GetString("seed-extractor-component-no-seeds", ("name", args.Used)),
                args.User, PopupType.MediumCaution);
            return;
        }

        // SCM-start
        var rolled = (int) _random.NextFloat(seedExtractor.BaseMinSeeds, seedExtractor.BaseMaxSeeds + 1) * seedExtractor.SeedAmountMultiplier;
        if (!SelectorSeedExtractionRules.TryNativeCount(rolled, out var amount))
            return;
        if (seed.GenomeProgress is { } progress &&
            SelectorSeedExtractionRules.TryEvaluate(progress.Map, progress.Map.RoundSeed,
                progress.Map.SpeciesId, progress.Owned, amount, false, out var result))
        {
            if (result.PreventExtraction)
                return;
            amount = result.Count;
        }

        var coords = Transform(uid).Coordinates;
        var sourceWasStack = TryComp<StackComponent>(args.Used, out var stack) && stack.Count > 1;
        var unit = EntityManager.System<UnitStackSystem>().TakeOne(args.Used, coords);
        if (sourceWasStack && unit == args.Used ||
            !EntityManager.System<SCMFoodFreshnessSystem>().CanUseIngredient(unit))
            return;
        _popupSystem.PopupCursor(Loc.GetString("seed-extractor-component-interact-message", ("name", args.Used)),
            args.User, PopupType.Medium);
        QueueDel(unit);
        args.Handled = true;
        // SCM-end

        var packetSeed = seed;
        if (amount > 1)
            packetSeed.Unique = false;

        for (var i = 0; i < amount; i++)
        {
            _botanySystem.SpawnSeedPacket(packetSeed, coords, args.User);
        }
    }

    private void OnRefreshParts(EntityUid uid, SeedExtractorComponent seedExtractor, RefreshPartsEvent args)
    {
        var manipulatorQuality = args.PartRatings[seedExtractor.MachinePartSeedAmount];
        seedExtractor.SeedAmountMultiplier = MathF.Pow(seedExtractor.PartRatingSeedAmountMultiplier, manipulatorQuality - 1);
    }

    private void OnUpgradeExamine(EntityUid uid, SeedExtractorComponent seedExtractor, UpgradeExamineEvent args)
    {
        args.AddPercentageUpgrade("seed-extractor-component-upgrade-seed-yield", seedExtractor.SeedAmountMultiplier);
    }
}
