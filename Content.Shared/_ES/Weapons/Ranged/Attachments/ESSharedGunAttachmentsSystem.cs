using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Content.Shared._ES.Weapons.Ranged.Attachments.Components;
using Content.Shared._SCM.Weapons; // SCM
using Content.Shared.ActionBlocker;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Localizations;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Whitelist;
using Content.Shared.Wieldable;
using Robust.Shared.Containers;
using Robust.Shared.Serialization.Manager; // Mono
using Robust.Shared.Timing; // Mono
using Robust.Shared.Audio.Systems; // SCM

namespace Content.Shared._ES.Weapons.Ranged.Attachments;

public abstract partial class ESSharedGunAttachmentsSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _actionBlocker = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private EntityWhitelistSystem _entityWhitelist = default!;
    [Dependency] private SharedGunSystem _gun = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private ISerializationManager _serializationManager = default!; // Mono
    [Dependency] private IGameTiming _timing = default!; // Mono
    [Dependency] private SharedWieldableSystem _wield = default!; // Mono
    [Dependency] private GunAimToggleSystem _aimToggle = default!; // SCM

    // SCM-start
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    // SCM-end

    private EntityQuery<ESGunAttachmentComponent> _attachmentQuery;

    /// <inheritdoc/>
    public override void Initialize()
    {
        SubscribeLocalEvent<ESAttachableGunComponent, EntInsertedIntoContainerMessage>(OnEntInsertedIntoContainer);
        SubscribeLocalEvent<ESAttachableGunComponent, EntRemovedFromContainerMessage>(OnEntRemovedFromContainer);
        SubscribeLocalEvent<ESAttachableGunComponent, GunRefreshModifiersEvent>(OnGunRefreshModifiers);
        SubscribeLocalEvent<ESAttachableGunComponent, WieldRefreshModifiersEvent>(OnGunWieldRefreshModifiers);
        SubscribeLocalEvent<ESAttachableGunComponent, InteractUsingEvent>(OnAfterInteract, before: [typeof(ItemSlotsSystem)]);
        SubscribeLocalEvent<ESAttachableGunComponent, ExaminedEvent>(OnExamined);

        // SCM-start
        SubscribeLocalEvent<ESAttachableGunComponent, ESAttachableGunModifySlotEvent>(OnAttachableGunModifySlots);
        SubscribeLocalEvent<ESAttachableGunComponent, ItemSlotInsertAttemptEvent>(OnInsertAttempt);
        SubscribeLocalEvent<ESAttachableGunComponent, ItemSlotEjectAttemptEvent>(OnEjectAttempt);
        // SCM-end

        SubscribeLocalEvent<ESGunSoundAttachmentComponent, GunRefreshModifiersEvent>(OnGunSoundRefreshModifiers);
        SubscribeLocalEvent<ESGunRecoilAttachmentComponent, GunRefreshModifiersEvent>(OnGunRecoilRefreshModifiers); // Mono
        SubscribeLocalEvent<ESGunWieldRecoilAttachmentComponent, WieldRefreshModifiersEvent>(OnGunWieldRecoilRefreshModifiers); // Mono

        SubscribeLocalEvent<ESGunComponentAttachmentComponent, GunRefreshModifiersEvent>(OnCompAttachmentEquip); // Mono
        SubscribeLocalEvent<ESGunComponentAttachmentComponent, EntGotRemovedFromContainerMessage>(OnCompAttachmentUnequip); // Mono
        SubscribeLocalEvent<ESGunRecoilAttachmentComponent, ExaminedEvent>(OnRecoilAttachmentExamined); // Mono
        SubscribeLocalEvent<ESGunWieldRecoilAttachmentComponent, ExaminedEvent>(OnWieldRecoilAttachmentExamined); // Mono

        _attachmentQuery = GetEntityQuery<ESGunAttachmentComponent>();
    }

    protected virtual void OnEntInsertedIntoContainer(Entity<ESAttachableGunComponent> ent, ref EntInsertedIntoContainerMessage args)
    {
        var containerId = args.Container.ID;
        if (!ent.Comp.Slots.Any(s => s.ContainerId.Equals(containerId)))
            return;
        _gun.RefreshModifiers(ent.Owner);
        _wield.RefreshModifiers(ent.Owner);
    }

    protected virtual void OnEntRemovedFromContainer(Entity<ESAttachableGunComponent> ent, ref EntRemovedFromContainerMessage args)
    {
        var containerId = args.Container.ID;
        if (!ent.Comp.Slots.Any(s => s.ContainerId.Equals(containerId)))
            return;
        if (TerminatingOrDeleted(ent)) // SCM: attachments get removed while the gun is being deleted
            return;
        _gun.RefreshModifiers(ent.Owner);
        _wield.RefreshModifiers(ent.Owner);
    }

    private void OnGunRefreshModifiers(Entity<ESAttachableGunComponent> ent, ref GunRefreshModifiersEvent args)
    {
        foreach (var attachment in EnumerateAttachments(ent))
        {
            RaiseLocalEvent(attachment, ref args);
        }
    }

    private void OnGunWieldRefreshModifiers(Entity<ESAttachableGunComponent> ent, ref WieldRefreshModifiersEvent args)
    {
        foreach (var attachment in EnumerateAttachments(ent))
        {
            RaiseLocalEvent(attachment, ref args);
        }
    }

    // SCM-start
    private void OnAfterInteract(Entity<ESAttachableGunComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !_attachmentQuery.HasComp(args.Used))
            return;

        args.Handled = true;
        if (!_ui.IsUiOpen(ent.Owner, ESAttachableGunUiKey.Key, args.User))
            _ui.TryOpenUi(ent.Owner, ESAttachableGunUiKey.Key, args.User);
    }

    private void OnInsertAttempt(Entity<ESAttachableGunComponent> ent, ref ItemSlotInsertAttemptEvent args)
    {
        if (args.User != null && IsAttachmentSlot(ent, args.Slot))
            args.Cancelled = true;
    }

    private void OnEjectAttempt(Entity<ESAttachableGunComponent> ent, ref ItemSlotEjectAttemptEvent args)
    {
        if (args.User != null && IsAttachmentSlot(ent, args.Slot))
            args.Cancelled = true;
    }

    private static bool IsAttachmentSlot(Entity<ESAttachableGunComponent> gun, ItemSlot slot)
        => gun.Comp.Slots.Any(s => s.ContainerId == slot.ID);
    // SCM-end

    private void OnExamined(Entity<ESAttachableGunComponent> ent, ref ExaminedEvent args)
    {
        var attachments = EnumerateAttachments(ent).ToList();
        if (attachments.Count == 0)
            return;

        var attachmentString = ContentLocalizationManager.FormatList(attachments.Select(e => Name(e)).ToList());
        args.PushMarkup(Loc.GetString("es-gun-attachment-examine-text", ("attachments", attachmentString)));
    }

    // SCM-start
    private void OnAttachableGunModifySlots(EntityUid gun, ESAttachableGunComponent component, ESAttachableGunModifySlotEvent msg)
    {
        var user = msg.Actor;
        if (msg.UiKey is not ESAttachableGunUiKey.Key ||
            !_ui.IsUiOpen(gun, ESAttachableGunUiKey.Key, user) ||
            (uint) msg.SlotIndex >= component.Slots.Count ||
            !_actionBlocker.CanInteract(user, gun) ||
            !_interaction.IsAccessible(user, gun) ||
            !_interaction.InRangeUnobstructed(user, gun))
            return;

        var slot = component.Slots[msg.SlotIndex];
        if (!_slots.TryGetSlot(gun, slot.ContainerId, out var itemSlot) ||
            itemSlot.Locked || itemSlot.ContainerSlot is not { } container)
            return;

        // A stale click must never act on a different module.
        if (msg.Remove)
        {
            if (itemSlot.Item is { } installed && GetNetEntity(installed) == msg.Module &&
                _attachmentQuery.HasComp(installed) && _hands.TryPickupAnyHand(user, installed))
                _audio.PlayPredicted(itemSlot.EjectSound, gun, null);
        }
        else if (!itemSlot.HasItem && _hands.GetActiveItem(user) is { } held &&
                 GetNetEntity(held) == msg.Module && IsAttachmentValid(held, slot) &&
                 _hands.TryDropIntoContainer(user, held, container))
        {
            _audio.PlayPredicted(itemSlot.InsertSound, gun, null);
        }
    }
    // SCM-end

    private void OnGunSoundRefreshModifiers(Entity<ESGunSoundAttachmentComponent> ent, ref GunRefreshModifiersEvent args)
    {
        args.SoundGunshot = ent.Comp.Sound;
    }

    // Mono start
    private void OnGunRecoilRefreshModifiers(Entity<ESGunRecoilAttachmentComponent> ent, ref GunRefreshModifiersEvent args)
    {
        args.AngleIncrease = (args.AngleIncrease * ent.Comp.RecoilIncreaseModifier);
        args.AngleDecay = (args.AngleDecay * ent.Comp.RecoilRecoveryModifier);

        args.MinAngle = (args.MinAngle * ent.Comp.MinSpreadModifier);
        args.MaxAngle = (args.MaxAngle * ent.Comp.MaxSpreadModifier);
    }
    private void OnGunWieldRecoilRefreshModifiers(Entity<ESGunWieldRecoilAttachmentComponent> ent, ref WieldRefreshModifiersEvent args)
    {
        // SCM-start: an optic gives no wielded bonus while the sight is lowered
        if (_aimToggle.IsOpticLowered(args.Gun.Owner, ent))
            return;
        // SCM-end

        args.MinAngle = args.MinAngle * ent.Comp.WieldMinSpreadModifier;
        args.MaxAngle = args.MaxAngle * ent.Comp.WieldMaxSpreadModifier;
        args.AngleDecay = args.AngleDecay * ent.Comp.WieldRecoilRecoveryModifier;
        args.AngleIncrease = args.AngleIncrease * ent.Comp.WieldRecoilIncreaseModifier;
    }
    // Mono end

    public bool HasAttachment(Entity<ESAttachableGunComponent> ent, ESGunAttachmentSlot slot)
    {
        return TryGetAttachment(ent, slot, out _);
    }

    public bool TryGetAttachment(Entity<ESAttachableGunComponent> ent, ESGunAttachmentSlot slot, [NotNullWhen(true)] out Entity<ESGunAttachmentComponent>? attachment)
    {
        attachment = null;
        if (!_container.TryGetContainer(ent, slot.ContainerId, out var container))
            return false;

        foreach (var contained in container.ContainedEntities)
        {
            if (!IsAttachmentValid(contained, slot))
                continue;
            attachment = (contained, _attachmentQuery.Get(contained));
            return true;
        }
        return false;
    }

    public bool IsAttachmentValid(Entity<ESGunAttachmentComponent?> ent, ESGunAttachmentSlot slot)
    {
        if (!_attachmentQuery.Resolve(ent, ref ent.Comp))
            return false;

        return _entityWhitelist.IsWhitelistPass(slot.Whitelist, ent);
    }

    public IEnumerable<Entity<ESGunAttachmentComponent>> EnumerateAttachments(Entity<ESAttachableGunComponent> ent)
    {
        foreach (var slot in ent.Comp.Slots)
        {
            if (TryGetAttachment(ent, slot, out var attachment))
                yield return attachment.Value;
        }
    }

    // Mono start
    private void OnCompAttachmentEquip(EntityUid uid, ESGunComponentAttachmentComponent component, GunRefreshModifiersEvent args)
    {
        if (_timing.ApplyingState)
            return;
        var target = args.Gun.Owner;
        if (TerminatingOrDeleted(target)) // SCM
            return;
        EntityManager.AddComponents(target, component.Components);
    }

    private void OnCompAttachmentUnequip(EntityUid uid, ESGunComponentAttachmentComponent component, EntGotRemovedFromContainerMessage args)
    {
        var target = args.Container.Owner;
        if (TerminatingOrDeleted(target) || !HasComp<ESAttachableGunComponent>(target)) // SCM
            return;
        EntityManager.RemoveComponents(target, component.Components);
    }

    private void OnRecoilAttachmentExamined(EntityUid uid, ESGunRecoilAttachmentComponent component, ExaminedEvent args)
    {
        TryComp<ESGunRecoilAttachmentComponent>(uid, out var recoilComponent);
        if (recoilComponent != null)
        {
            Color GetColor(float m) => m > 1 ? Color.Crimson : m < 1 ? Color.Lime : Color.Gold;

            var recoilRecovery = recoilComponent.RecoilRecoveryModifier;
            var recoilRecoveryColor = GetColor((1f / recoilRecovery));

            var recoilIncrease = recoilComponent.RecoilIncreaseModifier;
            var recoilIncreaseColor = GetColor(recoilIncrease);

            var minSpread = recoilComponent.MinSpreadModifier;
            var minSpreadColor = GetColor(minSpread);

            var maxSpread = recoilComponent.MaxSpreadModifier;
            var maxSpreadColor = GetColor(maxSpread);

            args.PushMarkup(Loc.GetString("es-gun-attachments-inspect-modifier-recovery",("color", recoilRecoveryColor),("modifier", recoilRecovery)));
            args.PushMarkup(Loc.GetString("es-gun-attachments-inspect-modifier-recoil",("color", recoilIncreaseColor),("modifier", recoilIncrease)));
            args.PushMarkup(Loc.GetString("es-gun-attachments-inspect-modifier-minspread",("color", minSpreadColor),("modifier", minSpread)));
            args.PushMarkup(Loc.GetString("es-gun-attachments-inspect-modifier-maxspread",("color", maxSpreadColor),("modifier", maxSpread)));
        }
    }

    private void OnWieldRecoilAttachmentExamined(EntityUid uid, ESGunWieldRecoilAttachmentComponent component, ExaminedEvent args)
    {
        TryComp<ESGunWieldRecoilAttachmentComponent>(uid, out var recoilComponent);
        if (recoilComponent != null)
        {
            Color GetColor(float m) => m > 1 ? Color.Crimson : m < 1 ? Color.Lime : Color.Gold;

            // wielded is inverse because its subtracted from the base. 50 - (20 * 0.0005) is worse, actually.
            var wieldRecoilRecovery = recoilComponent.WieldRecoilRecoveryModifier;
            var wieldRecoilRecoveryColor = GetColor((wieldRecoilRecovery));

            var wieldRecoilIncrease = recoilComponent.WieldRecoilIncreaseModifier;
            var wieldRecoilIncreaseColor = GetColor(1f / wieldRecoilIncrease);

            var wieldMinSpread = recoilComponent.WieldMinSpreadModifier;
            var wieldMinSpreadColor = GetColor(1f / wieldMinSpread);

            var wieldMaxSpread = recoilComponent.WieldMaxSpreadModifier;
            var wieldMaxSpreadColor = GetColor(1f / wieldMaxSpread);

            args.PushMarkup(Loc.GetString("es-gun-attachments-inspect-modifier-recovery-wield",("color", wieldRecoilRecoveryColor),("modifier", wieldRecoilRecovery)));
            args.PushMarkup(Loc.GetString("es-gun-attachments-inspect-modifier-recoil-wield",("color", wieldRecoilIncreaseColor),("modifier", wieldRecoilIncrease)));
            args.PushMarkup(Loc.GetString("es-gun-attachments-inspect-modifier-minspread-wield",("color", wieldMinSpreadColor),("modifier", wieldMinSpread)));
            args.PushMarkup(Loc.GetString("es-gun-attachments-inspect-modifier-maxspread-wield",("color", wieldMaxSpreadColor),("modifier", wieldMaxSpread)));
        }
    }
}
