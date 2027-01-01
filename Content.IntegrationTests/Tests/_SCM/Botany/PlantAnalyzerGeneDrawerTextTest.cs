#nullable enable
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Content.Client._Mono.PlantAnalyzer.UI;
using Content.Client._SCM.Botany.UI;
using Content.Shared._SCM.Botany;
using Content.Shared._Mono.PlantAnalyzer;
using Robust.Shared.GameObjects;
using Robust.Client.UserInterface;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantAnalyzerGeneDrawerTextTests
{
    [TestCase("ru-RU")]
    [TestCase("en-US")]
    public async Task ClickingConditionCardsAndRangeBoundsOpensGeneBank(string language)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var client = pair.Client;
        var ui = client.ResolveDependency<IUserInterfaceManager>();
        var loc = client.ResolveDependency<ILocalizationManager>();
        var previous = loc.DefaultCulture!;
        var culture = CultureInfo.GetCultureInfo(language);
        var map = await pair.CreateTestMap();
        var target = NetEntity.Invalid;
        await pair.Server.WaitAssertion(() => target = pair.Server.EntMan.GetNetEntity(
            pair.Server.EntMan.SpawnAttachedTo("hydroponicsTray", map.GridCoords)));
        var state = new PlantAnalyzerScannedSeedPlantInformation
        {
            IsTray = true, CanEdit = true, GeneRevision = 42, TargetEntity = target,
            SeedName = "plant-analyzer-unknown-plant", ProductPrototype = "FoodCoffee",
            Genes = new()
            {
                [PlantGene.Production] = 1, [PlantGene.WaterConsumption] = .12345678f,
                [PlantGene.NutrientConsumption] = .5f, [PlantGene.LowHeatTolerance] = 280,
                [PlantGene.HighHeatTolerance] = 310, [PlantGene.LowPressureTolerance] = 81,
                [PlantGene.HighPressureTolerance] = 121, [PlantGene.WeedTolerance] = 10,
                [PlantGene.PestTolerance] = 7, [PlantGene.ToxinsTolerance] = 4,
            },
        };
        PlantAnalyzerWindow window = default!;
        AnalyzerGeneDrawer drawer = default!;
        var actions = new List<PlantGeneMessage>();
        try
        {
            await client.WaitAssertion(() =>
            {
                loc.SetCulture(culture);
                // SetCulture skips cultures with the same name, even if Windows
                // provided a different NumberFormat for the initial culture.
                loc.DefaultCulture = culture;
                window = new PlantAnalyzerWindow();
                window.OnGeneAction += actions.Add;
                window.OpenCentered();
                window.Populate(state);
                drawer = ui.WindowRoot.Children.OfType<AnalyzerGeneDrawer>().Single();
            });
            await pair.RunTicksSync(5);
            foreach (var gene in state.Genes.Keys.Where(g => g != PlantGene.Production))
            {
                Control row = default!;
                await client.WaitAssertion(() =>
                {
                    var key = $"botany-gene-{gene.ToString().ToLowerInvariant()}";
                    Assert.That(loc.GetString(key), Is.Not.EqualTo(key));
                    var cardName = gene switch
                    {
                        PlantGene.LowHeatTolerance or PlantGene.HighHeatTolerance => "Temperature",
                        PlantGene.LowPressureTolerance or PlantGene.HighPressureTolerance => "Pressure",
                        _ => gene + "Row",
                    };
                    var card = Descendants(window).OfType<BotanyMetricControl>()
                        .SingleOrDefault(c => c.Name == cardName)!;
                    Assert.That(card, Is.Not.Null, $"{gene} should be presented in a native metric card.");
                    Assert.That(card.PanelOverride, Is.TypeOf<StyleBoxFlat>());
                    Assert.That(card.Height, Is.GreaterThanOrEqualTo(32), "A card has a title and a separate reading.");
                    Assert.That(card.FindControl<Control>("Accent").VisibleInTree, Is.True);
                    var title = card.FindControl<Control>("Title");
                    row = gene switch
                    {
                        PlantGene.LowHeatTolerance or PlantGene.LowPressureTolerance => card.FindControl<Control>("LowerRow"),
                        PlantGene.HighHeatTolerance or PlantGene.HighPressureTolerance => card.FindControl<Control>("UpperRow"),
                        _ => card,
                    };
                    var reading = row == card ? card.FindControl<Control>("Value") : row;
                    Assert.That(reading.GlobalPosition.Y, Is.GreaterThanOrEqualTo(title.GlobalPosition.Y + title.Height - .1f));
                    Assert.That(reading.GlobalPosition.X + reading.Width, Is.LessThanOrEqualTo(card.GlobalPosition.X + card.Width + .1f));
                    Assert.That(row, Is.Not.Null, $"{gene} must have its own selectable control.");
                    Assert.That(row.VisibleInTree, Is.True);
                    Assert.That(row.MouseFilter, Is.EqualTo(Control.MouseFilterMode.Stop));
                });
                await Click(() => row);
                await client.WaitAssertion(() =>
                {
                    Assert.That(drawer.Expanded, Is.True, "Clicking a condition opens the gene bank directly.");
                    Assert.That(drawer.FindControl<RichTextLabel>("Trait").ToolTip,
                        Does.Contain(state.Genes[gene].ToString("G", culture)));
                    Assert.That(drawer.FindControl<Button>("Capture").Disabled, Is.False);
                });
                await Click(() => drawer.FindControl<Button>("Capture"));
            }
            await client.WaitAssertion(() =>
            {
                Assert.That(Descendants(drawer).OfType<OptionButton>(), Is.Empty, "No duplicate gene picker.");
                Assert.That(actions.Select(a => (a.Action, a.Gene)),
                    Is.EqualTo(state.Genes.Keys.Where(g => g != PlantGene.Production)
                        .Select(g => (PlantGeneAction.Capture, g))));
            });
        }
        finally
        {
            await client.WaitAssertion(() =>
            {
                window?.Close();
                loc.DefaultCulture = previous;
            });
        }
        await pair.CleanReturnAsync();

        static IEnumerable<Control> Descendants(Control root)
        {
            foreach (var child in root.Children)
            {
                yield return child;
                foreach (var descendant in Descendants(child))
                    yield return descendant;
            }
        }

        async Task Click(Func<Control> find)
        {
            Control control = default!;
            ScreenCoordinates coords = default;
            await client.WaitAssertion(() =>
            {
                control = find();
                coords = new ScreenCoordinates(control.GlobalPixelPosition + control.PixelSize / 2f, WindowId.Main);
            });
            foreach (var key in new[] { BoundKeyState.Down, BoundKeyState.Up })
                await client.DoGuiEvent(control, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick,
                    key, coords, default, Vector2.Zero, Vector2.Zero));
            await pair.RunTicksSync(5);
        }
    }

    [TestCase("ru-RU")]
    [TestCase("en-US")]
    public async Task GeneDrawerWrapsLongReadingsAndKeepsExactSample(string language)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var client = pair.Client;
        var ui = client.ResolveDependency<IUserInterfaceManager>();
        var loc = client.ResolveDependency<ILocalizationManager>();
        var originalCulture = loc.DefaultCulture!;
        var culture = CultureInfo.GetCultureInfo(language);
        const float current = 3.7471404f;
        const float first = 3.1249012f;
        const float second = 3.124902f;
        var map = await pair.CreateTestMap();
        NetEntity target = NetEntity.Invalid;
        await pair.Server.WaitAssertion(() => target = pair.Server.EntMan.GetNetEntity(
            pair.Server.EntMan.SpawnAttachedTo("hydroponicsTray", map.GridCoords)));
        var state = new PlantAnalyzerScannedSeedPlantInformation
        {
            TargetEntity = target,
            IsTray = true,
            SeedName = "plant-analyzer-unknown-plant",
            ProductPrototype = "FoodTomato",
            CanEdit = true,
            GeneRevision = 42,
            Genes = new() { [PlantGene.Production] = current },
            ExtractedGenes = [PlantGene.Production],
            Bank = [new(PlantGene.Production, first, 1), new(PlantGene.Production, second, 2)],
        };
        PlantAnalyzerWindow window = default!;
        AnalyzerGeneDrawer drawer = default!;
        var actions = new List<PlantGeneMessage>();

        try
        {
            await client.WaitAssertion(() =>
            {
                loc.SetCulture(culture);
                // SetCulture skips cultures with the same name, even if Windows
                // provided a different NumberFormat for the initial culture.
                loc.DefaultCulture = culture;
                window = new PlantAnalyzerWindow();
                window.OnGeneAction += actions.Add;
                window.OpenCentered();
                window.Populate(state);
                drawer = ui.WindowRoot.Children.OfType<AnalyzerGeneDrawer>().Single();
            });
            await pair.RunTicksSync(5);
            await Click(() => drawer.FindControl<Button>("Toggle"));
            await Click(() => window.FindControl<Control>("ProductionRow"));

            BaseButton selected = default!;
            await client.WaitAssertion(() =>
            {
                Assert.That(drawer.Expanded, Is.True);
                Assert.That(drawer.FindControl<Button>("Capture").Disabled, Is.True,
                    "An extracted trait stays non-extractable.");
                var entries = drawer.FindControl<BoxContainer>("BankList").Children.OfType<BaseButton>().ToArray();
                Assert.That(entries.Length, Is.EqualTo(2), "Rounded values do not merge distinct bank entries.");
                selected = entries[1];
            });
            await Click(() => selected);
            await client.WaitAssertion(() =>
            {
                Assert.That(selected.Pressed, Is.True);
                Assert.That(drawer.FindControl<Button>("Apply").Disabled, Is.False);
            });
            await Click(() => drawer.FindControl<Button>("Apply"));

            await client.WaitAssertion(() =>
            {
                Assert.That(actions.Count, Is.EqualTo(1));
                Assert.That(actions[0].Action, Is.EqualTo(PlantGeneAction.Apply));
                Assert.That(actions[0].Gene, Is.EqualTo(PlantGene.Production));
                Assert.That(actions[0].Value, Is.EqualTo(second), "The selected sample must keep full float precision.");

                var pane = drawer.FindControl<PanelContainer>("Pane");
                var trait = drawer.FindControl<Control>("Trait");
                var cost = drawer.FindControl<Control>("Cost");
                var preview = drawer.FindControl<Control>("Preview");
                var capture = drawer.FindControl<Button>("Capture");
                var apply = drawer.FindControl<Button>("Apply");
                var nativeWidth = pane.SetWidth;

                // Measure the actual drawer and its children, not merely the
                // localized strings: the old fixed 18px labels cut the text.
                Layout(190);
                Assert.That(cost.Height, Is.GreaterThan(18), $"{language}: the long extraction notice must wrap.");
                Assert.That(trait.Height, Is.GreaterThan(18), $"{language}: the selected characteristic must wrap.");
                Assert.That(preview.Height, Is.GreaterThan(18), $"{language}: the transfer preview must wrap.");
                AssertWithinPane(trait);
                AssertWithinPane(cost);
                AssertWithinPane(preview);
                AssertWithinPane(selected);
                Assert.That(cost.GlobalPosition.Y + cost.Height, Is.LessThanOrEqualTo(capture.GlobalPosition.Y + 0.1f));
                Assert.That(preview.GlobalPosition.Y + preview.Height, Is.LessThanOrEqualTo(apply.GlobalPosition.Y + 0.1f));

                var gene = loc.GetString("botany-gene-production");
                var expectedTrait = loc.GetString("botany-gene-base-value",
                    ("value", current.ToString("0.##", culture)), ("gene", gene));
                var expectedCost = loc.GetString("botany-gene-donor-extracted");
                var expectedPreview = loc.GetString("botany-gene-base-preview",
                    ("before", current.ToString("0.##", culture)), ("after", second.ToString("0.##", culture)), ("gene", gene));
                Assert.That(Text(trait), Is.EqualTo(expectedTrait));
                Assert.That(Text(cost), Is.EqualTo(expectedCost));
                Assert.That(Text(preview), Is.EqualTo(expectedPreview));
                Assert.That(trait.ToolTip, Does.Contain(current.ToString("G", culture)));
                Assert.That(cost.ToolTip, Is.EqualTo(expectedCost));
                Assert.That(preview.ToolTip, Does.Contain(second.ToString("G", culture)));
                Assert.That(selected.ToolTip, Does.Contain(second.ToString("G", culture)));

                // Neighboring long localized read-only notices must also remain visible.
                window.Populate(state.ReadOnlyCopy(43));
                Layout(190);
                var readOnly = loc.GetString("botany-gene-readonly");
                Assert.That(Text(cost), Is.EqualTo(readOnly));
                Assert.That(cost.ToolTip, Is.EqualTo(readOnly));
                Assert.That(cost.Height, Is.GreaterThanOrEqualTo(18));
                AssertWithinPane(cost);
                Assert.That(capture.Disabled, Is.True);
                Assert.That(apply.Disabled, Is.True);

                Layout(nativeWidth);

                void Layout(float width)
                {
                    pane.SetWidth = width;
                    var size = new Vector2(drawer.DrawerWidth, window.Height);
                    drawer.SetSize = size;
                    drawer.InvalidateMeasure();
                    drawer.Measure(size);
                    drawer.Arrange(UIBox2.FromDimensions(drawer.Position, size));
                }

                void AssertWithinPane(Control control)
                {
                    Assert.That(control.GlobalPosition.X, Is.GreaterThanOrEqualTo(pane.GlobalPosition.X - 0.1f));
                    Assert.That(control.GlobalPosition.X + control.Width,
                        Is.LessThanOrEqualTo(pane.GlobalPosition.X + pane.Width + 0.1f));
                    Assert.That(control.Height, Is.GreaterThanOrEqualTo(control.DesiredSize.Y - 0.1f));
                }
            });
        }
        finally
        {
            await client.WaitAssertion(() =>
            {
                window?.Close();
                loc.DefaultCulture = originalCulture;
            });
        }
        await pair.CleanReturnAsync();

        static string? Text(Control control) => control switch
        {
            Label label => label.Text,
            RichTextLabel rich => rich.GetMessage(),
            _ => throw new InvalidOperationException($"Unexpected gene drawer control {control.GetType().Name}"),
        };

        async Task Click(Func<Control> find)
        {
            Control control = default!;
            ScreenCoordinates coords = default;
            await client.WaitAssertion(() =>
            {
                control = find();
                coords = new ScreenCoordinates(control.GlobalPixelPosition + control.PixelSize / 2f, WindowId.Main);
            });
            foreach (var key in new[] { BoundKeyState.Down, BoundKeyState.Up })
                await client.DoGuiEvent(control, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick,
                    key, coords, default, Vector2.Zero, Vector2.Zero));
            await pair.RunTicksSync(5);
        }
    }
}
