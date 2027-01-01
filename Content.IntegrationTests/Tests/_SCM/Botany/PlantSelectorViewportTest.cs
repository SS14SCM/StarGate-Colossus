#nullable enable
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Client._SCM.Botany.UI;
using Content.Client.Stylesheets;
using Content.Shared._SCM.Botany.Selection.Effects;
using Content.Shared._SCM.Botany.Selection.Map;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Configuration;
using Robust.Shared.Localization;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantSelectorViewportTest
{
    [TestCase("ru-RU")]
    [TestCase("en-US")]
    public async Task NarrowViewportScrollsBothAxesAndRestoresNativeDesktop(string culture)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var graph = GenomeUniqueLeaves.AttachConfiguredLeaves(
            GenomeMapGenerator.Generate("viewport", "tomato", [], EffectCatalog.GeneratorProperties),
            EffectCatalog.UniqueProperties);

        await pair.Client.WaitAssertion(() =>
        {
            var client = pair.Client;
            var ui = client.ResolveDependency<IUserInterfaceManager>();
            var loc = client.ResolveDependency<ILocalizationManager>();
            var original = loc.DefaultCulture;
            try
            {
                loc.SetCulture(CultureInfo.GetCultureInfo(culture));
                ui.RootControl.DisableAutoScaling = true;
                client.ResolveDependency<IConfigurationManager>().SetCVar(Robust.Shared.CVars.DisplayUIScale, 1f);

                void Viewport(Vector2 size)
                {
                    ui.WindowRoot.Measure(size);
                    ui.WindowRoot.Arrange(UIBox2.FromDimensions(Vector2.Zero, size));
                }

                var desktop = new Vector2(1280, 720);
                Viewport(desktop);
                using var window = new PlantSelectorWindow();
                window.Open(Vector2.Zero);
                var stats = new GamePlantStats(3, 10, 10, 4, 25, 100, 1, 1, 4, GenomeHarvestMode.Repeat, false);
                window.SetSnapshot(new SelectorWindowSnapshot("window", "plant", "revision", 1, graph, "Tomato",
                    new GameGenomeBaseline(graph.SpeciesId, null, stats, null), stats, 0, 0, 0, ["root"], 1000, true));

                void Layout()
                {
                    window.InvalidateMeasure();
                    window.Measure(window.SetSize);
                    window.Arrange(UIBox2.FromDimensions(Vector2.Zero, window.SetSize));
                }

                Layout();
                var outer = window.ContentsContainer.Children.OfType<ScrollContainer>().Single();
                var columns = outer.Children.OfType<BoxContainer>().Single();
                var vertical = outer.Children.OfType<VScrollBar>().Single();
                var horizontal = outer.Children.OfType<HScrollBar>().Single();
                var desktopSize = window.SetSize;
                Assert.That(window.MinSize.X, Is.GreaterThanOrEqualTo(420));
                Assert.That(window.MinSize.Y, Is.GreaterThanOrEqualTo(360));
                Assert.That(vertical.Visible || horizontal.Visible, Is.False,
                    "Outer scrollbars must stay hidden on an ordinary desktop.");

                T Field<T>(string field) where T : class => (T) typeof(PlantSelectorWindow)
                    .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                var resources = client.ResolveDependency<IResourceCache>();
                void NativeFont(RichTextLabel label, string style, Font expected)
                {
                    label.ForceRunStyleUpdate();
                    Assert.That(label.HasStyleClass(style), Is.True);
                    Assert.That(label.TryGetStyleProperty<Font>(Label.StylePropertyFont, out var actual), Is.True);
                    Assert.That(actual!.GetHeight(1f), Is.EqualTo(expected.GetHeight(1f)));
                    Assert.That(actual.GetAscent(1f), Is.EqualTo(expected.GetAscent(1f)));
                    Assert.That(actual.GetLineHeight(1f), Is.EqualTo(expected.GetLineHeight(1f)));
                }

                NativeFont(Field<RichTextLabel>("_specimen"), "SCMConsoleHeaderLabel", LobbyHudStyles.UiFont(resources, 9));
                NativeFont(Field<RichTextLabel>("_forecast"), "SCMConsoleCaption", LobbyHudStyles.MonoFont(resources, 8));
                NativeFont(Field<RichTextLabel>("_nodeDescription"), "SCMConsoleValue", LobbyHudStyles.MonoMediumFont(resources, 9));

                var narrow = new Vector2(300, 200);
                Viewport(narrow);
                Layout();
                Assert.That(window.Width, Is.LessThanOrEqualTo(narrow.X + .1f));
                Assert.That(window.Height, Is.LessThanOrEqualTo(narrow.Y + .1f));
                Assert.That(vertical.Visible && horizontal.Visible, Is.True,
                    "A viewport below the readable map size must expose both native scrollbars.");
                Assert.That(columns.Height, Is.GreaterThanOrEqualTo(320));
                Assert.That(Field<SelectorGenomeMapControl>("_map").Height, Is.GreaterThanOrEqualTo(250));

                // Reach the off-screen lower and right sections, rather than clipping them.
                outer.SetScrollValue(new Vector2(columns.Width, columns.Height));
                // ScrollContainer invalidates its own arrangement, not its ancestors.
                // This synchronous fixture does not run the next UI frame that normally
                // drains the arrange queue. Arrange the invalidated container in the
                // same rectangle its plain ContentsContainer parent assigned it.
                Assert.That(outer.IsArrangeValid, Is.False);
                outer.Arrange(UIBox2.FromDimensions(Vector2.Zero, window.ContentsContainer.Size));
                Assert.That(outer.IsArrangeValid, Is.True);
                var offset = outer.GetScrollValue();
                Assert.That(offset.Y, Is.GreaterThan(0));
                Assert.That(offset.X, Is.GreaterThan(0));
                Assert.That(columns.Position.Y, Is.EqualTo(-offset.Y).Within(.1f));
                Assert.That(columns.Position.X, Is.EqualTo(-offset.X).Within(.1f));

                Viewport(desktop);
                Layout();
                Assert.That(window.SetSize, Is.EqualTo(desktopSize));
                Assert.That(vertical.Visible || horizontal.Visible, Is.False);
                Assert.That(outer.GetScrollValue(), Is.EqualTo(Vector2.Zero),
                    "Previously scrolled content must no longer be displaced when everything fits.");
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
