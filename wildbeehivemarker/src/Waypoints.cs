using System;
using Vintagestory.API.Client;

namespace WildBeehiveMarker
{
    public class Placed { public string Name; public int X, Z; }
    public class PlacedFile { public Placed[] Items = new Placed[0]; }

    // Remembers, per world, which waypoints this mod already made. Arrays only (CS0012).
    public class Waypoints
    {
        readonly ICoreClientAPI capi;
        readonly string file;
        PlacedFile placed;

        public Waypoints(ICoreClientAPI capi, string prefix)
        {
            this.capi = capi;
            file = prefix + "-placed-" + capi.World.SavegameIdentifier + ".json";
            // a damaged file throws here, which is better than silently adding everything twice
            placed = capi.LoadModConfig<PlacedFile>(file) ?? new PlacedFile();
        }

        public bool Has(string name, int x, int z, int within)
        {
            foreach (Placed p in placed.Items)
                if (p.Name == name && Math.Abs(p.X - x) <= within && Math.Abs(p.Z - z) <= within) return true;
            return false;
        }

        public void Add(string name, int x, int y, int z, string icon, string color)
        {
            // "=" means exact world coordinates; without it they count from the map middle
            capi.SendChatMessage("/waypoint addati " + icon + " =" + x + " =" + y + " =" + z
                + " false " + color + " " + name);
            Array.Resize(ref placed.Items, placed.Items.Length + 1);
            placed.Items[placed.Items.Length - 1] = new Placed { Name = name, X = x, Z = z };
            capi.StoreModConfig<PlacedFile>(placed, file);
        }
    }
}
