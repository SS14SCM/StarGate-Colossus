using Content.Server.Construction;
using Content.Server.Administration.Logs;
using Content.Server.Fluids.EntitySystems;
using Content.Server.Ghost;
using Content.Server.Popups;
using Content.Shared.Repairable;
using Content.Server.Wires;
using Content.Shared.Body.Systems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Database;
using Content.Shared.Destructible;
using Content.Shared.Emag.Components;
using Content.Shared.IdentityManagement;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Materials;
using Content.Shared.Mind;
using Content.Shared.Nutrition.EntitySystems;
using Content.Shared.Power;
using Content.Shared.Stacks; // SCM
using Robust.Server.GameObjects;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using System.Linq;

namespace Content.Server.Materials;

/// <inheritdoc/>
public sealed partial class MaterialReclaimerSystem : SharedMaterialReclaimerSystem
{
    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private AppearanceSystem _appearance = default!;
    [Dependency] private GhostSystem _ghostSystem = default!;
    [Dependency] private MaterialStorageSystem _materialStorage = default!;
    [Dependency] private OpenableSystem _openable = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private SharedSolutionContainerSystem _solutionContainer = default!;
    [Dependency] private SharedBodySystem _body = default!; //bobby
    [Dependency] private PuddleSystem _puddle = default!;
    [Dependency] private SharedMindSystem _mind = default!;
    [Dependency] private Content.Server._SCM.Botany.SCMFoodFreshnessSystem _freshness = default!; // SCM
    [Dependency] private IAdminLogManager _adminLogger = default!;

    /// <inheritdoc/>
    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<MaterialReclaimerComponent, RefreshPartsEvent>(OnRefreshParts); // Frontier: machine components
        SubscribeLocalEvent<MaterialReclaimerComponent, UpgradeExamineEvent>(OnUpgradeExamine); // Frontier: machine components
        SubscribeLocalEvent<MaterialReclaimerComponent, PowerChangedEvent>(OnPowerChanged);
        SubscribeLocalEvent<MaterialReclaimerComponent, InteractUsingEvent>(OnInteractUsing,
            before: [typeof(WiresSystem), typeof(SolutionTransferSystem)]);
        SubscribeLocalEvent<MaterialReclaimerComponent, SuicideByEnvironmentEvent>(OnSuicideByEnvironment);
        SubscribeLocalEvent<ActiveMaterialReclaimerComponent, PowerChangedEvent>(OnActivePowerChanged);

