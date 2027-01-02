using Content.Server.Chat.Systems;
using Content.Server.Emoting.Components;
using Content.Shared.Chat.Prototypes;
using Content.Shared.Body.Part; // SCM
using Content.Shared.Speech; // SCM
using Content.Shared.Hands.Components;
using Robust.Shared.Prototypes;

namespace Content.Server.Emoting.Systems;

public sealed partial class BodyEmotesSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private ChatSystem _chat = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<BodyEmotesComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<BodyEmotesComponent, EmoteEvent>(OnEmote);
        // SCM-start
        SubscribeLocalEvent<BodyEmotesComponent, BodyPartAddedEvent>(OnPartAdded);
        SubscribeLocalEvent<BodyEmotesComponent, BodyPartRemovedEvent>(OnPartRemoved);
        // SCM-end
    }

    // SCM-start
    private void OnPartAdded(Entity<BodyEmotesComponent> ent, ref BodyPartAddedEvent args)
    {
        if (ent.Comp.TailEmote is not { } emote || args.Part.Comp.PartType != BodyPartType.Tail
            || !TryComp<SpeechComponent>(ent, out var speech) || speech.AllowedEmotes.Contains(emote))
            return;

        speech.AllowedEmotes.Add(emote);
        Dirty(ent, speech);
    }

    private void OnPartRemoved(Entity<BodyEmotesComponent> ent, ref BodyPartRemovedEvent args)
    {
        if (ent.Comp.TailEmote is { } emote && args.Part.Comp.PartType == BodyPartType.Tail
            && !TerminatingOrDeleted(ent) && TryComp<SpeechComponent>(ent, out var speech)
            && speech.AllowedEmotes.Remove(emote))
            Dirty(ent, speech);
    }
    // SCM-end

    private void OnStartup(EntityUid uid, BodyEmotesComponent component, ComponentStartup args)
    {
        if (component.SoundsId == null)
            return;
        _proto.TryIndex(component.SoundsId, out component.Sounds);
    }

    private void OnEmote(EntityUid uid, BodyEmotesComponent component, ref EmoteEvent args)
    {
        if (args.Handled)
            return;

        var cat = args.Emote.Category;
        if (cat.HasFlag(EmoteCategory.Hands))
        {
            args.Handled = TryEmoteHands(uid, args.Emote, component);
        }
    }

    private bool TryEmoteHands(EntityUid uid, EmotePrototype emote, BodyEmotesComponent component)
    {
        // check that user actually has hands to do emote sound
        if (!TryComp(uid, out HandsComponent? hands) || hands.Count <= 0)
            return false;

        return _chat.TryPlayEmoteSound(uid, component.Sounds, emote);
    }
}
