#nullable enable
using System.Globalization;
using Content.Shared._SCM.Botany;
using Robust.Shared.Localization;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantAnalyzerWarningFormattingTest
{
    [TestCase("ru-RU")]
    [TestCase("en-US")]
    public async Task TinyPressureIsNotVacuumAndRoundedBoundsRemainDistinct(string language)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var client = pair.Client;
        var loc = client.ResolveDependency<ILocalizationManager>();
        var original = loc.DefaultCulture!;
        const float pressure = 0.00001f;
        const float reading = 283.001f;
        const float limit = 283.002f;
        try
        {
            await client.WaitAssertion(() =>
            {
                var culture = CultureInfo.GetCultureInfo(language);
                loc.SetCulture(culture);
                var tiny = new AnalyzerWarningReading(AnalyzerWarningKind.LowPressure, pressure, 81f).Localize();
                var vacuum = new AnalyzerWarningReading(AnalyzerWarningKind.LowPressure, 0f, 81f).Localize();
                Assert.That(tiny, Does.Contain(pressure.ToString("R", culture)));
                Assert.That(tiny, Is.Not.EqualTo(vacuum));
                var cold = new AnalyzerWarningReading(AnalyzerWarningKind.Cold, reading, limit).Localize();
                Assert.That(cold, Does.Contain(reading.ToString("R", culture)));
                Assert.That(cold, Does.Contain(limit.ToString("R", culture)));
                Assert.That(new AnalyzerWarningReading(AnalyzerWarningKind.Weeds, 5, 5).Localize(), Does.Contain("≥"));
            });
        }
        finally
        {
            await client.WaitPost(() => loc.SetCulture(original));
        }
        await pair.CleanReturnAsync();
    }
}
