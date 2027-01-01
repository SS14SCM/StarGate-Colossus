using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Client._SCM.Botany.UI;
using Content.Shared._SCM.Botany.Selection.Effects;
using Content.Shared._SCM.Botany.Selection.Map;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantSelectorPointerGestureTest
{
    [Test]
    public async Task RealNodeHitTargetsOnlyTheDisplayedBranchAndRescanCancelsTheGesture()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var graph = GenomeUniqueLeaves.AttachConfiguredLeaves(
            GenomeMapGenerator.Generate("pointer", "tomato", [new SpeciesTransition("tomato", "blueTomato")],
                EffectCatalog.GeneratorProperties), EffectCatalog.UniqueProperties);

        await pair.Client.WaitAssertion(() =>
        {
            var ui = pair.Client.ResolveDependency<IUserInterfaceManager>();
            var viewport = new Vector2(1280, 720);
            ui.RootControl.DisableAutoScaling = true;
            ui.WindowRoot.Measure(viewport);
            ui.WindowRoot.Arrange(UIBox2.FromDimensions(Vector2.Zero, viewport));
            using var window = new PlantSelectorWindow();
            window.Open(Vector2.Zero);

            var stats = new GamePlantStats(3, 10, 10, 4, 25, 100, 1, 1, 4, GenomeHarvestMode.Repeat, false);
            var baseline = new GameGenomeBaseline(graph.SpeciesId, null, stats, null);
            SelectorWindowSnapshot Snapshot(string session, long version = 1) => new(session, "plant", "revision",
                version, graph, "Tomato", baseline, stats, 0, 0, 0, ["root"], 100000, true);
            var requests = new List<SelectorQuoteRequest>();
            var confirmations = new List<SelectorPurchaseRequest>();
            window.QuoteRequested += requests.Add;
            window.PurchaseRequested += confirmations.Add;
            window.SetSnapshot(Snapshot("one"));
            window.Measure(window.SetSize);
            window.Arrange(UIBox2.FromDimensions(Vector2.Zero, window.SetSize));

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            T Field<T>(string name) where T : class => (T) typeof(PlantSelectorWindow).GetField(name, flags)!.GetValue(window)!;
            var map = Field<SelectorGenomeMapControl>("_map");
            var model = Field<SelectorWindowModel>("_model");
            var type = typeof(SelectorGenomeMapControl);
            var screen = type.GetMethod("Screen", flags)!;
            var hit = type.GetMethod("Hit", flags)!;
            Vector2 Point(GenomeNode node) => (Vector2) screen.Invoke(map, [
                SelectorGenomeMapControl.FromPolar(node.Position.AngleTenths, node.Position.Radius)])!;
            var visible = graph.Nodes.Where(node =>
                hit.Invoke(map, [Point(node)]) is string id && id == node.Id).ToArray();
            var target = visible.First(node => node.Kind == NodeKind.Minor && node.Position.Ring == 2);
            var side = visible.First(node => node.Kind == NodeKind.Minor && node.Position.Ring == 1 &&
                node.Position.Arm != target.Position.Arm);
            var rare = visible.First(node => node.Kind == NodeKind.Unique);

            // Dispatch the same pair of native bound key events as Robust DoGuiEvent.
            // Keep the entire gesture on one client thread to avoid a wall-clock
            // timeout between clicks caused by a suspended integration test process.
            void Click(GenomeNode node)
            {
                var pixel = Point(node);
                var relative = pixel / map.UIScale;
                foreach (var state in new[] { BoundKeyState.Down, BoundKeyState.Up })
                {
                    var absolute = pixel + map.GlobalPixelPosition;
                    var args = new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, state,
                        new ScreenCoordinates(absolute, WindowId.Main), true, relative, pixel);
                    type.GetMethod(state == BoundKeyState.Down ? "KeyBindDown" : "KeyBindUp", flags)!
                        .Invoke(map, [args]);
                }
            }

            Click(target);
            Assert.That(model.Plan, Does.Contain(target.Id));
            var path = model.PathQuote(target.Id)!.Steps.Select(step => step.NodeId).ToArray();
            Click(side);
            Assert.That(model.Plan, Does.Contain(side.Id));
            Assert.That(path, Does.Not.Contain(side.Id));
            Assert.That(requests, Is.Empty, "single click only edits the local draft");
            Click(target);
            Click(target);
            Assert.That(requests.Count, Is.EqualTo(1));
            Assert.That(requests[0].ExecuteImmediately, Is.True);
            Assert.That(requests[0].ExpectedOrderedPath, Is.EqualTo(path));
            Assert.That(requests[0].OrderedPlan, Does.Not.Contain(side.Id));
            Assert.That(confirmations, Is.Empty);
            Assert.That(model.Owned, Is.EquivalentTo(new[] { "root" }),
                "animation and local click must not learn anything before new server state");
            window.RejectPurchase(requests[0].RequestId, "price changed");

            Click(side);
            window.SetSnapshot(Snapshot("replacement", 2));
            Click(side);
            Assert.That(requests.Count, Is.EqualTo(1), "different samples cannot form a double click");
            Assert.That(model.Plan, Does.Contain(side.Id));
            window.SetSnapshot(Snapshot("one", 3));
            Assert.That(model.Snapshot!.SessionId, Is.EqualTo("replacement"));
            Click(rare);
            Assert.That(Field<Button>("_uniqueStudy").Visible, Is.True);
            Assert.That(model.Plan, Does.Not.Contain(rare.Id));
            Assert.That(requests.Count, Is.EqualTo(1));
            window.Close();
        });
        await pair.CleanReturnAsync();
    }
}
