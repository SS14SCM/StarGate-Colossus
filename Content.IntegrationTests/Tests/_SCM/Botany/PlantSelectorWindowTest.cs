#nullable enable
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Content.Client._SCM.Botany.UI;
using Content.Shared._SCM.Botany.Selection;
using Content.Shared.Chemistry.Reagent;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantSelectorWindowTest
{
    [TestCase("ru-RU", "Уникальный", "Селекция", 440, 350)]
    [TestCase("en-US", "Unique", "Selection", 690, 480)]
    public async Task PlanAndStudyOnlyTheSelectedPath(string culture, string searchText, string title, int width, int height)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var client = pair.Client;
        var loc = client.ResolveDependency<ILocalizationManager>();
        var map = new RoundSelectionMaps(12, 41, ["tomato"]).Get("tomato");
        var state = SelectionProgress.Start(map);
        var target = map.Nodes.Last(n => n.Tier == SelectionTier.Keystone).Id;
        var path = state.PathTo(target).ToArray();
        var side = map.Neighbors[0].First(id => !path.Contains(id));
        var rare = map.Nodes.First(n => n.Tier == SelectionTier.Unique).Id;
        var synth = map.Nodes.Single(n => n.Trait == SelectionTrait.SelectiveSynthesis).Id;
        var plans = new List<(int Serial, int[] Ids, string? Reagent)>();
        var purchases = new List<int>();
        PlantSelectorWindow window = default!;
        PlantSelectionCanvas canvas = default!;
        Button buy = default!, next = default!;
        LineEdit search = default!;
        OptionButton chooser = default!;
        CultureInfo? old = null;
        PlantSelectorUiState Snapshot(int serial = 0, int[]? nodes = null, bool affordable = false, int session = 1,
            string[]? choices = null, string? quoted = null) => new()
        {
            Session = session, RoundId = 12, LayoutSeed = 41, SpeciesId = "tomato", Owned = 1, Revision = 0,
            PlanSerial = serial, QuotedNodes = nodes ?? [], CanPurchase = affordable,
            SynthesisChoices = choices ?? [], QuotedSynthesis = quoted,
            Cost = nodes != null ? new() { [SelectionProgress.Mutagen] = 50 } : new(),
            Stored = new() { [SelectionProgress.Mutagen] = int.MaxValue },
            StoredPrecise = new() { [SelectionProgress.Mutagen] = "123456789012345678901234567890.25" },
        };

        async Task Press(Control control, Vector2 point)
        {
            foreach (var key in new[] { BoundKeyState.Down, BoundKeyState.Up })
            {
                var pixel = (control.GlobalPosition + point) * control.UIScale;
                await client.DoGuiEvent(control, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, key,
                    new ScreenCoordinates(pixel, WindowId.Main), true, point, pixel - control.GlobalPixelPosition));
            }
        }

        async Task Select(int id)
        {
            await client.WaitPost(() => canvas.CenterNode(id));
            await Press(canvas, canvas.Size / 2);
        }

        async Task Choose(string reagent)
        {
            await client.WaitPost(() =>
            {
                window.Measure(window.SetSize);
                window.Arrange(UIBox2.FromDimensions(Vector2.Zero, window.SetSize));
            });
            await Press(chooser, chooser.Size / 2);
            Button option = default!;
            await client.WaitAssertion(() =>
            {
                var name = client.ResolveDependency<IPrototypeManager>().Index<ReagentPrototype>(reagent).LocalizedName;
                option = Descendants(chooser.OptionsScroll).OfType<Button>().Single(b => b.Text == name);
            });
            await Press(option, option.Size / 2);
        }

        try
        {
            await client.WaitAssertion(() =>
            {
                old = loc.DefaultCulture;
                loc.SetCulture(CultureInfo.GetCultureInfo(culture));
                window = new PlantSelectorWindow { SetSize = new Vector2(width, height) };
                window.Plan += (_, _, serial, ids, reagent) => plans.Add((serial, ids, reagent));
                window.Purchase += (_, _, serial) => purchases.Add(serial);
                window.Open();
                window.Update(Snapshot());
                window.Measure(window.SetSize);
                window.Arrange(UIBox2.FromDimensions(Vector2.Zero, window.SetSize));
                var controls = Descendants(window).ToArray();
                canvas = controls.OfType<PlantSelectionCanvas>().Single();
                buy = controls.OfType<Button>().Single(b => b.Name == "BuyPlan");
                next = controls.OfType<Button>().Single(b => b.Name == "NextMatch");
                search = controls.OfType<LineEdit>().Single();
                chooser = controls.OfType<OptionButton>().Single(b => b.Name == "SynthesisReagent");
                Assert.That(chooser.Visible, Is.False);
                Assert.That(window.Title, Does.Contain(title));
                var stock = controls.OfType<RichTextLabel>().Single(label => label.Name == "StoredReagents");
                var separator = CultureInfo.GetCultureInfo(culture).NumberFormat.NumberDecimalSeparator;
                Assert.That(stock.Text, Does.Contain("123456789012345678901234567890" + separator + "25"));
                Assert.That(canvas.Size.X, Is.GreaterThan(210));
                Assert.That(canvas.Size.Y, Is.GreaterThan(70));
                Assert.That(buy.GlobalRect.Bottom, Is.LessThanOrEqualTo(window.GlobalRect.Bottom));
                Assert.That(buy.Disabled, Is.True);
                search.SetText(searchText, invokeEvent: true);
                Assert.That(BitOperations.PopCount(canvas.Matches), Is.EqualTo(3));
                Assert.That(map.Nodes.Where(n => (canvas.Matches & 1UL << n.Id) != 0)
                    .All(n => n.Tier == SelectionTier.Unique && map.Neighbors[n.Id].IsEmpty), Is.True);
            });
            await Press(next, next.Size / 2);
            await client.WaitAssertion(() => Assert.That(canvas.Selected, Is.EqualTo(rare)));
            await Select(target);
            await Select(side);
            var first = plans[0];
            var branched = plans[^1];
            Assert.That(first.Ids, Is.EqualTo(path));
            Assert.That(branched.Ids, Does.Contain(side));
            await client.WaitAssertion(() =>
            {
                window.Update(Snapshot(first.Serial, first.Ids, true));
                Assert.That(buy.Disabled, Is.True, "An old quote must never arm the new plan.");
                window.Update(Snapshot(branched.Serial, branched.Ids, true));
                Assert.That(buy.Disabled, Is.False);
                window.Update(Snapshot(first.Serial, first.Ids, true));
                Assert.That(buy.Disabled, Is.False, "A late stale response must not erase the accepted quote.");
                window.Update(Snapshot(branched.Serial, branched.Ids, false));
                Assert.That(buy.Disabled, Is.True, "Inventory changed before confirmation.");
                Assert.That(canvas.Planned, Is.EqualTo(branched.Ids.Aggregate(0UL, (b, id) => b | 1UL << id)));
            });

            // First click removes an already planned target; second studies its previous path, not the side branch.
            await Select(target);
            await Select(target);
            var only = plans[^1];
            Assert.That(only.Ids, Is.EqualTo(path));
            Assert.That(only.Ids, Does.Not.Contain(side));
            Assert.That(purchases, Is.Empty, "Wait for the exact route to be quoted.");
            await client.WaitAssertion(() =>
            {
                window.Update(Snapshot(only.Serial, only.Ids, true));
                window.Update(Snapshot(only.Serial, only.Ids, true));
                Assert.That(purchases, Is.EqualTo(new[] { only.Serial }), "A duplicate state cannot repeat the purchase.");
                Assert.That(buy.Disabled, Is.True);
            });
            // A re-scan can replace a sample without changing its species, topology or revision.
            // Two single clicks on different samples must not become an auto-purchase on the second sample.
            await Select(side);
            var prior = plans[^1];
            await client.WaitPost(() => window.Update(Snapshot(session: 2)));
            await Select(side);
            var fresh = plans[^1];
            Assert.That(fresh.Ids, Is.EqualTo(new[] { side }));
            await client.WaitAssertion(() =>
            {
                window.Update(Snapshot(fresh.Serial, fresh.Ids, true, session: 2));
                Assert.That(purchases.Count, Is.EqualTo(1), "A double click may not span sample identities.");
                Assert.That(buy.Disabled, Is.False);
                window.Update(Snapshot(prior.Serial, prior.Ids, true));
                Assert.That(buy.Disabled, Is.False, "An old session must not restore the retired specimen.");
            });
            string[] present = ["Nutriment", "Ash"];
            await client.WaitPost(() => window.Update(Snapshot(session: 3, choices: present)));
            await Select(rare);
            await client.WaitAssertion(() => Assert.That(chooser.Visible, Is.False));
            await Select(synth);
            var unchosen = plans[^1];
            Assert.That(unchosen.Ids, Is.EqualTo(new[] { synth }));
            Assert.That(unchosen.Reagent, Is.Null);
            await client.WaitAssertion(() =>
            {
                window.Update(Snapshot(unchosen.Serial, unchosen.Ids, true, session: 3, choices: present));
                Assert.That(chooser.Visible, Is.True);
                Assert.That(chooser.ItemCount, Is.EqualTo(3), "Two present reagents plus explicit placeholder.");
                Assert.That(buy.Disabled, Is.True, "Server cannot arm an unchosen chemical.");
            });

            await Choose("Ash");
            var ash = plans[^1];
            Assert.That(ash.Reagent, Is.EqualTo("Ash"));
            await client.WaitAssertion(() =>
            {
                window.Update(Snapshot(ash.Serial, ash.Ids, true, 3, present, "Nutriment"));
                Assert.That(buy.Disabled, Is.True, "The same plan and serial cannot authorize the wrong substance.");
                window.Update(Snapshot(ash.Serial, ash.Ids, true, 3, present, "Ash"));
                Assert.That(buy.Disabled, Is.False);
                Assert.That(purchases.Count, Is.EqualTo(1));
            });
            await Choose("Nutriment");
            var nutrient = plans[^1];
            Assert.That(nutrient.Serial, Is.GreaterThan(ash.Serial));
            Assert.That(nutrient.Reagent, Is.EqualTo("Nutriment"));
            await client.WaitAssertion(() =>
            {
                window.Update(Snapshot(ash.Serial, ash.Ids, true, 3, present, "Ash"));
                Assert.That(buy.Disabled, Is.True, "An old choice cannot arm the replacement.");
                window.Update(Snapshot(nutrient.Serial, nutrient.Ids, true, 3, present, "Nutriment"));
                Assert.That(buy.Disabled, Is.False);
            });
            await Press(buy, buy.Size / 2);
            await client.WaitAssertion(() =>
            {
                Assert.That(purchases.Count, Is.EqualTo(2));
                Assert.That(purchases[^1], Is.EqualTo(nutrient.Serial));
                // No longer present in the authoritative recipe, even if a stale confirm says otherwise.
                window.Update(Snapshot(nutrient.Serial, nutrient.Ids, true, 3, ["Ash"], "Nutriment"));
                Assert.That(chooser.ItemCount, Is.EqualTo(2));
                Assert.That(buy.Disabled, Is.True);
                Assert.That(plans[^1].Reagent, Is.Null);
                window.Update(Snapshot(session: 4, choices: ["Water"]));
                Assert.That(chooser.Visible, Is.False);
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