        SubscribeLocalEvent<MaterialReclaimerComponent, BreakageEventArgs>(OnBreakage);
        SubscribeLocalEvent<MaterialReclaimerComponent, RepairedEvent>(OnRepaired);
    }

    private void OnUpgradeExamine(Entity<MaterialReclaimerComponent> entity, ref UpgradeExamineEvent args)
    {
        args.AddPercentageUpgrade(Loc.GetString("material-reclaimer-upgrade-process-rate"), entity.Comp.MaterialProcessRate / entity.Comp.BaseMaterialProcessRate);
    }

    private void OnRefreshParts(Entity<MaterialReclaimerComponent> entity, ref RefreshPartsEvent args)
    {
        var rating = args.PartRatings[entity.Comp.MachinePartProcessRate] - 1;
        entity.Comp.MaterialProcessRate = entity.Comp.BaseMaterialProcessRate * MathF.Pow(entity.Comp.PartRatingProcessRateMultiplier, rating);
        Dirty(entity);
    }

    private void OnPowerChanged(Entity<MaterialReclaimerComponent> entity, ref PowerChangedEvent args)
    {
        entity.Comp.Powered = args.Powered;
        UpdateAmbience(entity.Owner, entity.Comp); // SCM
        Dirty(entity);
    }

    private void OnInteractUsing(Entity<MaterialReclaimerComponent> entity, ref InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        // Consume a refused click so the used tool cannot instead siphon the machine's output.
        if (GetReclaimBlocker(args.Used) is { } reason)
        {
            _popup.PopupEntity(Loc.GetString(reason), entity.Owner, args.User);
            args.Handled = true;
            return;
        }

        // if we're trying to get a solution out of the reclaimer, don't destroy it
        // if (_solutionContainer.TryGetSolution(entity.Owner, entity.Comp.SolutionContainerId, out _, out var outputSolution) && outputSolution.Contents.Any()) // Frontier: previous implementation
        if (_solutionContainer.TryGetSolution(entity.Owner, entity.Comp.SolutionContainerId, out _, out var outputSolution)) // Frontier: do not trash solution containers if the reclaimer is empty
        {
            if (TryComp<SolutionContainerManagerComponent>(args.Used, out var managerComponent) &&
                _solutionContainer.EnumerateSolutions((args.Used, managerComponent)).Any(s => s.Solution.Comp.Solution.AvailableVolume > 0))
            {
                if (_openable.IsClosed(args.Used))
                    return;

                if (TryComp<SolutionTransferComponent>(args.Used, out var transfer) &&
                    transfer.CanReceive)
                    return;
            }
        }

        args.Handled = TryStartProcessItem(entity.Owner, args.Used, entity.Comp, args.User, predictSound: false); // Frontier: add predictSound: false
    }

    private void OnSuicideByEnvironment(Entity<MaterialReclaimerComponent> entity, ref SuicideByEnvironmentEvent args)
    {
        if (args.Handled)
            return;

        var victim = args.Victim;
        if (TryComp(victim, out ActorComponent? actor) &&
            _mind.TryGetMind(actor.PlayerSession, out var mindId, out var mind))
        {
            _ghostSystem.OnGhostAttempt(mindId, false, mind: mind);
            if (mind.OwnedEntity is { Valid: true } suicider)
            {
                _popup.PopupEntity(Loc.GetString("recycler-component-suicide-message"), suicider);
            }
        }

        _popup.PopupEntity(Loc.GetString("recycler-component-suicide-message-others",
                ("victim", Identity.Entity(victim, EntityManager))),
            victim,
            Filter.PvsExcept(victim, entityManager: EntityManager),
            true);

        _body.GibBody(victim, true);
        _appearance.SetData(entity.Owner, RecyclerVisuals.Bloody, true);
        args.Handled = true;
    }

    private void OnActivePowerChanged(Entity<ActiveMaterialReclaimerComponent> entity, ref PowerChangedEvent args)
    {
        if (!args.Powered)
            TryFinishProcessItem(entity, null, entity.Comp);
    }

    private void OnBreakage(Entity<MaterialReclaimerComponent> ent, ref BreakageEventArgs args)
    {
        //un-emags itself when it breaks
        RemComp<EmaggedComponent>(ent);
        SetBroken(ent, true);
    }

    private void OnRepaired(Entity<MaterialReclaimerComponent> ent, ref RepairedEvent args)
    {
        SetBroken(ent, false);
    }

    public void SetBroken(Entity<MaterialReclaimerComponent> ent, bool val)
    {
        if (ent.Comp.Broken == val)
            return;

        _appearance.SetData(ent, RecyclerVisuals.Broken, val);
        SetReclaimerEnabled(ent, false);

        ent.Comp.Broken = val;
        Dirty(ent);
    }

    /// <inheritdoc/>
    public override bool TryFinishProcessItem(EntityUid uid, MaterialReclaimerComponent? component = null, ActiveMaterialReclaimerComponent? active = null)
    {
        if (!Resolve(uid, ref component, ref active, false))
            return false;

        if (!base.TryFinishProcessItem(uid, component, active))
            return false;

        if (active.ReclaimingContainer.ContainedEntities.FirstOrNull() is not { } item)
            return false;

        Container.Remove(item, active.ReclaimingContainer);
        Dirty(uid, component);

        // scales the output if the process was interrupted.
        var completion = 1f - Math.Clamp((float) ((active.EndTime - Timing.CurTime) / active.Duration), // SCM: removed Math.Round
            0f,
            1f);
        Reclaim(uid, item, completion, component);

        return true;
    }

    /// <inheritdoc/>
    public override void Reclaim(EntityUid uid,
        EntityUid item,
        float completion = 1f,
        MaterialReclaimerComponent? component = null)
    {
        // SCM-start
        if (EntityManager.IsQueuedForDeletion(item))
            return;
        // SCM-end

        if (!Resolve(uid, ref component))
            return;

        // A direct reclaim or a device loaded after admission must not bypass the safety check.
        if (GetReclaimBlocker(item) != null)
            return;

        // SCM-start: industrial grinders use the material reclaimer path, not the countertop grinder.
        if (HasComp<Content.Server._SCM.Botany.SCMGrinderCryostasisComponent>(uid)
            && !_freshness.CanUseIngredient(item))
            return;
        // SCM-end

        base.Reclaim(uid, item, completion, component);

        var xform = Transform(uid);

        SpawnMaterialsFromComposition(uid, item, completion * component.Efficiency, xform: xform);

        if (CanGib(uid, item, component))
        {
            _adminLogger.Add(LogType.Gib, LogImpact.Extreme, $"{ToPrettyString(item):victim} was gibbed by {ToPrettyString(uid):entity} ");
            SpawnChemicalsFromComposition(uid, item, completion, false, component, xform);
            _body.GibBody(item, true);
            _appearance.SetData(uid, RecyclerVisuals.Bloody, true);
        }
        else
        {
            SpawnChemicalsFromComposition(uid, item, completion, true, component, xform);
        }

        QueueDel(item);
    }

    private void SpawnMaterialsFromComposition(EntityUid reclaimer,
        EntityUid item,
        float efficiency,
        MaterialStorageComponent? storage = null,
        TransformComponent? xform = null,
        PhysicalCompositionComponent? composition = null)
    {
        if (!Resolve(reclaimer, ref storage, ref xform, false))
            return;

        // SCM-start
        if (TryComp<MaterialReclaimerComponent>(reclaimer, out var reclaimerComp) && ReturnsRecipe(item, reclaimerComp))
        {
            foreach (var (material, amount) in Lathe.InverseRecipes[Prototype(item)!.ID][0].Materials)
            {
                if (!reclaimerComp.RecipeReturnBlacklist.Contains(material))
                    _materialStorage.TryChangeMaterialAmount(reclaimer, material, (int) (amount * reclaimerComp.RecipeReturn * efficiency), storage);
            }

            return;
        }
        // SCM-end

        if (!Resolve(item, ref composition, false))
            return;

        var stackCount = CompOrNull<StackComponent>(item)?.Count ?? 1; // SCM
        foreach (var (material, amount) in composition.MaterialComposition)
        {
            var outputAmount = (int) (amount * stackCount * efficiency); // SCM: + stackCount
            _materialStorage.TryChangeMaterialAmount(reclaimer, material, outputAmount, storage);
        }

        // SCM-start
        if (reclaimerComp?.StoreMaterials == true)
            return;

        foreach (var (storedMaterial, storedAmount) in storage.Storage)
        {
            if (!_prototype.TryIndex(storedMaterial, out var material))
            {
                Log.Error($"Failed to index material prototype {storedMaterial}");
                _materialStorage.TryChangeMaterialAmount(reclaimer, storedMaterial, -storedAmount, storage, localOnly: true);
                continue;
            }

            // Reserve only whole units from this machine before stack events can run.
            var units = _materialStorage.GetMaterialUnits(storedAmount, material, out var remainder);
            if (units <= 0 || material.StackEntity is not { } output ||
                !_materialStorage.TryChangeMaterialAmount(reclaimer, storedMaterial, remainder - storedAmount, storage, localOnly: true))
                continue;

            _materialStorage.DispenseReclaimed(output, units, xform.Coordinates, item);
        }
    }
    // SCM-end

    private void SpawnChemicalsFromComposition(EntityUid reclaimer,
        EntityUid item,
        float efficiency,
        bool sound = true,
        MaterialReclaimerComponent? reclaimerComponent = null,
        TransformComponent? xform = null,
        PhysicalCompositionComponent? composition = null)
    {
        if (!Resolve(reclaimer, ref reclaimerComponent, ref xform))
            return;

        efficiency *= reclaimerComponent.Efficiency;

        var totalChemicals = new Solution();
        var stackCount = CompOrNull<StackComponent>(item)?.Count ?? 1; // SCM

        if (Resolve(item, ref composition, false))
        {
            foreach (var (key, value) in composition.ChemicalComposition)
            {
                // TODO use ReagentQuantity
                totalChemicals.AddReagent(key, value * stackCount * efficiency, false); // SCM: + stackCount
            }
        }

        // if the item we inserted has reagents, add it in.

        // Frontier: use old material reclaimer code
        if (reclaimerComponent.UseOldSolutionLogic &&
            TryComp<SolutionContainerManagerComponent>(item, out var solutionContainer))
        {
            foreach (var (_, soln) in _solutionContainer.EnumerateSolutions((item, solutionContainer)))
            {
                var solution = soln.Comp.Solution;
                foreach (var quantity in solution.Contents)
                {
                    totalChemicals.AddReagent(quantity.Reagent.Prototype, quantity.Quantity * efficiency * stackCount, false); // SCM: + stackCount
                }
            }
        }
        // End Frontier: use old material reclaimer code
        else if (reclaimerComponent.OnlyReclaimDrainable) // Frontier: add else
        {
            // Are we a recycler? Only use drainable solution.
            if (_solutionContainer.TryGetDrainableSolution(item, out _, out var drainableSolution))
            {
                totalChemicals.AddSolution(ScaleToStack(drainableSolution, stackCount), _prototype); // SCM: ScaleToStack
            }
        }
        else
        {
            // Are we an industrial reagent grinder? Use extractable solution.
            if (_solutionContainer.TryGetExtractableSolution(item, out _, out var extractableSolution))
            {
                totalChemicals.AddSolution(ScaleToStack(extractableSolution, stackCount), _prototype); // SCM: ScaleToStack
            }
        }

        if (!_solutionContainer.TryGetSolution(reclaimer, reclaimerComponent.SolutionContainerId, out var outputSolution) ||
            !_solutionContainer.TryTransferSolution(outputSolution.Value, totalChemicals, totalChemicals.Volume) ||
            totalChemicals.Volume > 0)
        {
            _puddle.TrySpillAt(reclaimer, totalChemicals, out _, sound, transformComponent: xform);
        }
    }

    // SCM-start
    /// <summary>
    /// A stack keeps the solution of a single unit, so the whole stack holds that many times more.
    /// </summary>
    private static Solution ScaleToStack(Solution solution, int stackCount)
    {
        if (stackCount <= 1)
            return solution;

        var scaled = new Solution(solution);
        scaled.ScaleSolution(stackCount);
        return scaled;
    }
    // SCM-end
}
