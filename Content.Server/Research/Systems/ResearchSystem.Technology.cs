using Content.Shared.Database;
using Content.Server._SCM.Research;
using Content.Shared._SCM.Research;
using Content.Shared.Research.Components;
using Content.Shared.Research.Prototypes;
using JetBrains.Annotations;

namespace Content.Server.Research.Systems;

public sealed partial class ResearchSystem
{
    [Dependency] private BotanicalResearchExchangeSystem _botanicalResearch = default!;

    // Always calculate and debit the quote against the real server, never a client-provided price.
    internal bool TryPurchaseResearch(EntityUid server, ResearchServerComponent points, TechnologyDatabaseComponent database,
        List<TechnologyPrototype> plan, int? quotedCost, out int cost)
    {
        var discounts = _botanicalResearch.GetDiscountedCosts(server);
        cost = ResearchUnlockAll.TotalCost(plan, discounts);
        if (plan.Count == 0 || cost > points.Points || (quotedCost != null && cost != quotedCost))
            return false;

        _botanicalResearch.SealDiscounts(server, plan, discounts);
        ModifyServerPoints(server, -cost, points);
        AddTechnologies(server, plan, database);
        UpdateTechnologyCards(server, database);
        return true;
    }
    /// <summary>
    /// Syncs the primary entity's database to that of the secondary entity's database.
    /// </summary>
    public void Sync(EntityUid primaryUid, EntityUid otherUid, TechnologyDatabaseComponent? primaryDb = null, TechnologyDatabaseComponent? otherDb = null)
    {
        if (!Resolve(primaryUid, ref primaryDb) || !Resolve(otherUid, ref otherDb))
            return;

        primaryDb.MainDiscipline = otherDb.MainDiscipline;
        primaryDb.CurrentTechnologyCards = otherDb.CurrentTechnologyCards;
        primaryDb.SupportedDisciplines = otherDb.SupportedDisciplines;
        primaryDb.UnlockedTechnologies = otherDb.UnlockedTechnologies;
        primaryDb.UnlockedRecipes = otherDb.UnlockedRecipes;

        Dirty(primaryUid, primaryDb);

        var ev = new TechnologyDatabaseSynchronizedEvent();
        RaiseLocalEvent(primaryUid, ref ev);
    }

    /// <summary>
    ///     If there's a research client component attached to the owner entity,
    ///     and the research client is connected to a research server, this method
    ///     syncs against the research server, and the server against the local database.
    /// </summary>
    /// <returns>Whether it could sync or not</returns>
    public void SyncClientWithServer(EntityUid uid, TechnologyDatabaseComponent? databaseComponent = null, ResearchClientComponent? clientComponent = null)
    {
        if (!Resolve(uid, ref databaseComponent, ref clientComponent, false))
            return;

        if (!TryComp<TechnologyDatabaseComponent>(clientComponent.Server, out var serverDatabase))
            return;

        Sync(uid, clientComponent.Server.Value, databaseComponent, serverDatabase);
    }

    /// <summary>
    /// Tries to add a technology to a database, checking if it is able to
    /// </summary>
    /// <returns>If the technology was successfully added</returns>
    public bool UnlockTechnology(EntityUid client,
        string prototypeid,
        EntityUid user,
        ResearchClientComponent? component = null,
        TechnologyDatabaseComponent? clientDatabase = null,
        int? quotedCost = null)
    {
        if (!PrototypeManager.TryIndex<TechnologyPrototype>(prototypeid, out var prototype))
            return false;

        return UnlockTechnology(client, prototype, user, component, clientDatabase, quotedCost);
    }

