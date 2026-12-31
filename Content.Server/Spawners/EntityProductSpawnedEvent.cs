namespace Content.Server.Spawners;

/// <summary>One actual item spawned by butchering or destruction, before deleting its source.</summary>
[ByRefEvent]
public readonly record struct EntityProductSpawnedEvent(EntityUid Product);
