using Content.Server.Botany;
using Content.Server.Spawners;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;

namespace Content.Server._SCM.Botany;

[RegisterComponent]
public sealed partial class SCMRareHarvestReserveComponent : Component
{
    [DataField] public int Cents;
}

/// <summary>Actual grown killer tomatoes pay their frozen Fang reserve exactly once, via either real cutting or destruction.</summary>
public sealed partial class SCMRareHarvestSystem : EntitySystem
{
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private SCMFoodFreshnessSystem _freshness = default!;
    private const string Fang = "SCMFangsap";

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SCMGrownKillerTomatoComponent, EntityProductSpawnedEvent>(OnProduct);
        SubscribeLocalEvent<SCMRareHarvestReserveComponent, EntityProductSpawnedEvent>(OnReservedProduct);
    }

    public void ReserveFangsap(EntityUid grown, SeedData seed)
    {
        if (seed.SpeciesId != "killerTomato" || HasComp<SCMRareHarvestReserveComponent>(grown) ||
            !_solutions.TryGetSolution(grown, "food", out var target, out var solution))
            return;
        var amount = solution.GetReagentQuantity(new ReagentId(Fang, null));
        if (amount <= FixedPoint2.Zero)
            return;
        var reserve = EnsureComp<SCMRareHarvestReserveComponent>(grown);
        reserve.Cents = solution.RemoveReagent(new ReagentId(Fang, null), amount).Value;
        _solutions.UpdateChemicals(target.Value);
    }

    private void OnProduct(Entity<SCMGrownKillerTomatoComponent> grown, ref EntityProductSpawnedEvent args)
    {
        if (MetaData(args.Product).EntityPrototype?.ID != "FoodMeatTomato")
            return;
        _freshness.StartRawHarvestFood(args.Product);
        if (TryComp<SCMRareHarvestReserveComponent>(grown, out var reserve))
            Deposit(args.Product, reserve);
    }

    private void OnReservedProduct(Entity<SCMRareHarvestReserveComponent> grown, ref EntityProductSpawnedEvent args)
    {
        // Old saved reserve without the newer origin marker can still be spent once.
        if (!HasComp<SCMGrownKillerTomatoComponent>(grown) && MetaData(args.Product).EntityPrototype?.ID == "FoodMeatTomato")
            Deposit(args.Product, grown.Comp);
    }

    private void Deposit(EntityUid meat, SCMRareHarvestReserveComponent reserve)
    {
        if (_solutions.TryGetSolution(meat, "food", out var target, out var solution) &&
            TryTransferReserve(reserve, solution))
            _solutions.UpdateChemicals(target.Value);
    }

    public static bool TryTransferReserve(SCMRareHarvestReserveComponent reserve, Solution solution)
    {
        var amount = FixedPoint2.FromCents(reserve.Cents);
        if (amount <= FixedPoint2.Zero || (long) solution.Volume.Value + amount.Value > int.MaxValue)
            return false;
        solution.MaxVolume = FixedPoint2.Max(solution.MaxVolume, solution.Volume + amount);
        solution.AddReagent(Fang, amount);
        reserve.Cents = 0;
        return true;
    }
}
