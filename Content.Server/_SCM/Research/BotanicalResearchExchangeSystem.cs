// SCM
using System.Linq;
using Content.Server.Botany.Components;
using Content.Server._SCM.Botany;
using Content.Shared._SCM.Research;
using Content.Shared._SCM.Stacks;
using Content.Shared.Stacks;
using Content.Server.Administration.Logs;
using Content.Server.Botany.Systems;
using Content.Server.Power.EntitySystems;
using Content.Server.Research.Components;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.ActionBlocker;
using Content.Shared.Database;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.Power;
using Content.Shared.Research.Components;
using Content.Shared.Research.Prototypes;
using Content.Shared.Verbs;
using Robust.Shared.Localization;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

using Content.Server.Research.Systems;

namespace Content.Server._SCM.Research;

/// <summary>Owned by the actual research server, not a synced console or a
/// transferable genetics snapshot. Saved with the server; cleared on stock-knowledge reset.</summary>
[RegisterComponent]
public sealed partial class SCMBotanicalResearchArchiveComponent : Component
{
    [DataField]
    public Dictionary<string, HashSet<string>> Submitted = new();

    [DataField]
    public HashSet<string> CompletedProjects = new();
}

internal enum BotanicalSubmissionResult
{
    Accepted,
    InvalidSample,
    Duplicate,
    EnoughSamples,
    AlreadyKnown,
    Unavailable,
}

