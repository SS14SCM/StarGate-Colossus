using Content.Client.Botany.Components;
using Content.Shared._SCM.Botany;
using Content.Shared.Item;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Prototypes;

namespace Content.Client._SCM.Botany;

/// <summary>Render the committed species on the same packet without touching its paper label.</summary>
public sealed partial class SeedSpeciesVisualizerSystem : EntitySystem
{
    [Dependency] private SpriteSystem _sprites = default!;
    [Dependency] private SharedItemSystem _items = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SeedComponent, AppearanceChangeEvent>(OnAppearanceChanged);
    }

    private void OnAppearanceChanged(EntityUid uid, SeedComponent component, ref AppearanceChangeEvent args)
    {
        if (args.Sprite is not { } sprite || sprite.LayerData.Count == 0 ||
            sprite.LayerData[0] is not { State.Name: "seed" } layer ||
            !args.TryGetData<string>(SeedSpeciesVisuals.PacketPrototype, out var packet) ||
            !ProtoMan.TryIndex<EntityPrototype>(packet, out var prototype))
            return;

        if (MetaData(uid).EntityPrototype?.ID == packet)
        {
            // A sequence of transitions can return to the original packet. Restore
            // the inherited base RSI rather than create another visual layer.
            if (layer.RSI == null || sprite.BaseRSI?.TryGetState(layer.State, out _) != true)
                return;
            _sprites.LayerSetRsi(layer, (RSI?) null, layer.State);
        }
        else
        {
            // Native cached icon resolution also works without sprite preloading.
            // Only the canonical seed icon replaces layer zero.
            if (_sprites.GetPrototypeIcon(prototype) is not RSI.State icon ||
                icon.StateId.Name != "seed" || layer.ActualRsi == icon.RSI && layer.State == icon.StateId)
                return;
            _sprites.LayerSetRsi(layer, icon.RSI, icon.StateId);
        }

        _items.VisualsChanged(uid);
    }
}
