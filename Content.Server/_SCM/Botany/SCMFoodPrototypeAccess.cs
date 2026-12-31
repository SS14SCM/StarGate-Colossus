using System.Diagnostics.CodeAnalysis;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.Server._SCM.Botany;

/// <summary>Read registered prototype components using the target engine API.</summary>
internal static class SCMFoodPrototypeAccess
{
    internal static bool TryGet<T>(EntityPrototype prototype, IComponentFactory factory, [NotNullWhen(true)] out T? component)
        where T : class, IComponent, new()
    {
        if (prototype.Components.TryGetValue(factory.GetComponentName<T>(), out var entry) && entry.Component is T value)
        {
            component = value;
            return true;
        }

        component = null;
        return false;
    }
}
