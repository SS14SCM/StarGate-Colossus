using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Client._SCM.Botany.UI;
using Content.Shared._SCM.Botany.Selection;
using Content.Shared._SCM.Botany.Selection.Effects;
using Content.Shared._SCM.Botany.Selection.Map;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantSelectorWindowTest
{
    [TestCase(1280, 720, 1f, "en-US")]
    [TestCase(1366, 768, 1.25f, "ru-RU")]
    [TestCase(1024, 768, 1.5f, "ru-RU")]
    public async Task UniqueActionsAndLongReadingsStayWithinFixedPanels(int pixelWidth, int pixelHeight, float scale, string culture)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var graph = GenomeUniqueLeaves.AttachConfiguredLeaves(
            GenomeMapGenerator.Generate("visual", "tomato",
                [new SpeciesTransition("tomato", "blueTomato")], EffectCatalog.GeneratorProperties),
            EffectCatalog.UniqueProperties);
        Assert.That(graph.Nodes.Count(n => n.Kind == NodeKind.Unique), Is.EqualTo(3));
        Assert.That(graph.Nodes.Count(n => n.Kind == NodeKind.Transition), Is.EqualTo(1));
        foreach (var node in graph.Nodes.Where(n => n.Kind == NodeKind.Unique))
            Assert.That(graph.Edges.Any(e => e.From == node.Id || e.To == node.Id), Is.False);
        var client = pair.Client;
        await client.WaitAssertion(() =>
        {
            var loc = client.ResolveDependency<ILocalizationManager>();
            var original = loc.DefaultCulture;
            try
            {
                loc.SetCulture(System.Globalization.CultureInfo.GetCultureInfo(culture));
                var ui = client.ResolveDependency<IUserInterfaceManager>();
                ui.RootControl.DisableAutoScaling = true;
                client.ResolveDependency<IConfigurationManager>().SetCVar(Robust.Shared.CVars.DisplayUIScale, scale);
                var viewport = new Vector2(pixelWidth / scale, pixelHeight / scale);
                var parent = ui.WindowRoot;
                parent.Measure(viewport);
                parent.Arrange(UIBox2.FromDimensions(Vector2.Zero, viewport));
                using var window = new PlantSelectorWindow();
                window.Open(Vector2.Zero);
                T Get<T>(string field) where T : class => (T)typeof(PlantSelectorWindow)
                    .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                var model = Get<SelectorWindowModel>("_model");
                var mapControl = Get<SelectorGenomeMapControl>("_map");
                var balance = Get<Label>("_balance");
                var cost = Get<Label>("_cost");
                var rest = Get<Label>("_rest");
                var choice = Get<OptionButton>("_synthesisChoice");
                var rare = Get<Button>("_uniqueStudy");
                var selectedLabel = choice.Children.OfType<BoxContainer>().Single().Children.OfType<Label>().Single();
                var longest = client.ResolveDependency<IPrototypeManager>().EnumeratePrototypes<ReagentPrototype>()
                    .OrderByDescending(r => r.LocalizedName.Length).First();
                var stats = new GamePlantStats(3, 10, 10, 4, 25, 100, null, null, null, GenomeHarvestMode.Repeat, false);
                var baseline = new GameGenomeBaseline(graph.SpeciesId, null, stats,
                    [new RecipeEntry(longest.ID, new GenomeRecipeQuantity { Min = 1, Max = 3, PotencyDivisor = 20 }, false)]);
                // Use the real generated map including detached unique nodes; only the
                // very long existing reagent label and largest supported physical stock
                // are stress fixtures, not a forged purchase or changed game rules.
                var stock = BigInteger.Parse("9876543210987654321098765432109876543210");
                SelectorWindowSnapshot Snapshot(BigInteger count, long version) =>
                    new("visual", "sample", "revision", version, graph, "Томат", baseline, stats,
                        2, 1, 0, ["root"], count / 100, true, ExactMutagenCents: count,
                        UniquePrices: [new SelectorUniquePriceWire("unique-synthesis", "SCMAurelin", 6000)],
                        StoredReagents: [new SelectorStoredWire("SCMAurelin", "123456789012345678901")]);

                void Layout()
                {
                    window.InvalidateMeasure();
                    window.Measure(window.SetSize);
                    window.Arrange(UIBox2.FromDimensions(Vector2.Zero, window.SetSize));
                }
                window.SetSnapshot(Snapshot(12000, 1));
                Layout();
                var adjacent = graph.Edges.First(e => e.From == "root" || e.To == "root");
                var chosen = adjacent.From == "root" ? adjacent.To : adjacent.From;
                Assert.That(model.Toggle(chosen, false), Is.Not.Null);
                typeof(PlantSelectorWindow).GetMethod("OnMapNodeClicked", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window, ["unique-synthesis"]);
                Layout();
                // The real two-dimensional native control contains all ordinary nodes,
                // transition and isolated unique leaves. Its search is not a second map.
                var search = Get<LineEdit>("_search");
                Assert.That(mapControl.SearchMatchCount, Is.EqualTo(graph.Nodes.Count));
                search.SetText("abcdef-unlikely-word-012345", invokeEvent: true);
                Assert.That(mapControl.SearchMatchCount, Is.Zero);
                search.SetText("", invokeEvent: true);
                Assert.That(mapControl.SearchMatchCount, Is.EqualTo(graph.Nodes.Count));
                var oldMap = mapControl.Size;
                var oldBalance = balance.Size;
                window.SetSnapshot(Snapshot(stock, 2));
                Layout();

                // Use the target HUD theme, not the donor global stylesheet.
                Assert.That(rare.Visible && rare.HasStyleClass("SCMConsoleButton"), Is.True);
                Assert.That(choice.HasStyleClass("SCMConsoleButton"), Is.True);
                Assert.That(choice.OptionStyleClasses, Does.Contain("SCMConsoleButton"));
                Assert.That(choice.ToolTip, Is.EqualTo(longest.LocalizedName));
                Assert.That(selectedLabel.ClipText, Is.True);
                Assert.That(mapControl.Size, Is.EqualTo(oldMap));
                Assert.That(balance.Size, Is.EqualTo(oldBalance));
                Assert.That(window.Width, Is.LessThanOrEqualTo(viewport.X + .1f));
                Assert.That(window.Height, Is.LessThanOrEqualTo(viewport.Y + .1f));

                var exact = Loc.GetString("plant-selector-window-amount", ("value",
                    SelectorWindowModel.FormatStoredMutagen(stock, System.Globalization.CultureInfo.CurrentCulture)));
                Assert.That(balance.Text, Is.EqualTo(exact));
                Assert.That(balance.ToolTip, Does.StartWith(exact + "\n"));
                Assert.That(cost.ToolTip, Is.EqualTo(cost.Text));
                Assert.That(rest.ToolTip, Is.EqualTo(rest.Text));
                foreach (var label in new[] { balance, cost, rest, selectedLabel })
                {
                    Assert.That(label.ClipText, Is.True);
                    Assert.That(label.Position.X + label.Width, Is.LessThanOrEqualTo(label.Parent!.Width + .1f),
                        "A long label must not extend past its assigned panel.");
                }
                window.Close();
            }
            finally
            {
                loc.DefaultCulture = original!;
            }
        });
        await pair.CleanReturnAsync();
    }
}
