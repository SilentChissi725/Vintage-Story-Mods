using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

// The same file is used in all of Chissi123's marker mods.
namespace ChissiMarkers
{
    public class Placed
    {
        public string Name;
        public int X, Z;
        public int Y = -1;              // -1 = made by an older version, which did not save it
        public int[] Area;              // used by the soil finder: min X, max X, min Z, max Z, min Y, max Y
        public bool Gone;               // waiting to be taken off the map

        [Newtonsoft.Json.JsonIgnore] public int Misses;   // checks in a row that found nothing
        [Newtonsoft.Json.JsonIgnore] public int Tries;
    }

    public class PlacedFile { public List<Placed> Items = new List<Placed>(); }

    // Remembers, per world, which waypoints this mod made, and takes them off the map again.
    // A waypoint the player deleted stays in the memory, so it doesn't come back.
    public class MarkerBook
    {
        const string LockKey = "chissimarkers-removal";     // shared by all of these mods

        readonly ICoreClientAPI capi;
        readonly string file;
        readonly PlacedFile placed;
        bool dirty, synced;

        public MarkerBook(ICoreClientAPI capi, string prefix)
        {
            this.capi = capi;
            file = prefix + "-placed-" + capi.World.SavegameIdentifier + ".json";
            // a damaged file throws here, which is better than silently adding everything twice
            placed = capi.LoadModConfig<PlacedFile>(file) ?? new PlacedFile();
            if (placed.Items == null) placed.Items = new List<Placed>();
            capi.Event.RegisterGameTickListener(Tick, 250);
        }

        public List<Placed> Items => placed.Items;
        public void Changed() => dirty = true;

        public bool Has(string name, int x, int z, int within)
        {
            foreach (Placed p in placed.Items)
            {
                if (p.Name != name) continue;
                int far = Math.Max(Math.Abs(p.X - x), Math.Abs(p.Z - z));
                if (p.Gone)
                {
                    if (far > Math.Min(within, 3)) continue;
                    p.Gone = false;     // it is back before the marker was removed
                    p.Misses = 0;
                    dirty = true;
                    return true;
                }
                if (far <= within) return true;
            }
            return false;
        }

        public Placed Add(string name, int x, int y, int z, string icon, string color)
        {
            // "=" means exact world coordinates; without it they count from the map middle
            capi.SendChatMessage("/waypoint addati " + icon + " =" + x + " =" + y + " =" + z + " false " + color + " " + name);
            var p = new Placed { Name = name, X = x, Y = y, Z = z };
            placed.Items.Add(p);
            Save();
            return p;
        }

        public void Remove(Placed p)
        {
            p.Gone = true;
            p.Tries = 0;
            dirty = true;
        }

        public void RemoveAll()
        {
            foreach (Placed p in placed.Items) Remove(p);
        }

        // How many of this mod's markers are on the map (or remembered, if the map hasn't been loaded yet)
        public int Count()
        {
            List<Waypoint> own = Own();
            int n = 0;
            foreach (Placed p in placed.Items)
                if (!p.Gone && (own.Count == 0 || IndexOf(own, p) >= 0)) n++;
            return n;
        }

        public int Waiting()
        {
            int n = 0;
            foreach (Placed p in placed.Items) if (p.Gone) n++;
            return n;
        }

        // The height of a marker, or -1 if it isn't known
        public int HeightOf(Placed p)
        {
            if (p.Y >= 0) return p.Y;
            List<Waypoint> own = Own();
            int i = IndexOf(own, p);
            if (i < 0) return -1;
            p.Y = Math.Max(0, (int)Math.Floor(own[i].Position.Y));
            dirty = true;
            return p.Y;
        }

        // Is the whole area loaded? Without this, a marker would vanish just because its chunks aren't there yet.
        public static bool Loaded(ICoreClientAPI capi, int minX, int maxX, int minY, int maxY, int minZ, int maxZ)
        {
            IBlockAccessor acc = capi.World.BlockAccessor;
            minY = Math.Max(0, minY);
            maxY = Math.Min(acc.MapSizeY - 1, maxY);
            if (minX < 0 || minZ < 0 || maxX >= acc.MapSizeX || maxZ >= acc.MapSizeZ) return false;
            for (int cx = minX / 32; cx <= maxX / 32; cx++)
            for (int cz = minZ / 32; cz <= maxZ / 32; cz++)
            for (int cy = minY / 32; cy <= maxY / 32; cy++)
            {
                IWorldChunk chunk = acc.GetChunk(cx, cy, cz);
                if (chunk == null || chunk.Disposed) return false;
            }
            return true;
        }

