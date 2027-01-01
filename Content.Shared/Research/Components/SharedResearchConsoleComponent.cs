using Content.Shared._Goobstation.Research;
using Robust.Shared.Serialization;

namespace Content.Shared.Research.Components
{
    [NetSerializable, Serializable]
    public enum ResearchConsoleUiKey : byte
    {
        Key,
    }

    [Serializable, NetSerializable]
    public sealed class ConsoleUnlockTechnologyMessage : BoundUserInterfaceMessage
    {
        public string Id;
        public NetEntity Server;
        public int QuotedCost;

        public ConsoleUnlockTechnologyMessage(string id, NetEntity server, int quotedCost)
        {
            Id = id;
            Server = server;
            QuotedCost = quotedCost;
        }
    }

    [Serializable, NetSerializable]
    public sealed class ConsoleServerSelectionMessage : BoundUserInterfaceMessage
    {

    }

    [Serializable, NetSerializable]
    public sealed class ResearchConsoleBoundInterfaceState : BoundUserInterfaceState
    {
        public int Points;

        /// <summary>
        /// Goobstation field - all researches and their availablities
        /// </summary>
        public Dictionary<string, ResearchAvailability> Researches;
        // The server-authoritative quote and plan inputs belong to this particular bound server.
        public NetEntity? Server;
        public Dictionary<string, int> Discounts;
        public List<string> UnlockedTechnologies;
        public List<string> SupportedDisciplines;

        public ResearchConsoleBoundInterfaceState(int points, Dictionary<string, ResearchAvailability> researches,
            NetEntity? server, Dictionary<string, int> discounts, List<string> unlocked, List<string> supported)
        {
            Points = points;
            Researches = researches;
            Server = server;
            Discounts = discounts;
            UnlockedTechnologies = unlocked;
            SupportedDisciplines = supported;
        }
    }
}
