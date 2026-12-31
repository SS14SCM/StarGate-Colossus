using Content.Server.Botany.Components;

namespace Content.Server.Botany.Systems;

public sealed partial class BotanySystem
{
    // SeedId alone also exists on a fruit bought or spawned from its template.
    internal bool IsHarvestedSample(EntityUid uid) =>
        TryComp<ProduceComponent>(uid, out var produce) && produce.Seed != null;
}
