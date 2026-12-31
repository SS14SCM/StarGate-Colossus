#nullable enable
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Content.Client._Mono.PlantAnalyzer.UI;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Configuration;
using Robust.Shared.Localization;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantAnalyzerViewportTest
{
    [TestCase("ru-RU")]
    [TestCase("en-US")]
    public async Task FirstScanOnNarrowViewportKeepsTitleAndCloseButtonReachable(string culture)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        await pair.Client.WaitAssertion(() =>
        {
            var client = pair.Client;
            var ui = client.ResolveDependency<IUserInterfaceManager>();
            var loc = client.ResolveDependency<ILocalizationManager>();
            var cfg = client.ResolveDependency<IConfigurationManager>();
            var originalCulture = loc.DefaultCulture;
            var originalScale = cfg.GetCVar(Robust.Shared.CVars.DisplayUIScale);
            var originalAuto = ui.RootControl.DisableAutoScaling;
            var originalSize = ui.WindowRoot.Size;
            try
            {
                loc.SetCulture(CultureInfo.GetCultureInfo(culture));
                ui.RootControl.DisableAutoScaling = true;
                cfg.SetCVar(Robust.Shared.CVars.DisplayUIScale, 1.5f);
                // The logical space of a 1024x768 display at 150% UI scale.
                var viewport = new Vector2(1024f / 1.5f, 768f / 1.5f);
                Layout(viewport);
                using var window = new PlantAnalyzerWindow();
                // The exact public entry used by PlantAnalyzerBoundUserInterface.Open.
                window.OpenForScan();
                Layout(viewport);

                Assert.That(window.Resizable, Is.False);
                Assert.That(window.SetSize.X, Is.LessThanOrEqualTo(viewport.X + .1f));
                Assert.That(window.SetSize.Y, Is.LessThanOrEqualTo(viewport.Y + .1f));
                Assert.That(window.Position.X, Is.GreaterThanOrEqualTo(-.1f));
                Assert.That(window.Position.Y, Is.GreaterThanOrEqualTo(-.1f));

                var controls = Descendants(window).ToArray();
                var title = controls.OfType<Label>().Single(c => c.Name == "WindowTitle");
                var close = controls.OfType<TextureButton>().Single(c => c.Name == "CloseButton");
                Assert.That(title.Text, Is.EqualTo(Loc.GetString("plant-analyzer-interface-title")));
                CheckReachable(title);
                CheckReachable(close);
                Assert.That(close.Disabled, Is.False);
                window.Close();
                Assert.That(window.IsOpen, Is.False);

                void CheckReachable(Control control)
                {
                    var position = control.GlobalPosition - ui.WindowRoot.GlobalPosition;
                    Assert.That(control.VisibleInTree && control.Width > 0 && control.Height > 0, Is.True);
                    Assert.That(position.X, Is.GreaterThanOrEqualTo(-.1f));
                    Assert.That(position.Y, Is.GreaterThanOrEqualTo(-.1f));
                    Assert.That(position.X + control.Width, Is.LessThanOrEqualTo(viewport.X + .1f));
                    Assert.That(position.Y + control.Height, Is.LessThanOrEqualTo(viewport.Y + .1f));
                }
            }
            finally
            {
                loc.DefaultCulture = originalCulture!;
                cfg.SetCVar(Robust.Shared.CVars.DisplayUIScale, originalScale);
                ui.RootControl.DisableAutoScaling = originalAuto;
                Layout(originalSize);
            }

            void Layout(Vector2 size)
            {
                ui.WindowRoot.InvalidateMeasure();
                ui.WindowRoot.Measure(size);
                ui.WindowRoot.Arrange(UIBox2.FromDimensions(Vector2.Zero, size));
            }
        });
        await pair.CleanReturnAsync();
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (var child in root.Children)
        {
            yield return child;
            foreach (var nested in Descendants(child))
                yield return nested;
        }
    }
}
