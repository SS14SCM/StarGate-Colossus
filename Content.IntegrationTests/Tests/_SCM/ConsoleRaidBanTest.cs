using System.Linq;
// SCM-start
using Content.Shared.Administration;
using Moq;
using Robust.Shared.Enums;
using Robust.Shared.Player;
// SCM-end
using Content.Shared.CCVar;
using Robust.Shared.Configuration;
using Content.Server.Administration.Managers;
using Content.Server.Database;
using Robust.Server.Player;
using Robust.Shared.Console;
using Robust.Shared.Network;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class ConsoleRaidBanTest
{
    // SCM-start
    [Test]
    public async Task HostRequiresAnExplicitGrantForTheCurrentSession()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
        {
            Connected = true, DummyTicker = false, Fresh = true, Dirty = true,
        });
        var (server, client) = pair;
        var players = server.ResolveDependency<IPlayerManager>();
        var admins = server.ResolveDependency<IAdminManager>();
        var net = client.ResolveDependency<IClientNetManager>();
        var first = players.Sessions.Single();
        var name = first.Name;
        var id = first.UserId;
        await server.WaitPost(() =>
        {
            server.CfgMan.SetCVar(CCVars.ConsoleLoginLocal, false);
            server.CfgMan.SetCVar(CCVars.ConsoleLoginHostUser, name);
            admins.ReloadAdmin(first);
        });
        await pair.RunTicksSync(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(admins.GetAdminData(first, true), Is.Null);
            admins.PromoteHost(first);
            Assert.That(admins.HasAdminFlag(first, AdminFlags.Host), Is.True);
        });

        await client.WaitPost(() => net.ClientDisconnect("Test session ended"));
        await pair.RunTicksSync(20);
        client.SetConnectTarget(server);
        await client.WaitPost(() => net.ClientConnect(null!, 0, name));
        await pair.RunTicksSync(20);
        await server.WaitAssertion(() =>
        {
            var next = players.Sessions.Single();
            Assert.That(next, Is.Not.SameAs(first));
            Assert.That(next.UserId, Is.EqualTo(id));
            Assert.That(next.Status, Is.EqualTo(SessionStatus.InGame));
            Assert.That(admins.GetAdminData(next, true), Is.Null);
            admins.PromoteHost(first);
            Assert.That(admins.GetAdminData(first, true), Is.Null);
            Assert.That(admins.AllAdmins, Is.Empty);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DatabasePrivilegesRequireVerifiedIdentity()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
        {
            Connected = true, Fresh = true, Dirty = true,
        });
        var server = pair.Server;
        var admins = (AdminManager) server.ResolveDependency<IAdminManager>();
        var database = server.ResolveDependency<IServerDbManager>();
        var id = pair.Player!.UserId;
        await database.AddAdminAsync(new Content.Server.Database.Admin
        {
            UserId = id.UserId,
            Flags = new() { new AdminFlag { Flag = "DEBUG" } },
        });
        await server.WaitPost(() => server.CfgMan.SetCVar(CCVars.ConsoleLoginLocal, false));

        foreach (var login in new[] { LoginType.Guest, LoginType.GuestAssigned, LoginType.LoggedIn })
        {
            var session = new Mock<ICommonSession>();
            session.SetupGet(s => s.UserId).Returns(id);
            session.SetupGet(s => s.AuthType).Returns(login);
            Task<(AdminData dat, int? rankId, bool specialLogin)?> load = null;
            await server.WaitPost(() => { load = admins.LoadAdminDataCore(session.Object); });
            await PoolManager.WaitUntil(server, () => load.IsCompleted, 600);
            var result = await load;
            if (login == LoginType.LoggedIn)
            {
                Assert.That(result?.dat.Flags, Is.EqualTo(AdminFlags.Debug));
                Assert.That(result?.specialLogin, Is.False);
            }
            else
                Assert.That(result, Is.Null);
        }

        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public void OnlyRepeatedCommandTokensMatch()
    {
        var nine = string.Join(' ', Enumerable.Repeat("explain", 9));
        var ten = nine + " explain";
        Assert.That(BanManager.IsExplainSpam(nine), Is.False);
        Assert.That(BanManager.IsExplainSpam(ten), Is.True);
        Assert.That(BanManager.IsExplainSpam("  EXPLAIN\t" + ten), Is.True);
        Assert.That(BanManager.IsExplainSpam(ten + "ed"), Is.False);
        Assert.That(BanManager.IsExplainSpam("say " + ten), Is.False);
        Assert.That(BanManager.IsExplainSpam("explain entities"), Is.False);
    }

    public enum Access { Player, Host, DeAdmin, DatabaseOnly, Suspended }

    [TestCase(Access.Player, false)]
    [TestCase(Access.Host, true)]
    [TestCase(Access.DeAdmin, true)]
    [TestCase(Access.DatabaseOnly, true)]
    [TestCase(Access.Suspended, false)]
    public async Task RemoteSubmissionBansOnlyNonAdmins(Access access, bool exempt)
    {
        var staff = access is Access.Host or Access.DeAdmin;
        var deAdmin = access == Access.DeAdmin;
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var (server, client) = pair;
        var players = server.ResolveDependency<IPlayerManager>();
        var database = server.ResolveDependency<IServerDbManager>();
        var console = client.ResolveDependency<IConsoleHost>();
        var net = client.ResolveDependency<IClientNetManager>();
        var sender = players.Sessions.Single();
        var admins = server.ResolveDependency<IAdminManager>();
        await server.WaitPost(() =>
        {
            server.ResolveDependency<IConfigurationManager>().SetCVar(CCVars.ConsoleLoginLocal, false);
            if (staff)
                admins.PromoteHost(sender);
            else
                admins.ReloadAdmin(sender);
        });
        await pair.RunTicksSync(5);
        if (deAdmin)
            await server.WaitPost(() => admins.DeAdmin(sender));
        Assert.That(admins.IsAdmin(sender, includeDeAdmin: true), Is.EqualTo(staff));
        Assert.That(admins.IsAdmin(sender), Is.EqualTo(staff && !deAdmin));
        var userId = sender.UserId;
        // Leave the session cache empty to cover commands arriving before admin data loads.
        if (access is Access.DatabaseOnly or Access.Suspended)
        {
            await database.AddAdminAsync(new Content.Server.Database.Admin
            {
                UserId = userId.UserId,
                Suspended = access == Access.Suspended,
                Flags = new(),
            });
        }

        var address = sender.Channel.RemoteEndPoint.Address;
        var text = string.Join(' ', Enumerable.Repeat("explain", 10)).PadRight(4097);
        await client.WaitPost(() => console.RemoteExecuteCommand(null, text));
        await pair.RunTicksSync(10);

        Assert.That(net.IsConnected, Is.EqualTo(exempt));
        var bans = await database.GetServerBansAsync(null, userId, null, null, includeUnbanned: false);
        if (exempt)
        {
            Assert.That(bans, Is.Empty);
            await pair.CleanReturnAsync();
            return;
        }

        Assert.That(bans, Has.Count.EqualTo(1));
        var ban = bans.Single();
        Assert.That(ban.UserId, Is.EqualTo(userId));
        Assert.That(ban.Reason, Is.EqualTo(BanManager.RaidBanReason));
        Assert.That(ban.ExpirationTime, Is.Null);
        Assert.That(ban.BanningAdmin, Is.Null);
        Assert.That(ban.Address, Is.Null);
        Assert.That(ban.HWId, Is.Null);
        Assert.That(await database.GetServerBansAsync(address, new NetUserId(Guid.NewGuid()), null, null), Is.Empty);
        await pair.CleanReturnAsync();
    }
}
