using Content.Server.Administration.Logs;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Server.Power.EntitySystems;
using Content.Server.Research.Components;
using Content.Server.Research.Systems;
using Content.Shared._SCM.Stacks;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.ActionBlocker;
using Content.Shared.Database;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Research.Components;
using Content.Shared.Research.Prototypes;
using Content.Shared.Stacks;
using Content.Shared.Verbs;
using Robust.Shared.Prototypes;

namespace Content.Server._SCM.Research;

/// <summary>
/// A botanist can sell samples to another crew, which can exchange one of each at a research console.
/// The standard technology purchases have no discount and continue to work without samples.
/// </summary>
public sealed partial class BotanicalResearchExchangeSystem : EntitySystem
{
    [Dependency] private ResearchSystem _research = default!;
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedStackSystem _stack = default!;
    [Dependency] private AccessReaderSystem _access = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IAdminLogManager _adminLog = default!;

    private static readonly ProtoId<TechnologyPrototype> Technology = "AdvancedHydroponics";
    private const string Mint = "FoodMint";
    private const string Monkanana = "FoodMonkanana";

    public override void Initialize()
    {
        SubscribeLocalEvent<ResearchConsoleComponent, GetVerbsEvent<Verb>>(OnVerbs);
        SubscribeLocalEvent<ProduceComponent, StackMergeAttemptEvent>(OnMerge);
    }

    private void OnMerge(Entity<ProduceComponent> ent, ref StackMergeAttemptEvent args)
    {
        // A stock fruit can otherwise merge into a genuinely grown sample with identical genes/contents.
        // Merging two grown units, including ones from other players, remains exactly as before.
        if (!args.Cancelled && Prototype(ent)?.ID is Mint or Monkanana
            && _botany.IsHarvestedSample(ent) != _botany.IsHarvestedSample(args.Donor))
            args.Cancelled = true;
    }

    private void OnVerbs(EntityUid uid, ResearchConsoleComponent component, GetVerbsEvent<Verb> args)
    {
        if (!args.CanAccess || !args.CanInteract || !args.CanComplexInteract || !CanUseConsole(uid, args.User) ||
            !_research.TryGetClientServer(uid, out var connected, out var server) ||
            !TryComp<TechnologyDatabaseComponent>(connected, out var db))
            return;

        var technology = _prototypes.Index(Technology);
        if (!_research.IsTechnologyAvailable(db, technology))
            return;

        var serverUid = connected.Value;
        var user = args.User;
        var cost = SamplePrice(technology);
        var ready = FindSamples(user, out _, out _) && server.Points >= cost;
        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString("scm-botany-exchange-action", ("cost", cost)),
            Message = Loc.GetString("scm-botany-exchange-hint", ("server", server.ServerName)),
            // IconEntity participates in the network verb comparison. A stale offer cannot debit a newly
            // connected server, even when it happens to have exactly the same display name and price.
            IconEntity = GetNetEntity(serverUid),
            Disabled = !ready,
            ConfirmationPopup = true,
            Act = () => Redeem(uid, user, serverUid, cost),
        });
    }

    private static int SamplePrice(TechnologyPrototype technology) => technology.Cost - technology.Cost / 10;

    private bool CanUseConsole(EntityUid uid, EntityUid user, bool recordUse = false)
    {
        if (TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid) || !this.IsPowered(uid, EntityManager))
            return false;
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

    private bool FindSamples(EntityUid user, out EntityUid mint, out EntityUid monkanana)
    {
        mint = monkanana = EntityUid.Invalid;
        foreach (var item in _hands.EnumerateHeld(user))
        {
            var id = Prototype(item)?.ID;
            if (id is not (Mint or Monkanana) || EntityManager.IsQueuedForDeletion(item) ||
                !_botany.IsHarvestedSample(item) || !TryComp<StackComponent>(item, out var stack) ||
                stack.Unlimited || stack.Count < 1)
                continue;
            if (id == Mint)
                mint = item;
            else
                monkanana = item;
        }
        return mint.IsValid() && monkanana.IsValid();
    }

    private void Redeem(EntityUid console, EntityUid user, EntityUid expectedServer, int expectedCost)
    {
        if (!CanUseConsole(console, user, recordUse: true) || !_interaction.InRangeAndAccessible(user, console) ||
            !_blocker.CanInteract(user, console) || !_blocker.CanComplexInteract(user) ||
            !_research.TryGetClientServer(console, out var actual, out var server) || actual != expectedServer ||
            TerminatingOrDeleted(expectedServer) || EntityManager.IsQueuedForDeletion(expectedServer) ||
            !TryComp<TechnologyDatabaseComponent>(expectedServer, out var db))
            return;

        var tech = _prototypes.Index(Technology);
        var cost = SamplePrice(tech);
        if (expectedCost != cost || server.Points < cost || !_research.IsTechnologyAvailable(db, tech) ||
            !FindSamples(user, out var mint, out var monkanana))
            return;

        // One synchronous server action: both samples and all normal technology prerequisites have
        // been checked. The authoritative database marks this learned before notifying other consoles.
        _research.AddTechnology(expectedServer, tech, db);
        _research.ModifyServerPoints(expectedServer, -cost, server);
        _stack.Use(mint, 1);
        _stack.Use(monkanana, 1);
        _research.UpdateTechnologyCards(expectedServer, db);
        _research.SyncClientWithServer(console);
        _adminLog.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(user):player} researched {tech.ID} for {cost} points and two botanical samples at {ToPrettyString(console)} for {ToPrettyString(expectedServer)}.");
    }
}
