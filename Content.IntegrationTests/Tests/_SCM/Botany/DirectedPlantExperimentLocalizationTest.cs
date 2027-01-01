#nullable enable
using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Utility;
using Content.Client.Guidebook;
using Content.Client.Guidebook.Richtext;
using Content.Shared._SCM.Botany;
using Content.Shared.Guidebook;
using Robust.Shared.ContentPack;
using Robust.Shared.Localization;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class DirectedPlantExperimentLocalizationTest
{
    [TestCase("ru-RU", "усвоено", "мята", "можжевельник")]
    [TestCase("en-US", "absorbed", "mint", "juniper")]
    public async Task AnalyzerAndGuideDisplayLocalizedExperiments(string language, string absorbed, string mint, string juniper)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var client = pair.Client;
        var loc = client.ResolveDependency<ILocalizationManager>();
        var original = loc.DefaultCulture!;
        try
        {
            await client.WaitAssertion(() =>
            {
                loc.SetCulture(CultureInfo.GetCultureInfo(language));
                var dose = new PlantExperimentReading("seeds-meatwheat-name", PlantExperimentKind.Absorb,
                    0, 0, 4, 9, 0f, 0f, 0f, 0f, false, false, false, Reagent: "UncookedAnimalProteins");
                var text = dose.Localize();
                Assert.That(text, Does.Contain(absorbed).And.Contain("4/9"));
                Assert.That(text, Does.Not.Contain("reagent-name-").And.Not.Contain("botany-analyzer-experiment-"));

                Assert.That(Loc.GetString("seeds-mint-name"), Is.EqualTo(mint));
                Assert.That(Loc.GetString("seeds-juniper-name"), Is.EqualTo(juniper));

                foreach (var hint in new[] { "monkanana", "papercane", "laughin-pea", "rainbow", "extradimensional-orange" })
                {
                    var key = "botany-analyzer-experiment-" + hint;
                    var item = dose with { Kind = PlantExperimentKind.Item, ItemHint = key };
                    var message = item.Localize();
                    Assert.That(message, Does.Contain(Loc.GetString(key)).And.Not.Contain(key));
                }

                var protos = client.ResolveDependency<IPrototypeManager>();
                var guide = protos.Index(new ProtoId<GuideEntryPrototype>("ColossusBotany"));
                var resources = client.ResolveDependency<IResourceManager>();
                using var reader = resources.ContentFileReadText(guide.Text);
                var documentText = reader.ReadToEnd();
                var parser = client.ResolveDependency<DocumentParsingManager>();
                foreach (var section in new[] { "title", "intro", "pollen", "absorb", "items", "cold" })
                {
                    var key = "botany-directed-extra-" + section;
                    var tag = $"<GuideLocalizedText Key=\"{key}\"/>";
                    Assert.That(documentText, Does.Contain(tag));
                    Assert.That(Loc.GetString(key), Is.Not.EqualTo(key));
                    using var document = new Document();
                    Assert.That(parser.TryAddMarkup(document, $"<Document>{tag}</Document>"), Is.True);
                    var controls = Descendants(document).ToArray();
                    Assert.That(controls.Any(x => x.GetType().Name == "GuidebookError"), Is.False);
                    var localized = controls.OfType<RichTextLabel>().Single(x => x.GetType().Name == "GuideLocalizedText");
                    Assert.That(localized.GetMessage(), Is.EqualTo(FormattedMessage.FromUnformatted(Loc.GetString(key)).ToMarkup()));
                }
            });
        }
        finally
        {
            await client.WaitPost(() => loc.SetCulture(original));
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