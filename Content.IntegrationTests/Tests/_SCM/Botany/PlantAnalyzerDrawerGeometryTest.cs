#nullable enable
using System.Linq;
using System.Numerics;
using Content.Client._Mono.PlantAnalyzer.UI;
using Content.Client._SCM.Botany.UI;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantAnalyzerDrawerGeometryTest
{
    [Test]
    public async Task RaisingAnalyzerDefersDrawerZOrderUntilAfterFrameTraversal()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var client = pair.Client;
        var ui = client.ResolveDependency<IUserInterfaceManager>();
        PlantAnalyzerWindow window = default!;
        AnalyzerGeneDrawer drawer = default!;
        try
        {
            await client.WaitAssertion(() =>
            {
                window = new PlantAnalyzerWindow();
                window.Open(new Vector2(30, 30));
                drawer = ui.WindowRoot.Children.OfType<AnalyzerGeneDrawer>().Single();
            });
            await pair.RunTicksSync(3);
            // The same z-order transition as clicking the title bar: the host
            // becomes the top sibling while the drawer remains behind it.
            await client.WaitAssertion(() =>
            {
                window.SetPositionLast();
                Assert.That(drawer.GetPositionInParent(), Is.LessThan(window.GetPositionInParent()));
            });
            // Formerly the next real UI frame mutated the parent's enumerator.
            await pair.RunTicksSync(5);
            await client.WaitAssertion(() =>
            {
                Assert.That(drawer.GetPositionInParent(), Is.EqualTo(window.GetPositionInParent() + 1));
                window.Close();
                Assert.That(drawer.Parent, Is.Null);
            });
        }
        finally
        {
            await client.WaitPost(() => window?.Close());
        }
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task DrawerOutsideAnalyzerAndAttachedDuringDrag(bool rightEdge)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var client = pair.Client;
        var ui = client.ResolveDependency<IUserInterfaceManager>();
        PlantAnalyzerWindow window = default!;
        AnalyzerGeneDrawer drawer = default!;
        try
        {
            await client.WaitAssertion(() =>
            {
                window = new PlantAnalyzerWindow();
                window.Open(new Vector2(rightEdge ? ui.WindowRoot.Width - window.SetWidth + 25f : -25f, 0));
                drawer = ui.WindowRoot.Children.OfType<AnalyzerGeneDrawer>().Single();
            });
            await pair.RunTicksSync(5);
            await Toggle();
            await client.WaitAssertion(() =>
            {
                Assert.That(drawer.Expanded, Is.True);
                Assert.That(window.Resizable, Is.False);
                AssertAdjacent();
                var arrow = drawer.FindControl<Button>("Toggle");
                var x = arrow.GlobalPosition.X - ui.WindowRoot.GlobalPosition.X;
                Assert.That(x, Is.GreaterThanOrEqualTo(-0.1f));
                Assert.That(x + arrow.Width, Is.LessThanOrEqualTo(ui.WindowRoot.Width + 0.1f));
            });
            Vector2 offset = default, moved = default;
            await client.WaitAssertion(() =>
            {
                offset = drawer.Position - window.Position;
                moved = new Vector2(-45, ui.WindowRoot.Height - 40f);
                LayoutContainer.SetPosition(window, moved);
            });
            await pair.RunTicksSync(5);
            await client.WaitAssertion(() =>
            {
                Assert.That(window.Position, Is.EqualTo(moved));
                Assert.That(drawer.Position.X, Is.EqualTo(moved.X + offset.X).Within(0.1));
                Assert.That(drawer.Position.Y, Is.EqualTo(moved.Y + offset.Y).Within(0.1));
                AssertAdjacent();
                window.Close();
                Assert.That(drawer.Parent, Is.Null);
            });
        }
        finally
        {
            await client.WaitPost(() => window?.Close());
        }
        await pair.CleanReturnAsync();

        void AssertAdjacent()
        {
            Assert.That(MathF.Min(MathF.Abs(drawer.Position.X + drawer.Width - window.Position.X),
                MathF.Abs(window.Position.X + window.Width - drawer.Position.X)), Is.LessThan(0.1f));
            Assert.That(drawer.Height, Is.EqualTo(window.Height).Within(0.1f));
        }

        async Task Toggle()
        {
            Button arrow = default!;
            Vector2 point = default;
            await client.WaitAssertion(() =>
            {
                arrow = drawer.FindControl<Button>("Toggle");
                point = arrow.Size / 2f;
            });
            foreach (var key in new[] { BoundKeyState.Down, BoundKeyState.Up })
            {
                var pixel = (arrow.GlobalPosition + point) * arrow.UIScale;
                await client.DoGuiEvent(arrow, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, key,
                    new ScreenCoordinates(pixel, WindowId.Main), true, point, pixel - arrow.GlobalPixelPosition));
            }
            await pair.RunTicksSync(5);
        }
    }
}