    /// <summary>
    /// Tries to add a technology to a database, checking if it is able to
    /// </summary>
    /// <returns>If the technology was successfully added</returns>
    public bool UnlockTechnology(EntityUid client,
        TechnologyPrototype prototype,
        EntityUid user,
        ResearchClientComponent? component = null,
        TechnologyDatabaseComponent? clientDatabase = null,
        int? quotedCost = null)
    {
        if (!Resolve(client, ref component, ref clientDatabase, false))
            return false;

        if (!TryGetClientServer(client, out var serverEnt, out var points, component) ||
            !TryComp<TechnologyDatabaseComponent>(serverEnt, out var actualDatabase) ||
            !IsTechnologyAvailable(actualDatabase, prototype) ||
            !TryPurchaseResearch(serverEnt.Value, points, actualDatabase, [prototype], quotedCost, out var cost))
            return false;

        _adminLog.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(user):player} unlocked {prototype.ID} (discipline: {prototype.Discipline}, tier: {prototype.Tier}) at {ToPrettyString(client)}, for server {ToPrettyString(serverEnt.Value)}; {cost} points.");
        return true;
    }

    /// <summary>
    ///     Adds a technology to the database without checking if it could be unlocked.
    /// </summary>
    [PublicAPI]
    public void AddTechnology(EntityUid uid, string technology, TechnologyDatabaseComponent? component = null)
    {
        if (!Resolve(uid, ref component))
            return;

        if (!PrototypeManager.TryIndex<TechnologyPrototype>(technology, out var prototype))
            return;
        AddTechnology(uid, prototype, component);
    }

    /// <summary>
    ///     Adds a technology to the database without checking if it could be unlocked.
    /// </summary>
    public void AddTechnology(EntityUid uid, TechnologyPrototype technology, TechnologyDatabaseComponent? component = null)
    {
        if (!Resolve(uid, ref component))
            return;

        // SCM-start
        ApplyTechnology(component, technology);
        NotifyDatabaseModified(uid, component);
    }

    internal void AddTechnologies(EntityUid uid, List<TechnologyPrototype> plan, TechnologyDatabaseComponent database)
    {
        if (plan.Count == 0)
            return;

        foreach (var technology in plan)
            ApplyTechnology(database, technology);

        NotifyDatabaseModified(uid, database);
    }

    private void ApplyTechnology(TechnologyDatabaseComponent component, TechnologyPrototype technology)
    {
        // SCM-end
        //todo this needs to support some other stuff, too
        foreach (var generic in technology.GenericUnlocks)
        {
            if (generic.PurchaseEvent != null)
                RaiseLocalEvent(generic.PurchaseEvent);
        }

        component.UnlockedTechnologies.Add(technology.ID);
        foreach (var unlock in technology.RecipeUnlocks)
        {
            if (component.UnlockedRecipes.Contains(unlock))
                continue;
            component.UnlockedRecipes.Add(unlock);
        }
    }

    // SCM-start
    private void NotifyDatabaseModified(EntityUid uid, TechnologyDatabaseComponent component)
    {
        Dirty(uid, component);

        var ev = new TechnologyDatabaseModifiedEvent();
        RaiseLocalEvent(uid, ref ev);
    }
    // SCM-end

    /// <summary>
    ///     Returns whether a technology can be unlocked on this database,
    ///     taking parent technologies into account.
    /// </summary>
    /// <returns>Whether it could be unlocked or not</returns>
    public bool CanServerUnlockTechnology(EntityUid uid,
        TechnologyPrototype technology,
        TechnologyDatabaseComponent? database = null,
        ResearchClientComponent? client = null)
    {

        if (!Resolve(uid, ref client, ref database, false))
            return false;

        if (!TryGetClientServer(uid, out var server, out var serverComp, client) ||
            !TryComp<TechnologyDatabaseComponent>(server, out var actualDatabase) ||
            !IsTechnologyAvailable(actualDatabase, technology))
            return false;

        if (ResearchUnlockAll.Cost(technology, _botanicalResearch.GetDiscountedCosts(server.Value)) > serverComp.Points)
            return false;

        return true;
    }

    private void OnDatabaseRegistrationChanged(EntityUid uid, TechnologyDatabaseComponent component, ref ResearchRegistrationChangedEvent args)
    {
        if (args.Server != null)
            return;
        component.MainDiscipline = null;
        component.CurrentTechnologyCards = new List<string>();
        component.SupportedDisciplines = new();
        component.UnlockedTechnologies = new();
        component.UnlockedRecipes = new();
        Dirty(uid, component);
    }
}