/// <summary>Real crop specimens pay part of a specific normal research cost.
/// No sample adds research points or produces an item; duplicate species never
/// count, and the original technology research path is left unchanged.</summary>
public sealed partial class BotanicalResearchExchangeSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private ResearchSystem _research = default!;
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private SCMFoodFreshnessSystem _freshness = default!;
    [Dependency] private SharedStackSystem _stack = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ActionBlockerSystem _action = default!;
    [Dependency] private AccessReaderSystem _access = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IAdminLogManager _log = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<ProduceComponent, StackMergeAttemptEvent>(OnMerge);
        SubscribeLocalEvent<ResearchServerComponent, InteractUsingEvent>(OnSampleInteract);
        SubscribeLocalEvent<ResearchServerComponent, ExaminedEvent>(OnExamine);
        SubscribeLocalEvent<ResearchServerComponent, PowerChangedEvent>(OnPowerChanged);
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);
        SubscribeLocalEvent<ResearchConsoleComponent, GetVerbsEvent<InteractionVerb>>(OnFundingVerbs);
    }

    private BotanicalResearchProjectPrototype? ProjectFor(string species) =>
        _prototypes.EnumeratePrototypes<BotanicalResearchProjectPrototype>()
            .FirstOrDefault(project => project.Species.Contains(species));

    private bool TryGetTechnology(BotanicalResearchProjectPrototype project, out TechnologyPrototype technology)
    {
        if (!_prototypes.TryIndex(project.Technology, out var found) || found.Hidden ||
            found.GenericUnlocks.Count != 0 || project.SamplesRequired <= 0 ||
            project.SamplesRequired > project.Species.Count ||
            project.ReducedCost <= 0 || project.ReducedCost >= found.Cost)
        {
            technology = default!;
            return false;
        }

        technology = found;
        return true;
    }

    private bool TryGetServer(EntityUid server, out TechnologyDatabaseComponent database,
        out ResearchServerComponent points)
    {
        if (TerminatingOrDeleted(server) || EntityManager.IsQueuedForDeletion(server) ||
            !TryComp<TechnologyDatabaseComponent>(server, out var db) ||
            !TryComp<ResearchServerComponent>(server, out var research) ||
            !this.IsPowered(server, EntityManager))
        {
            database = default!;
            points = default!;
            return false;
        }

        database = db;
        points = research;
        return true;
    }

    private int Count(EntityUid server, BotanicalResearchProjectPrototype project)
    {
        return TryComp<SCMBotanicalResearchArchiveComponent>(server, out var archive) &&
               archive.Submitted.TryGetValue(project.ID, out var species)
            ? species.Count(project.Species.Contains)
            : 0;
    }

    private bool AlreadyKnown(EntityUid server, TechnologyDatabaseComponent database,
        BotanicalResearchProjectPrototype project)
    {
        return _research.IsTechnologyUnlocked(server, project.Technology.Id, database) ||
               TryComp<SCMBotanicalResearchArchiveComponent>(server, out var archive) &&
               archive.CompletedProjects.Contains(project.ID);
    }

    private void OnMerge(Entity<ProduceComponent> item, ref StackMergeAttemptEvent args)
    {
        // A stock fruit must not inherit grown provenance by merging into a research specimen.
        if (args.Cancelled || _botany.IsHarvestedSample(item) == _botany.IsHarvestedSample(args.Donor))
            return;
        var species = _botany.HarvestSpecies(item) ?? _botany.HarvestSpecies(args.Donor);
        if (species != null && ProjectFor(species) != null)
            args.Cancelled = true;
    }

    private bool ValidHarvest(EntityUid sample, string species)
    {
        return !TerminatingOrDeleted(sample) && !EntityManager.IsQueuedForDeletion(sample)
            && _botany.IsHarvestedSample(sample) && _freshness.CanUseIngredient(sample) &&
            _botany.HasSpecimenChemistry(sample, species);
    }

    private void OnSampleInteract(Entity<ResearchServerComponent> server, ref InteractUsingEvent args)
    {
        if (args.Handled || _botany.GetSpecimenKind(args.Used) is not { } species || ProjectFor(species) is not { } project)
            return;

        if (!_hands.IsHolding(args.User, args.Used, out _) ||
            !_interaction.InRangeUnobstructed(args.User, server.Owner) ||
            !_action.CanInteract(args.User, server.Owner))
            return;

        args.Handled = true;
        var result = TrySubmitSample(server.Owner, args.Used);
        if (result == BotanicalSubmissionResult.Accepted)
        {
            _log.Add(LogType.Action, LogImpact.Low,
                $"{ToPrettyString(args.User):player} submitted {species} for {project.ID} at {ToPrettyString(server.Owner)}.");
            _popup.PopupEntity(Loc.GetString("scm-bio-project-submitted",
                ("count", Count(server.Owner, project)), ("required", project.SamplesRequired)), server.Owner, args.User);
            return;
        }

        var failure = result switch
        {
            BotanicalSubmissionResult.Duplicate => "scm-bio-project-duplicate",
            BotanicalSubmissionResult.AlreadyKnown => "scm-bio-project-known",
            BotanicalSubmissionResult.EnoughSamples => "scm-bio-project-ready",
            BotanicalSubmissionResult.Unavailable => "scm-bio-project-unavailable",
            _ => "scm-bio-project-invalid",
        };
        _popup.PopupEntity(Loc.GetString(failure), server.Owner, args.User);
    }

    internal BotanicalSubmissionResult TrySubmitSample(EntityUid server, EntityUid sample)
    {
        if (!TryGetServer(server, out var database, out _))
            return BotanicalSubmissionResult.Unavailable;

        if (_botany.GetSpecimenKind(sample) is not { } species || ProjectFor(species) is not { } project ||
            !TryGetTechnology(project, out var tech) || !database.SupportedDisciplines.Any(discipline => discipline == tech.Discipline))
            return BotanicalSubmissionResult.InvalidSample;

        if (AlreadyKnown(server, database, project))
            return BotanicalSubmissionResult.AlreadyKnown;

        if (!ValidHarvest(sample, species))
            return BotanicalSubmissionResult.InvalidSample;

        var archive = EnsureComp<SCMBotanicalResearchArchiveComponent>(server);
        if (!archive.Submitted.TryGetValue(project.ID, out var submitted))
            archive.Submitted.Add(project.ID, submitted = new());

        if (submitted.Contains(species))
            return BotanicalSubmissionResult.Duplicate;
        if (Count(server, project) >= project.SamplesRequired)
            return BotanicalSubmissionResult.EnoughSamples;

        // Claim the physical specimen BEFORE registering it. Neither a second
        // click nor a same-tick seed extraction can process a queued item.
        if (TryComp<StackComponent>(sample, out var stack))
        {
            if (stack.Unlimited || !_stack.Use(sample, 1, stack))
                return BotanicalSubmissionResult.InvalidSample;
        }
        else
            QueueDel(sample);

        submitted.Add(species);
        _research.QueueResearchPriceUpdate(server);
        return BotanicalSubmissionResult.Accepted;
    }

    /// <summary>
    /// Discounts are quoted by the actual server, even when prerequisites still need researching.
    /// This same quote is used for direct and dependency-plan purchases.
    /// </summary>
    internal Dictionary<string, int> GetDiscountedCosts(EntityUid server)
    {
        var discounts = new Dictionary<string, int>();
        if (!TryComp<SCMBotanicalResearchArchiveComponent>(server, out _) ||
            !TryGetServer(server, out var database, out _))
            return discounts;

        foreach (var project in _prototypes.EnumeratePrototypes<BotanicalResearchProjectPrototype>())
        {
            if (!TryGetTechnology(project, out var tech) || !database.SupportedDisciplines.Any(discipline => discipline == tech.Discipline) ||
                AlreadyKnown(server, database, project) || Count(server, project) < project.SamplesRequired)
                continue;

            discounts[tech.ID] = Math.Min(project.ReducedCost, discounts.GetValueOrDefault(tech.ID, tech.Cost));
        }
        return discounts;
    }

    /// <summary>Seal the purchased project before granting its technology or triggering unlock events.</summary>
    internal void SealDiscounts(EntityUid server, List<TechnologyPrototype> plan, IReadOnlyDictionary<string, int> discounts)
    {
        if (discounts.Count == 0 || !TryComp<SCMBotanicalResearchArchiveComponent>(server, out var archive))
            return;

        foreach (var project in _prototypes.EnumeratePrototypes<BotanicalResearchProjectPrototype>())
        {
            if (discounts.TryGetValue(project.Technology.Id, out var cost) && cost == project.ReducedCost &&
                Count(server, project) >= project.SamplesRequired && plan.Any(tech => tech.ID == project.Technology.Id))
                archive.CompletedProjects.Add(project.ID);
        }
    }

    private void OnPowerChanged(Entity<ResearchServerComponent> server, ref PowerChangedEvent args)
        => _research.QueueResearchPriceUpdate(server.Owner);

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (!args.WasModified<BotanicalResearchProjectPrototype>() && !args.WasModified<TechnologyPrototype>())
            return;

        var servers = EntityQueryEnumerator<ResearchServerComponent>();
        while (servers.MoveNext(out var uid, out _))
            _research.QueueResearchPriceUpdate(uid);
    }

    private void OnExamine(Entity<ResearchServerComponent> server, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || !TryComp<TechnologyDatabaseComponent>(server, out var database))
            return;
        foreach (var project in _prototypes.EnumeratePrototypes<BotanicalResearchProjectPrototype>())
        {
            if (!TryGetTechnology(project, out var tech) || !database.SupportedDisciplines.Any(discipline => discipline == tech.Discipline) ||
                AlreadyKnown(server, database, project))
                continue;
            args.PushText(Loc.GetString("scm-bio-project-examine",
                ("name", Loc.GetString(tech.Name)), ("count", Count(server.Owner, project)),
                ("required", project.SamplesRequired)));
        }
    }

    private void OnFundingVerbs(Entity<ResearchConsoleComponent> ent, ref GetVerbsEvent<InteractionVerb> args)
    {
        var user = args.User;
        if (!args.CanAccess || !args.CanInteract || !args.CanComplexInteract || !CanUseConsole(ent.Owner, user, out var server) ||
            !TryGetServer(server, out var database, out var points))
            return;

        foreach (var project in _prototypes.EnumeratePrototypes<BotanicalResearchProjectPrototype>())
        {
            if (!TryGetTechnology(project, out var tech) || AlreadyKnown(server, database, project) ||
                Count(server, project) < project.SamplesRequired ||
                !_research.IsTechnologyAvailable(database, tech) || points.Points < project.ReducedCost)
                continue;

            args.Verbs.Add(new InteractionVerb
            {
                Text = Loc.GetString("scm-bio-project-complete-verb",
                    ("name", Loc.GetString(tech.Name)), ("cost", project.ReducedCost),
                    ("server", points.ServerName), ("serverId", points.Id)),
                // Networked verb matching regenerates the available verbs and compares
                // their text/identity; a closure alone cannot bind an old menu entry to
                // its original server. A static icon avoids trying to render a server
                // entity which might not currently be in this player's PVS.
                IconEntity = GetNetEntity(server),
                Icon = new SpriteSpecifier.Rsi(new ResPath("/Textures/Structures/Machines/server.rsi"), "server"),
                Act = () =>
                {
                    if (!CanUseConsole(ent.Owner, user, out var currentServer, recordUse: true) || currentServer != server ||
                        !_prototypes.TryIndex<BotanicalResearchProjectPrototype>(project.ID, out var live) ||
                        live.ReducedCost != project.ReducedCost || live.Technology != project.Technology ||
                        !TryCompleteProject(currentServer, project, user))
                        return;

                    _research.SyncClientWithServer(ent.Owner);
                    _popup.PopupEntity(Loc.GetString("scm-bio-project-completed", ("name", Loc.GetString(tech.Name))),
                        ent.Owner, user);
                }
            });
        }
    }

    private bool CanUseConsole(EntityUid console, EntityUid user, out EntityUid server, bool recordUse = false)
    {
        server = default;
        if (TerminatingOrDeleted(console) || EntityManager.IsQueuedForDeletion(console) || !this.IsPowered(console, EntityManager) ||
            !_action.CanInteract(user, console) || !_action.CanComplexInteract(user) ||
            !_interaction.InRangeAndAccessible(user, console) || !IsConsoleAccessAllowed(console, user, recordUse) ||
            !_research.TryGetClientServer(console, out var serverUid, out _))
            return false;

        server = serverUid.Value;
        return true;
    }

    private bool IsConsoleAccessAllowed(EntityUid uid, EntityUid user, bool recordUse)
    {
        if (!TryComp<AccessReaderComponent>(uid, out var reader) || !reader.Enabled)
            return true;
        if (recordUse)
            return _access.IsAllowed(user, uid, reader);

        // Browsing an offer must not write an access-log entry as if the console had already been used.
        var items = _access.FindPotentialAccessItems(user);
        var tags = _access.FindAccessTags(user, items);
        _access.FindStationRecordKeys(user, out var keys, items);
        return _access.IsAllowed(tags, keys, uid, reader);
    }

    internal bool TryCompleteProject(EntityUid server, BotanicalResearchProjectPrototype project, EntityUid user)
    {
        // The menu can remain open across a prototype hot reload. Resolve the
        // live definition before pricing, rather than trusting its old closure.
        if (!_prototypes.TryIndex<BotanicalResearchProjectPrototype>(project.ID, out var current))
            return false;
        project = current;
        if (!TryGetServer(server, out var database, out var points) ||
            !TryGetTechnology(project, out var tech) || AlreadyKnown(server, database, project) ||
            Count(server, project) < project.SamplesRequired || !_research.IsTechnologyAvailable(database, tech) ||
            !_research.TryPurchaseResearch(server, points, database, [tech], project.ReducedCost, out _))
            return false;
        _log.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(user):player} funded {project.ID} ({tech.ID}) with botanical evidence and {project.ReducedCost} points at {ToPrettyString(server)}.");
        return true;
    }
}
