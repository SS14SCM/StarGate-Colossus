using Robust.Shared.Serialization;

namespace Content.Shared._SCM.Botany.Selection.Effects;

[Serializable, NetSerializable]
public enum GenomeHarvestMode : byte { NoRepeat, Repeat, SelfHarvest }
