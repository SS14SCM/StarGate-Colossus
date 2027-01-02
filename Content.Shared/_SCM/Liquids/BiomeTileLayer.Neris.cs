using System.Numerics;
using Content.Shared.Maps;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared.Parallax.Biomes.Layers;

[Serializable, NetSerializable]
public enum NerisIsland : byte
{
    None,
    Cove,
    Signal,
    Twins,
    Keys,
    Lagoon,
}

public sealed partial class BiomeTileLayer
{
    public NerisIsland SCMIsland;

    // Distances are in tiles, positive inland. A single recipe drives the surface, scanner and seabed.
    public bool TryNerisTile(Vector2i cell, out ProtoId<ContentTileDefinition> tile)
    {
        tile = Tile;
        var point = (Vector2) cell + new Vector2(.5f) - WGIslandCentre;
        if (point.LengthSquared() > WGIslandRadius * WGIslandRadius)
            return false;

        var coast = Coast(point, out var shelf);
        if (shelf < -3f)
            return false;

        // Thin spits occasionally leave one isolated sand tile. Keep it submerged on all three maps.
        if (coast < 0 || coast < 1f &&
            Coast(point - Vector2.UnitX, out _) < 0 && Coast(point + Vector2.UnitX, out _) < 0 &&
            Coast(point - Vector2.UnitY, out _) < 0 && Coast(point + Vector2.UnitY, out _) < 0)
        {
            tile = shelf < 0 ? "WGSeaReef" : "WGSeaShallows";
            return true;
        }

        var moisture = Noise.GetNoise(point.X * .115f + 51f, point.Y * .115f - 19f);
        var beach = SCMIsland == NerisIsland.Keys ? 1.15f : 1.9f;
        if (coast > beach + .55f * moisture)
            tile = moisture switch
            {
                < -.22f => "WGFloorVerdaMeadowGrass",
                > .39f => "FloorPlanetGrassVerdansk",
                _ => "FloorPlanetGrass",
            };
        return true;
    }

    private float Coast(Vector2 point, out float shelf)
    {
        var u = point.X;
        var v = point.Y;
        var x = u + 1.4f * Noise.GetNoise(u * .09f, v * .12f);
        var y = v + 1.3f * Noise.GetNoise(u * .11f + 32, v * .09f);
        float coast;
        switch (SCMIsland)
        {
            case NerisIsland.Cove:
            case NerisIsland.Lagoon:
                // Cut an east-facing inlet into a curved sand spit.
                coast = MathF.Min(Oval(x + 1, y + 1, 15.8f, 12.7f, .3f),
                    -Oval(x - 5, y + 4, 12, 8.6f, .57f));
                coast = MathF.Max(coast, Oval(x - 10.3f, y - 8.4f, 4.6f, 2.4f, -.17f));
                coast = MathF.Max(coast, Oval(x + 5, y + 12, 4.8f, 2.3f, .16f));
                if (SCMIsland == NerisIsland.Cove)
                {
                    // Firm ground under the tent, water under the outer end of the pier.
                    coast = MathF.Max(coast, MathF.Min(5.5f - MathF.Abs(u + 13), 5f - MathF.Abs(v)));
                    coast = MathF.Min(coast, MathF.Max(-5f - u, MathF.Abs(v) - 4.5f));
                }
                shelf = MathF.Max(coast + 4.5f, Oval(x - 6, y + 2, 14, 9.5f, .36f));
                break;
            case NerisIsland.Signal:
                coast = MathF.Max(Oval(x, y, 13, 9, -.24f), Oval(x + 7, y - 4, 6, 5, .15f));
                coast = MathF.Max(coast, MathF.Min(7 - MathF.Abs(u), 5 - MathF.Abs(v)));
                shelf = coast + 3;
                break;
            case NerisIsland.Twins:
                coast = MathF.Max(Oval(x + 11, y + 5.7f, 8.2f, 6.1f, -.28f), Oval(x + 11, y + 1, 6.1f, 5.1f, .71f));
                coast = MathF.Max(coast, Oval(x - 11.3f, y - 4, 6.2f, 8.1f, -.44f));
                coast = MathF.Max(coast, Oval(x - 7.8f, y - 7.9f, 5, 4.1f, .4f));
                // Keep a continuous wading route between the two dry banks.
                shelf = MathF.Max(coast + 3.1f, Oval(u, v, 16, 2.25f, .43f));
                break;
            case NerisIsland.Keys:
                coast = MathF.Max(Oval(x + 11, y - 6.8f, 6.2f, 4.1f, -.67f),
                    Oval(x - 2.6f, y - 8.5f, 6.6f, 3, .18f));
                coast = MathF.Max(coast, Oval(x - 13.2f, y - 3.8f, 4, 6.5f, -.51f));
                coast = MathF.Max(coast, Oval(x + 1.6f, y + 1.7f, 7.1f, 3.5f, .57f));
                coast = MathF.Max(coast, Oval(x + 13, y + 7, 4.8f, 3.9f, .26f));
                coast = MathF.Max(coast, Oval(x - 7.7f, y + 9.6f, 7.7f, 4.2f, -.33f));
                shelf = coast + 1.6f;
                break;
            default:
                shelf = float.NegativeInfinity;
                return float.NegativeInfinity;
        }
        return coast;
    }

    private static float Oval(float x, float y, float width, float height, float turn)
    {
        var (sin, cos) = MathF.SinCos(turn);
        var u = (x * cos + y * sin) / width;
        var v = (y * cos - x * sin) / height;
        return (1f - MathF.Sqrt(u * u + v * v)) * MathF.Min(width, height);
    }
}
