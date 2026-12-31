using Content.Shared._SCM.Botany.Selection;
using JetBrains.Annotations;
using Robust.Client.UserInterface;

namespace Content.Client._SCM.Botany.UI;

[UsedImplicitly]
public sealed class PlantSelectorBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private PlantSelectorWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<PlantSelectorWindow>();
        _window.Plan += (session, revision, serial, nodes, synthesisReagent) =>
            SendMessage(new PlantSelectorPlanMessage(session, revision, serial, nodes, synthesisReagent));
        _window.Purchase += (session, revision, serial) =>
            SendMessage(new PlantSelectorPurchaseMessage(session, revision, serial));
        if (State is PlantSelectorUiState state)
            _window.Update(state);
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is PlantSelectorUiState selection)
            _window?.Update(selection);
    }
}