        // Markers up to this far from the player that are still on the books
        public List<Placed> Near(int distance)
        {
            var list = new List<Placed>();
            var pos = capi.World.Player?.Entity?.Pos;
            if (pos == null || pos.Dimension != 0) return list;
            foreach (Placed p in placed.Items)
                if (!p.Gone && Math.Abs(p.X - pos.X) <= distance && Math.Abs(p.Z - pos.Z) <= distance) list.Add(p);
            return list;
        }

        // Call with the result of each check; removes the marker once it has been gone several times in a row
        public void Report(Placed p, bool stillThere, int needed)
        {
            if (stillThere) { p.Misses = 0; return; }
            if (++p.Misses >= needed) Remove(p);
        }

        // ---- taking waypoints off the map ----
        // The game removes waypoints by their number in the player's list, and the numbers shift after each removal.
        // So only one removal may be under way at a time, for all marker mods together.

        void Tick(float dt)
        {
            if (dirty) Save();
            List<Waypoint> own = Own();
            if (own.Count > 0) synced = true;

            if (capi.ObjectCache.TryGetValue(LockKey, out object o) && o is object[] under && under.Length == 2)
            {
                string guid = (string)under[0];
                bool there = own.Exists(w => w.Guid == guid);
                if (there && capi.ElapsedMilliseconds < (long)under[1]) return;
                capi.ObjectCache.Remove(LockKey);
            }

            for (int i = placed.Items.Count - 1; i >= 0; i--)
            {
                Placed p = placed.Items[i];
                if (!p.Gone) continue;
                int at = IndexOf(own, p);
                if (at < 0)
                {
                    if (!synced) continue;              // the game hasn't sent the waypoints yet, they come with the map
                    placed.Items.RemoveAt(i);
                    dirty = true;
                    continue;
                }
                if (own[at].Guid == null || ++p.Tries > 5)
                {
                    capi.Logger.Warning("[" + file + "] could not remove the waypoint \"" + p.Name + "\" at " + p.X + ", " + p.Z);
                    placed.Items.RemoveAt(i);
                    dirty = true;
                    continue;
                }
                capi.ObjectCache[LockKey] = new object[] { own[at].Guid, capi.ElapsedMilliseconds + 10000 };
                synced = true;
                capi.SendChatMessage("/waypoint remove " + at);
                return;
            }
        }

        // The player's own waypoints, in the order the server numbers them
        List<Waypoint> Own()
        {
            var own = new List<Waypoint>();
            string uid = capi.World.Player?.PlayerUID;
            var map = capi.ModLoader.GetModSystem<WorldMapManager>();
            if (uid == null || map?.MapLayers == null) return own;
            foreach (MapLayer layer in map.MapLayers)
                if (layer is WaypointMapLayer wl)
                    foreach (Waypoint w in wl.ownWaypoints)
                        if (w.OwningPlayerUid == uid) own.Add(w);
            return own;
        }

        // A waypoint the player renamed or moved is theirs now, so it no longer matches
        static int IndexOf(List<Waypoint> own, Placed p)
        {
            for (int i = 0; i < own.Count; i++)
            {
                Waypoint w = own[i];
                if (w.Title == p.Name && w.Position != null
                    && Math.Abs(w.Position.X - p.X) <= 1.01 && Math.Abs(w.Position.Z - p.Z) <= 1.01) return i;
            }
            return -1;
        }

        void Save()
        {
            dirty = false;
            capi.StoreModConfig(placed, file);
        }
    }

    public static class MapIcons
    {
        public static string Find(ICoreClientAPI capi, string wanted)
        {
            foreach (IAsset asset in capi.Assets.GetMany("textures/icons/worldmap/", null, false))
            {
                string name = asset.Name.Split('.')[0];
                int dash = name.IndexOf('-');
                if (dash > 0 && int.TryParse(name.Substring(0, dash), out _)) name = name.Substring(dash + 1);
                if (name == wanted) return wanted;
            }
            return "circle";
        }

        public static string Color(string hex, string fallback)
        {
            hex = (hex ?? "").TrimStart('#');
            return hex.Length == 6 && int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out _) ? "#" + hex : fallback;
        }
    }
}
