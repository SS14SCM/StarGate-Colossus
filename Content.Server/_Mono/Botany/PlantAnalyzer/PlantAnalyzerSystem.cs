using System.Linq;
using Content.Server.Botany;
using Content.Server.Atmos.EntitySystems; // SCM
using Content.Server._SCM.Botany; // SCM
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems; // SCM
using Content.Shared._SCM.Botany; // SCM
using Content.Shared._SCM.Botany.Selection; // SCM
using Content.Shared._SCM.Botany.Selection.Effects; // SCM
using Content.Shared._Mono.PlantAnalyzer;
using Content.Shared.Atmos;
using Content.Shared.ActionBlocker; // SCM
using Content.Shared.Chemistry.EntitySystems; // SCM
using Content.Shared.Containers.ItemSlots; // SCM
using Content.Shared.GameTicking; // SCM
using Content.Shared.Hands.EntitySystems; // SCM
using Content.Shared.Inventory; // SCM
using Content.Shared.Item; // SCM
using Robust.Shared.Audio; // SCM
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Item.ItemToggle.Components;
using Robust.Server.GameObjects;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Botany.PlantAnalyzer;

public sealed partial class PlantAnalyzerSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private ItemToggleSystem _toggle = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private PlantTrayUiSystem _trayUi = default!; // SCM
    // SCM-start
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private PlantHolderSystem _holders = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private LocalPlantSelectorSystem _selector = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedItemSystem _items = default!;
    [Dependency] private AtmosphereSystem _atmos = default!;

    private static readonly SoundPathSpecifier GeneExtractionSound = new(
        "/Audio/Machines/scan_finish.ogg", AudioParams.Default.WithVolume(-8f));
    // SCM-end

    private Dictionary<string, SeedPrototype>? _species; // SCM: seed species by name

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantAnalyzerComponent, AfterInteractEvent>(OnAfterInteract);
        SubscribeLocalEvent<PlantAnalyzerComponent, PlantAnalyzerDoAfterEvent>(OnDoAfter);
        // SCM-start: only changes to the selector socket matter; hand and storage moves are read-only transitions.
        SubscribeLocalEvent<PlantAnalyzerComponent, EntInsertedIntoContainerMessage>(OnModuleInserted);
        SubscribeLocalEvent<PlantAnalyzerComponent, EntRemovedFromContainerMessage>(OnModuleRemoved);
        SubscribeLocalEvent<PlantHolderComponent, PlantAnalyzerSpeciesChangedEvent>(OnSpeciesChanged);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundCleanup);
        // SCM-end
        SubscribeLocalEvent<PlantAnalyzerComponent, ItemToggledEvent>(OnToggled);
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded); // SCM
        Subs.BuiEvents<PlantAnalyzerComponent>(PlantAnalyzerUiKey.Key, subs =>
        {
            subs.Event<BoundUIClosedEvent>(OnUiClosed);
            subs.Event<PlantGeneMessage>(OnGeneMessage); // SCM
            subs.Event<PlantAnalyzerOpenSelectorMessage>(OnOpenSelector); // SCM
        });
    }

    private void OnAfterInteract(Entity<PlantAnalyzerComponent> ent, ref AfterInteractEvent args)
    {
        if (args.Handled || args.Target is not { } target || !args.CanReach || ent.Comp.DoAfter != null)
            return;

        if (!IsPlantTarget(target))
        {
            args.Handled = _selector.TryFillMounted(ent.Owner, args.User, target); // SCM: use the installed module's reserve
            return;
        }

        var doAfter = new DoAfterArgs(EntityManager, args.User, ent.Comp.Settings.ScanDelay, new PlantAnalyzerDoAfterEvent(), ent, target: target, used: ent)
        {
            NeedHand = true,
            BreakOnDamage = true,
            BreakOnMove = true,
            MovementThreshold = 0.01f
        };
        _doAfter.TryStartDoAfter(doAfter, out ent.Comp.DoAfter);
    }

    // SCM-start: authoritative scan and ordinary gene-bank operations, following Lagoon RC73.
    private void OnDoAfter(Entity<PlantAnalyzerComponent> ent, ref PlantAnalyzerDoAfterEvent args)
    {
        ent.Comp.DoAfter = null;
        if (args.Handled || args.Cancelled || args.Args.Target is not { } target || !ValidTarget(target) ||
            _hands.GetActiveItem(args.User) != ent.Owner || !_blocker.CanInteract(args.User, target) ||
            !_blocker.CanUseHeldEntity(args.User, ent.Owner) || !_interaction.InRangeAndAccessible(args.User, target) ||
            !TryGetSeed(target, out var seed, out var tray))
            return;

        if (ent.Comp.ScanUser is { } old && old != args.User)
        {
            ent.Comp.ScanUser = null;
            _selector.CloseMountedSelector(ent.Owner, old);
            _ui.CloseUi(ent.Owner, PlantAnalyzerUiKey.Key, old);
        }

        ent.Comp.ScanUser = args.User;
        ent.Comp.ScannedEntity = target;
        ent.Comp.ScanOccupantRevision = tray ? Comp<PlantHolderComponent>(target).OccupantRevision : 0;
        ent.Comp.ScanSpecies = seed?.SpeciesId ?? seed?.Name;
        ent.Comp.GeneRevision++;
        ent.Comp.NextUpdate = TimeSpan.Zero;
        _toggle.TryActivate(ent.Owner);

        if (!_ui.IsUiOpen(ent.Owner, PlantAnalyzerUiKey.Key, args.User) &&
            !_ui.TryOpenUi(ent.Owner, PlantAnalyzerUiKey.Key, args.User))
        {
            StopScanning(ent);
            return;
        }

        SendScanState(ent, seed, target, tray);
        // Authoritative feedback even when the predicted seed completion was rolled back.
        _audio.PlayPvs(ent.Comp.ScanningEndSound, args.User);
        args.Handled = true;
    }

    private bool ValidTarget(EntityUid target) => !TerminatingOrDeleted(target) && !EntityManager.IsQueuedForDeletion(target);

    private bool CanReachScan(Entity<PlantAnalyzerComponent> ent, EntityUid user, EntityUid target) =>
        _hands.GetActiveItem(user) == ent.Owner && CanAccessScanTarget(ent, user, target);

    private bool CanAccessScanTarget(Entity<PlantAnalyzerComponent> ent, EntityUid user, EntityUid target) =>
        _toggle.IsActivated(ent.Owner) && _interaction.InRangeAndAccessible(user, target, ent.Comp.MaxScanRange) &&
        _blocker.CanInteract(user, target) && _blocker.CanUseHeldEntity(user, ent.Owner);

    private bool CanObserveScan(Entity<PlantAnalyzerComponent> ent, EntityUid user, EntityUid target)
    {
        if (!CanAccessScanTarget(ent, user, target) || !_interaction.InRangeAndAccessible(user, ent.Owner))
            return false;
        var carried = _inventory.GetHandOrInventoryEntities(user);
        var item = ent.Owner;
        while (!carried.Contains(item))
        {
            if (!_containers.TryGetContainingContainer((item, null, null), out var container) ||
                !_interaction.CanAccessViaStorage(user, item, container))
                return false;
            item = container.Owner;
        }
        return true;
    }

    private void OnUiClosed(Entity<PlantAnalyzerComponent> ent, ref BoundUIClosedEvent args)
    {
        if (ent.Comp.ScanUser != args.Actor)
            return;
        StopScanning(ent);
    }

    private void OnToggled(Entity<PlantAnalyzerComponent> ent, ref ItemToggledEvent args)
    {
        if (!args.Activated && ent.Comp.ScanUser != null)
            StopScanning(ent);
    }

    private void StopScanning(Entity<PlantAnalyzerComponent> ent)
    {
        var user = ent.Comp.ScanUser;
        ent.Comp.ScanUser = null;
        ent.Comp.ScannedEntity = null;
        ent.Comp.ScanSpecies = null;
        ent.Comp.GeneRevision++;
        if (ent.Comp.DoAfter is { } pending)
        {
            ent.Comp.DoAfter = null;
            _doAfter.Cancel(pending);
        }
        if (user is { } actor)
            _selector.CloseMountedSelector(ent.Owner, actor);
        _ui.CloseUi(ent.Owner, PlantAnalyzerUiKey.Key);
        _ui.SetUiState(ent.Owner, PlantAnalyzerUiKey.Key, null);
        _toggle.TryDeactivate(ent.Owner);
    }

    private void MakeStale(Entity<PlantAnalyzerComponent> ent)
    {
        if (ent.Comp.ScanUser is { } actor && _ui.IsUiOpen(ent.Owner, PlantSelectorUiKey.Key, actor))
            _selector.CloseMountedSelector(ent.Owner, actor);
        if (!_ui.TryGetUiState<PlantAnalyzerScannedSeedPlantInformation>(ent.Owner, PlantAnalyzerUiKey.Key, out var previous))
        {
            StopScanning(ent);
            return;
        }
        if (!previous.IsStale)
            _ui.SetUiState(ent.Owner, PlantAnalyzerUiKey.Key, previous.ReadOnlyCopy(++ent.Comp.GeneRevision));
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<PlantAnalyzerComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            if (comp.ScannedEntity is not { } target || comp.ScanUser is not { } user || _timing.CurTime < comp.NextUpdate)
                continue;
            comp.NextUpdate = _timing.CurTime + TimeSpan.FromSeconds(0.25);
            if (!_ui.IsUiOpen(uid, PlantAnalyzerUiKey.Key, user))
            {
                StopScanning((uid, comp));
                continue;
            }
            if (!ValidTarget(target) || !TryGetSeed(target, out var seed, out var tray) ||
                !CanReachScan((uid, comp), user, target) && !CanObserveScan((uid, comp), user, target))
            {
                MakeStale((uid, comp));
                continue;
            }
            if (tray && TryComp<PlantHolderComponent>(target, out var holder) &&
                holder.OccupantRevision != comp.ScanOccupantRevision && !holder.Dead)
            {
                // A new physical planting never inherits the previous scan or permissions.
                MakeStale((uid, comp));
                continue;
            }
            if ((seed?.SpeciesId ?? seed?.Name) != comp.ScanSpecies)
            {
                // Unannounced target replacement is not an authorized species-change transaction.
                MakeStale((uid, comp));
                continue;
            }
            if (!CanReachScan((uid, comp), user, target) && _ui.IsUiOpen(uid, PlantSelectorUiKey.Key, user))
                _selector.CloseMountedSelector(uid, user);
            SendScanState((uid, comp), seed, target, tray);
        }
    }

    private bool IsPlantTarget(EntityUid target) => HasComp<SeedComponent>(target) || HasComp<ProduceComponent>(target) ||
        TryComp<PlantHolderComponent>(target, out var holder) && holder.Seed != null;

    private bool TryGetSeed(EntityUid target, out SeedData? seed, out bool tray)
    {
        tray = false;
        if (TryComp<SeedComponent>(target, out var packet))
            return _botany.TryGetSeed(packet, out seed);
        if (TryComp<PlantHolderComponent>(target, out var holder) && holder.Seed != null)
        {
            seed = holder.Seed;
            tray = true;
            return true;
        }
        if (TryComp<ProduceComponent>(target, out var produce))
        {
            // Spawned or seedless food can still expose its actual composition.
            _botany.TryGetSeed(produce, out seed);
            return true;
        }
        seed = null;
        return false;
    }

    private bool IsEditableSpecimen(PlantAnalyzerComponent analyzer, EntityUid target, SeedData? seed, bool tray) =>
        seed is { Immutable: false } && ValidTarget(target) && analyzer.ScannedEntity == target &&
        (HasComp<SeedComponent>(target) || tray && TryComp<PlantHolderComponent>(target, out var holder) &&
            !holder.Dead && holder.Health > 0 && holder.OccupantRevision == analyzer.ScanOccupantRevision);

    private static Dictionary<PlantGene, float> ReadGenes(SeedData seed)
    {
        // Read raw genes: selector projections and species-bound chemistry never enter the bank.
        var genes = new Dictionary<PlantGene, float>
        {
            [PlantGene.Endurance] = seed.Endurance,
            [PlantGene.Lifespan] = seed.Lifespan,
            [PlantGene.Maturation] = seed.Maturation,
            [PlantGene.Production] = seed.Production,
            [PlantGene.Potency] = seed.Potency,
            [PlantGene.WaterConsumption] = seed.WaterConsumption,
            [PlantGene.NutrientConsumption] = seed.NutrientConsumption,
            [PlantGene.LowHeatTolerance] = MathF.Max(0, seed.IdealHeat - seed.HeatTolerance),
            [PlantGene.HighHeatTolerance] = seed.IdealHeat + seed.HeatTolerance,
            [PlantGene.LowPressureTolerance] = seed.LowPressureTolerance,
            [PlantGene.HighPressureTolerance] = seed.HighPressureTolerance,
            [PlantGene.PestTolerance] = seed.PestTolerance,
            [PlantGene.WeedTolerance] = seed.WeedTolerance,
            [PlantGene.ToxinsTolerance] = seed.ToxinsTolerance,
        };
        // Bank samples are floats. Never copy a different, rounded integer from an exotic/admin genotype.
        var bankYield = (float) seed.Yield;
        if ((double) bankYield == seed.Yield)
            genes[PlantGene.Yield] = seed.Yield;
        return genes;
    }

    private PlantGene[] ReadExtracted(EntityUid target, PlantHolderComponent holder, SeedData seed)
    {
        return TryComp<AnalyzerGeneExtractionComponent>(target, out var donor) &&
            donor.OccupantRevision == holder.OccupantRevision && donor.Species == (seed.SpeciesId ?? seed.Name)
            ? donor.Extracted.OrderBy(gene => gene).ToArray() : Array.Empty<PlantGene>();
    }

    private AnalyzerGeneExtractionComponent ExtractionRecord(EntityUid target, PlantHolderComponent holder, SeedData seed)
    {
        var record = EnsureComp<AnalyzerGeneExtractionComponent>(target);
        var species = seed.SpeciesId ?? seed.Name;
        if (record.OccupantRevision != holder.OccupantRevision || record.Species != species)
        {
            record.Extracted.Clear();
            record.OccupantRevision = holder.OccupantRevision;
            record.Species = species;
        }
        return record;
    }

    private bool TryValidateGeneRequest(Entity<PlantAnalyzerComponent> ent, EntityUid actor, NetEntity quotedTarget,
        uint revision, out EntityUid target, out SeedData seed, out bool tray,
        out PlantAnalyzerScannedSeedPlantInformation preview)
    {
        target = default;
        seed = default!;
        tray = false;
        preview = default!;
        if (ent.Comp.ScanUser != actor || ent.Comp.GeneRevision != revision ||
            ent.Comp.ScannedEntity is not { } scanned || !ValidTarget(scanned) || GetNetEntity(scanned) != quotedTarget ||
            !_ui.IsUiOpen(ent.Owner, PlantAnalyzerUiKey.Key, actor) || !CanReachScan(ent, actor, scanned) ||
            !TryGetSeed(scanned, out var raw, out tray) || raw == null || !IsEditableSpecimen(ent.Comp, scanned, raw, tray) ||
            (raw.SpeciesId ?? raw.Name) != ent.Comp.ScanSpecies ||
            !_ui.TryGetUiState<PlantAnalyzerScannedSeedPlantInformation>(ent.Owner, PlantAnalyzerUiKey.Key, out var current) ||
            current.TargetEntity != quotedTarget || !current.CanEdit || current.IsStale || current.IsSeed == tray)
            return false;
        target = scanned;
        seed = raw;
        preview = current;
        return true;
    }

    private void OnGeneMessage(Entity<PlantAnalyzerComponent> ent, ref PlantGeneMessage args)
    {
        if (!TryValidateGeneRequest(ent, args.Actor, args.Target, args.Revision, out var target, out var seed, out var tray, out var preview))
            return;
        var bank = ent.Comp.Bank;
        var gene = args.Gene;
        var requested = args.Value;
        if (args.Action == PlantGeneAction.Clear)
        {
            var index = bank.FindIndex(sample => sample.Gene == gene && sample.Value == requested);
            if (index < 0)
                return;
            AnalyzerGeneSample.SpendOne(bank, index);
        }
        else
        {
            var genes = ReadGenes(seed);
            if (!genes.TryGetValue(gene, out var current) || !preview.Genes.TryGetValue(gene, out var shown) || current != shown)
            {
                SendScanState(ent, seed, target, tray);
                return;
            }
            if (args.Action == PlantGeneAction.Capture)
            {
                AnalyzerGeneExtractionComponent? donor = null;
                if (tray)
                {
                    donor = ExtractionRecord(target, Comp<PlantHolderComponent>(target), seed);
                    if (donor.Extracted.Contains(gene))
                        return;
                }
                if (!AnalyzerGeneSample.TryCapture(bank, gene, current))
                    return;
                donor?.Extracted.Add(gene);
                if (!tray)
                {
                    var last = preview.ReadOnlyCopy(++ent.Comp.GeneRevision);
                    last.Bank = bank.ToArray();
                    ent.Comp.ScannedEntity = null;
                    _selector.CloseMountedSelector(ent.Owner, args.Actor);
                    _ui.SetUiState(ent.Owner, PlantAnalyzerUiKey.Key, last);
                    QueueDel(target); // Colossus seed packets are individual entities.
                    PlayExtractionSound(ent.Owner, args.Actor);
                    return;
                }
                PlayExtractionSound(ent.Owner, args.Actor);
            }
            else if (args.Action == PlantGeneAction.Apply)
            {
                var index = bank.FindIndex(sample => sample.Gene == gene && sample.Value == requested);
                if (index < 0 || !bank[index].CanApply(genes))
                    return;
                // Both targets own a new snapshot. Never mutate the prototype, issued pollen or another packet.
                var clone = seed.Clone();
                WriteGene(clone, bank[index]);
                if (tray)
                {
                    var holder = Comp<PlantHolderComponent>(target);
                    holder.Seed = clone;
                    if (gene == PlantGene.Endurance)
                        _holders.CheckLevelSanity(target, holder);
                    holder.UpdateSpriteAfterUpdate = true; // do not force an extra plant metabolism tick
                }
                else
                    Comp<SeedComponent>(target).Seed = clone;
                seed = clone;
                AnalyzerGeneSample.SpendOne(bank, index);
            }
            else
                return;
        }
        ent.Comp.GeneRevision++;
        SendScanState(ent, seed, target, tray);
    }

    private static void WriteGene(SeedData seed, AnalyzerGeneSample sample)
    {
        switch (sample.Gene)
        {
            case PlantGene.Endurance: seed.Endurance = sample.Value; break;
            case PlantGene.Yield: seed.Yield = (int) sample.Value; break;
            case PlantGene.Lifespan: seed.Lifespan = sample.Value; break;
            case PlantGene.Maturation: seed.Maturation = sample.Value; break;
            case PlantGene.Production: seed.Production = sample.Value; break;
            case PlantGene.Potency: seed.Potency = sample.Value; break;
            case PlantGene.WaterConsumption: seed.WaterConsumption = sample.Value; break;
            case PlantGene.NutrientConsumption: seed.NutrientConsumption = sample.Value; break;
            case PlantGene.LowPressureTolerance: seed.LowPressureTolerance = sample.Value; break;
            case PlantGene.HighPressureTolerance: seed.HighPressureTolerance = sample.Value; break;
            case PlantGene.PestTolerance: seed.PestTolerance = sample.Value; break;
            case PlantGene.WeedTolerance: seed.WeedTolerance = sample.Value; break;
            case PlantGene.ToxinsTolerance: seed.ToxinsTolerance = sample.Value; break;
            case PlantGene.LowHeatTolerance:
            case PlantGene.HighHeatTolerance:
                // Native temperature genes store a centre and radius; the bank exposes independent bounds in kelvin.
                var low = sample.Gene == PlantGene.LowHeatTolerance ? sample.Value : MathF.Max(0, seed.IdealHeat - seed.HeatTolerance);
                var high = sample.Gene == PlantGene.HighHeatTolerance ? sample.Value : seed.IdealHeat + seed.HeatTolerance;
                seed.IdealHeat = (float) (((double) high + low) / 2);
                seed.HeatTolerance = (float) (((double) high - low) / 2);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(sample));
        }
    }

    private void PlayExtractionSound(EntityUid analyzer, EntityUid actor)
    {
        try
        {
            _audio.PlayEntity(GeneExtractionSound, actor, analyzer);
        }
        catch (Exception e)
        {
            Log.Warning($"Gene extraction feedback unavailable: {e}");
        }
    }

    public bool TryGetMountedSelector(EntityUid analyzer, out EntityUid selector)
    {
        if (_slots.TryGetSlot(analyzer, PlantAnalyzerSelectorSocket.SlotId, out var slot) &&
            slot.Item is { } module && HasComp<LocalPlantSelectorComponent>(module))
        {
            selector = module;
            return true;
        }
        selector = default;
        return false;
    }

    private void OnOpenSelector(Entity<PlantAnalyzerComponent> ent, ref PlantAnalyzerOpenSelectorMessage args)
    {
        if (TryValidateGeneRequest(ent, args.Actor, args.Target, args.Revision, out var target, out _, out _, out var preview) &&
            preview.CanOpenSelector && TryGetMountedSelector(ent.Owner, out var selector))
            _selector.TryOpenFromAnalyzer(selector, ent.Owner, args.Actor, target);
    }

    private void OnModuleInserted(Entity<PlantAnalyzerComponent> ent, ref EntInsertedIntoContainerMessage args)
    {
        if (args.Container.ID != PlantAnalyzerSelectorSocket.SlotId)
            return;
        UpdateMountVisuals(ent.Owner, true);
        ent.Comp.GeneRevision++; // A click for the previously installed module is obsolete.
        ent.Comp.NextUpdate = TimeSpan.Zero;
    }

    private void OnModuleRemoved(Entity<PlantAnalyzerComponent> ent, ref EntRemovedFromContainerMessage args)
    {
        if (args.Container.ID != PlantAnalyzerSelectorSocket.SlotId)
            return;
        UpdateMountVisuals(ent.Owner, false);
        ent.Comp.GeneRevision++;
        if (ent.Comp.ScanUser is { } actor)
            _selector.CloseMountedSelector(ent.Owner, actor);
        ent.Comp.NextUpdate = TimeSpan.Zero;
    }

    private void UpdateMountVisuals(EntityUid analyzer, bool mounted)
    {
        _appearance.SetData(analyzer, PlantAnalyzerMountVisuals.Installed, mounted);
        _items.SetHeldPrefix(analyzer, mounted ? "mounted" : null);
    }

    public void RefreshAfterSelectorCommit(EntityUid analyzer, EntityUid actor, EntityUid target)
    {
        if (!TryComp<PlantAnalyzerComponent>(analyzer, out var comp) || comp.ScanUser != actor || comp.ScannedEntity != target ||
            !_ui.IsUiOpen(analyzer, PlantAnalyzerUiKey.Key, actor) || !CanReachScan((analyzer, comp), actor, target) ||
            !TryGetSeed(target, out var seed, out var tray))
            return;
        comp.ScanOccupantRevision = tray ? Comp<PlantHolderComponent>(target).OccupantRevision : 0;
        comp.ScanSpecies = seed?.SpeciesId ?? seed?.Name;
        comp.GeneRevision++;
        SendScanState((analyzer, comp), seed, target, tray);
    }

    private void OnSpeciesChanged(Entity<PlantHolderComponent> ent, ref PlantAnalyzerSpeciesChangedEvent args)
    {
        var query = EntityQueryEnumerator<PlantAnalyzerComponent>();
        while (query.MoveNext(out var uid, out var analyzer))
        {
            if (analyzer.ScannedEntity != ent.Owner || analyzer.ScanOccupantRevision != args.PreviousOccupantRevision ||
                analyzer.ScanUser is not { } user || !CanReachScan((uid, analyzer), user, ent.Owner) &&
                !CanObserveScan((uid, analyzer), user, ent.Owner))
                continue;
            analyzer.ScanOccupantRevision = ent.Comp.OccupantRevision;
            analyzer.ScanSpecies = ent.Comp.Seed?.SpeciesId ?? ent.Comp.Seed?.Name;
            analyzer.GeneRevision++;
            // Paid selector transitions immediately retarget their own mounted session;
            // ordinary species changes invalidate it through the selector's occupant checks.
            SendScanState((uid, analyzer), ent.Comp.Seed, ent.Owner, true);
        }
    }

    private void OnRoundCleanup(RoundRestartCleanupEvent args)
    {
        var analyzers = AllEntityQuery<PlantAnalyzerComponent>();
        while (analyzers.MoveNext(out var uid, out var analyzer))
        {
            analyzer.Bank.Clear();
            StopScanning((uid, analyzer));
        }
        foreach (var record in EntityQuery<AnalyzerGeneExtractionComponent>(true))
            record.Extracted.Clear();
    }
    // SCM-end

    // SCM-start: data for the analyzer window ported from space-wizards
    private void SendScanState(Entity<PlantAnalyzerComponent> ent, SeedData? seed, EntityUid target, bool tray)
    {
        var produce = HasComp<ProduceComponent>(target);
        var state = seed == null ? new PlantAnalyzerScannedSeedPlantInformation
        {
            TargetEntity = GetNetEntity(target),
            ProductPrototype = MetaData(target).EntityPrototype?.ID,
        } : new PlantAnalyzerScannedSeedPlantInformation
        {
            TargetEntity = GetNetEntity(target),
            IsTray = tray,
            SeedName = seed.DisplayName,
            ProductPrototype = seed.ProductPrototypes.Count > 0 ? seed.ProductPrototypes[0].Id : null,
            HarvestType = seed.EffectiveHarvestRepeat switch // SCM
            {
                HarvestType.Repeat => AnalyzerHarvestType.Repeat,
                HarvestType.NoRepeat => AnalyzerHarvestType.NoRepeat,
                HarvestType.SelfHarvest => AnalyzerHarvestType.SelfHarvest,
                _ => AnalyzerHarvestType.Unknown
            },
            GrowthStages = seed.GrowthStages,
            Endurance = seed.EffectiveEndurance, // SCM
            Yield = seed.EffectiveYield, // SCM
            Lifespan = seed.EffectiveLifespan, // SCM
            Maturation = seed.EffectiveMaturation, // SCM
            Production = seed.EffectiveProduction, // SCM
            Potency = seed.EffectivePotency, // SCM
            IdealHeat = (seed.EffectiveHeatRange.Min + seed.EffectiveHeatRange.Max) / 2f, // SCM
            HeatTolerance = (seed.EffectiveHeatRange.Max - seed.EffectiveHeatRange.Min) / 2f, // SCM
            LowPressureTolerance = seed.LowPressureTolerance,
            HighPressureTolerance = seed.HighPressureTolerance,
            IdealLight = seed.IdealLight,
            LightTolerance = seed.LightTolerance,
            ToxinsTolerance = seed.EffectiveToxinsTolerance, // SCM
            WaterConsumption = seed.EffectiveWaterConsumption * PlantHolderSystem.HydroponicsConsumptionMultiplier, // SCM
            NutrientConsumption = seed.EffectiveNutrientConsumption, // SCM
            ConsumeGases = new Dictionary<Gas, float>(seed.ConsumeGasses),
            ExudeGases = seed.ExudeGasses.ToDictionary(entry => entry.Key,
                entry => PlantGasMutationRules.Emit(entry.Key, entry.Value, seed.EffectivePotency, seed.ExudeGasses.Count)), // SCM
            Mutations = GetMutationFlags(seed),
            Speciation = seed.MutationPrototypes
                .Select(id => _prototypeManager.TryIndex<SeedPrototype>(id, out var prototype) ? prototype.DisplayName : null)
                .Where(name => name != null)
                .Cast<string>()
                .ToArray(),
        };

        state.IsSeed = HasComp<SeedComponent>(target);
        state.IsProduce = produce;
        state.HasPlantData = seed != null;
        state.IsStale = false;
        state.GeneRevision = ent.Comp.GeneRevision;
        state.Bank = ent.Comp.Bank.ToArray();
        var editable = IsEditableSpecimen(ent.Comp, target, seed, tray);
        if (editable && seed != null)
        {
            state.Genes = ReadGenes(seed);
            state.CanEdit = ent.Comp.ScanUser is { } actor && CanReachScan(ent, actor, target);
            state.CanOpenSelector = state.CanEdit && TryGetMountedSelector(ent.Owner, out _);
            if (tray && TryComp<PlantHolderComponent>(target, out var specimen))
                state.ExtractedGenes = ReadExtracted(target, specimen, seed);
        }

        // For fruit use its real current solution, not a second theoretical harvest recipe.
        if (TryComp<ProduceComponent>(target, out var crop))
        {
            if (_solutions.TryGetSolution(target, crop.SolutionName, out _, out var solution))
                foreach (var group in solution.Contents.GroupBy(entry => entry.Reagent.Prototype.Id))
                    state.Chemicals.Add(new BotanyReagentEntry(group.Key, group.Sum(entry => entry.Quantity.Float())));
        }
        else if (seed != null)
        {
            int? priorHarvests = null;
            bool? moderateToxins = null;
            if (tray && TryComp<PlantHolderComponent>(target, out var growing))
            {
                priorHarvests = growing.SelectionHarvests;
                moderateToxins = SelectorStressRules.IsModerate(growing.Harvest ? growing.Toxins : null,
                    seed.EffectiveToxinsTolerance);
            }
            // Same batch context as real harvest; a not-yet-ripe specimen cannot promise a stress bonus.
            foreach (var (reagent, amount) in BotanySystem.GetProduceChemistry(seed, priorHarvests, moderateToxins))
                state.Chemicals.Add(new BotanyReagentEntry(reagent, amount.Float()));
        }

        if (seed != null && FindSpecies(seed) is { } species)
        {
            state.HasBase = true;
            state.BaseEndurance = species.Endurance;
            state.BaseYield = species.Yield;
            state.BaseLifespan = species.Lifespan;
            state.BaseMaturation = species.Maturation;
            state.BaseProduction = species.Production;
            state.BasePotency = species.Potency;
        }

        if (tray && TryComp<PlantHolderComponent>(target, out var holder))
        {
            state.Age = holder.Age;
            state.GrowthStage = PlantHolderSystem.GetSelectionGrowthStage(holder); // SCM
            state.Health = holder.Health;
            state.Dead = holder.Dead;
            state.IsDormant = holder.SelectionDormant;
            state.GasExchangeBlocked = holder.Dead || holder.SelectionDormant || holder.Health <= 0f ||
                holder.MissingGas > 0 || holder.WaterLevel <= 10f || holder.NutritionLevel <= 5f;
            state.ReadyForHarvest = holder.Harvest && !holder.SelectionDormant;
            // PlantHolderSystem marks the harvest once the age is past both the production time and the last harvest.
            // SCM-start
            state.NextHarvestAge = PlantHolderSystem.PredictNextHarvestAge(holder);
            // SCM-end
            state.MutationLevel = holder.MutationLevel;
            state.MutationMod = holder.MutationMod;
            if (!holder.Dead && holder.Health > 0)
                state.Experiments = _holders.GetExperimentReadings(target).ToArray(); // SCM: actual observed experiment progress.
            ReadWarnings(target, holder, seed!, state);
        }

        // A fresh raw reading or editability change invalidates queued gene clicks, even if the phenotype is unchanged.
        if (_ui.TryGetUiState<PlantAnalyzerScannedSeedPlantInformation>(ent.Owner, PlantAnalyzerUiKey.Key, out var previous) &&
            previous.GeneRevision == state.GeneRevision && (previous.IsStale || previous.CanEdit != state.CanEdit ||
            previous.CanOpenSelector != state.CanOpenSelector || !BotanyUiEquality.SameItems(previous.Genes, state.Genes) ||
            !BotanyUiEquality.SameItems(previous.ExtractedGenes, state.ExtractedGenes)))
            state.GeneRevision = ++ent.Comp.GeneRevision;
        _ui.SetUiState(ent.Owner, PlantAnalyzerUiKey.Key, state);
    }

    // SCM-start: numerically explain the actual local environment instead of reporting a generic red warning.
    private void ReadWarnings(EntityUid target, PlantHolderComponent holder, SeedData seed,
        PlantAnalyzerScannedSeedPlantInformation state)
    {
        var warnings = _trayUi.GetPlantWarnings(holder);
        if (holder.Dead)
        {
            state.Warnings = warnings.ToArray();
            return;
        }
        // The stock tray warning booleans describe a previous update. Numeric readings below are the current
        // scan snapshot; if the condition has recovered, do not claim a historical reading was current.
        warnings.RemoveAll(kind => kind is "botany-ui-warning-heat" or "botany-ui-warning-pressure" or
            "botany-ui-warning-light" or "botany-ui-warning-toxins" or "botany-ui-warning-weeds" or "botany-ui-warning-pests");
        var readings = new List<AnalyzerWarningReading>();
        var environment = _atmos.GetContainingMixture(target, true, true) ?? GasMixture.SpaceGas;
        var range = seed.EffectiveHeatRange;
        if (environment.Temperature < range.Min)
            readings.Add(new(AnalyzerWarningKind.Cold, environment.Temperature, range.Min));
        else if (environment.Temperature > range.Max)
            readings.Add(new(AnalyzerWarningKind.Hot, environment.Temperature, range.Max));
        else if (holder.ImproperHeat)
            warnings.Add("scm-analyzer-previous-heat");
        if (environment.Pressure < seed.LowPressureTolerance)
            readings.Add(new(AnalyzerWarningKind.LowPressure, environment.Pressure, seed.LowPressureTolerance));
        else if (environment.Pressure > seed.HighPressureTolerance)
            readings.Add(new(AnalyzerWarningKind.HighPressure, environment.Pressure, seed.HighPressureTolerance));
        else if (holder.ImproperPressure)
            warnings.Add("scm-analyzer-previous-pressure");
        if (holder.Toxins > seed.EffectiveToxinsTolerance)
            readings.Add(new(AnalyzerWarningKind.Toxins, holder.Toxins, seed.EffectiveToxinsTolerance));
        if (holder.WeedLevel > 0 && holder.WeedLevel >= seed.WeedTolerance)
            readings.Add(new(AnalyzerWarningKind.Weeds, holder.WeedLevel, seed.WeedTolerance));
        if (holder.PestLevel > seed.PestTolerance)
            readings.Add(new(AnalyzerWarningKind.Pests, holder.PestLevel, seed.PestTolerance));
        if (holder.WaterLevel <= 15f)
            warnings.Add("scm-analyzer-low-water");
        if (holder.NutritionLevel <= 8f)
            warnings.Add("scm-analyzer-low-nutrients");
        state.Warnings = warnings.ToArray();
        state.WarningReadings = readings.ToArray();
    }
    // SCM-end

    /// <summary>
    /// The unchanged species of a seed: mutated and cloned seeds keep the species name.
    /// </summary>
    private SeedPrototype? FindSpecies(SeedData seed)
    {
        if (seed is SeedPrototype prototype)
            return prototype;
        if (seed.SpeciesId is { } id && _prototypeManager.TryIndex<SeedPrototype>(id, out var identified))
            return identified; // SCM

        if (_species == null)
        {
            _species = new Dictionary<string, SeedPrototype>();
            foreach (var species in _prototypeManager.EnumeratePrototypes<SeedPrototype>())
                _species.TryAdd(species.Name, species);
        }

        return _species.GetValueOrDefault(seed.Name);
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<SeedPrototype>())
            _species = null;
    }

    private static MutationFlags GetMutationFlags(SeedData seed)
    {
        var flags = MutationFlags.None;
        if (seed.TurnIntoKudzu) flags |= MutationFlags.TurnIntoKudzu;
        if (seed.Seedless || seed.PermanentlySeedless || seed.SelectedSeedless) flags |= MutationFlags.Seedless;
        if (seed.Ligneous) flags |= MutationFlags.Ligneous;
        if (seed.CanScream) flags |= MutationFlags.CanScream;
        if (!seed.Viable) flags |= MutationFlags.Unviable;
        return flags;
    }
    // SCM-end
}
