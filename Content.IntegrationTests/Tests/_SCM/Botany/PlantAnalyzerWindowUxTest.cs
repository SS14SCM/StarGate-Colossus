#nullable enable
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Content.Client._Mono.PlantAnalyzer.UI;
using Content.Client._SCM.Botany.UI;
using Content.Shared._Mono.PlantAnalyzer;
using Content.Shared._SCM.Botany;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantAnalyzerWindowUxTest
{
    [TestCase("ru-RU", "Не учитывается")]
    [TestCase("en-US", "Not checked")]
    public async Task UnusedLightAndNoDataCannotMisleadThePlayer(string culture, string unusedLight)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var client = pair.Client;
        var loc = client.ResolveDependency<ILocalizationManager>();
        var map = await pair.CreateTestMap();
        var target = NetEntity.Invalid;
        await pair.Server.WaitAssertion(() =>
        {
            var tray = pair.Server.EntMan.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            target = pair.Server.EntMan.GetNetEntity(tray);
            Assert.That(target, Is.Not.EqualTo(NetEntity.Invalid));
        });
        PlantAnalyzerWindow window = default!;
        CultureInfo? old = null;
        try
        {
            await client.WaitAssertion(() =>
            {
                old = loc.DefaultCulture;
                loc.SetCulture(CultureInfo.GetCultureInfo(culture));

                // Actual server tray, controlled scan payload: no player/PVS dependency in window tests.
                window = new PlantAnalyzerWindow { SetSize = new Vector2(760, 520) };
                window.Open();
                var controls = Descendants(window).ToArray();
                var light = controls.OfType<BotanyMetricControl>().Single(c => c.Name == "Light");
                var lightValue = Descendants(light).OfType<Label>().Single(c => c.Name == "Value");
                var endurance = controls.OfType<Label>().Single(c => c.Name == "Endurance");
                var delta = controls.OfType<Label>().Single(c => c.Name == "EnduranceDelta");
                var noData = controls.OfType<Label>().Single(c => c.Name == "NoData");
                var recipe = controls.OfType<BoxContainer>().Single(c => c.Name == "Chemicals");
                var warnings = controls.OfType<BoxContainer>().Single(c => c.Name == "Warnings");

                PlantAnalyzerScannedSeedPlantInformation Scan(float current) => new()
                {
                    TargetEntity = target, IsTray = true, ProductPrototype = "FoodTomato",
                    SeedName = "plant-analyzer-unknown-plant",
                    Endurance = current, BaseEndurance = 40, HasBase = true,
                    GrowthStages = 6, GrowthStage = 3, Age = 8, NextHarvestAge = 12,
                    Health = 38, Yield = 4, BaseYield = 3,
                    IdealLight = 7, LightTolerance = 3, IdealHeat = 293, HeatTolerance = 10,
                    LowPressureTolerance = 81, HighPressureTolerance = 121,
                    Chemicals = [new BotanyReagentEntry("Nutriment", 2.25f)],
                    Warnings = ["botany-ui-warning-toxins"],
                };

                using (Assert.EnterMultipleScope())
                {
                    Assert.That(window.Resizable, Is.False);
                    Assert.That(noData.VisibleInTree, Is.True);
                    Assert.That(endurance.VisibleInTree, Is.False, "No scan yet: no empty trait table.");

                    window.Populate(Scan(60));
                    window.Measure(window.SetSize);
                    window.Arrange(UIBox2.FromDimensions(Vector2.Zero, window.SetSize));
                    Assert.That(noData.VisibleInTree, Is.False);
                    Assert.That(endurance.VisibleInTree, Is.True);
                    Assert.That(endurance.Text, Is.EqualTo("60"));
                    Assert.That(delta.Text, Is.EqualTo("(+20)"));
                    Assert.That(recipe.VisibleInTree, Is.True);
                    Assert.That(recipe.ChildCount, Is.EqualTo(1));
                    Assert.That(warnings.ChildCount, Is.EqualTo(1));
                    Assert.That(lightValue.Text, Is.EqualTo(unusedLight), "Native growth does not check lighting.");

                    window.Populate(new PlantAnalyzerScannedSeedPlantInformation());
                    Assert.That(noData.VisibleInTree, Is.True);
                    Assert.That(endurance.VisibleInTree, Is.False, "Never display the previous plant's characteristics.");
                    Assert.That(recipe.VisibleInTree, Is.False, "Never display the previous plant's chemistry.");
                    Assert.That(warnings.VisibleInTree, Is.False, "Never display the previous plant's warnings.");

                    window.Populate(Scan(75));
                    Assert.That(noData.VisibleInTree, Is.False);
                    Assert.That(endurance.VisibleInTree, Is.True);
                    Assert.That(endurance.Text, Is.EqualTo("75"));
                    Assert.That(delta.Text, Is.EqualTo("(+35)"));
                    Assert.That(recipe.VisibleInTree, Is.True);

                    window.Populate(new PlantAnalyzerScannedSeedPlantInformation { TargetEntity = NetEntity.Invalid });
                    Assert.That(noData.VisibleInTree, Is.True);
                    Assert.That(endurance.VisibleInTree, Is.False);
                    Assert.That(recipe.VisibleInTree, Is.False);
                }
            });
        }
        finally
        {
            await client.WaitPost(() =>
            {
                window?.Close();
                if (old != null)
                    loc.SetCulture(old);
            });
        }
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
