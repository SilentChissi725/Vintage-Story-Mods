using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace SoilFinder
{
    public class Zone { public int X, Z, Radius; }

    public class OwnSoilFile
    {
        public List<int> Placed = new List<int>();       // x, y, z, x, y, z, ...
        public List<Zone> Zones = new List<Zone>();      // areas the player told the mod to ignore
    }

    // Remembers, per world, which high fertility soil was placed by players and which areas to ignore
    public class OwnSoil
    {
        const int FallMs = 10000;

        readonly ICoreClientAPI capi;
        readonly System.Func<int, bool> isSoil;
        readonly string file;
        readonly HashSet<(int x, int y, int z)> placed = new HashSet<(int x, int y, int z)>();
        readonly List<(int x, int y, int z, long time, bool own)> dug = new List<(int x, int y, int z, long time, bool own)>();
        public readonly List<Zone> Zones;
        bool dirty;

        // What the last scan saw, for changes where the game doesn't say what was there before
        public SoilView LastView;

        public OwnSoil(ICoreClientAPI capi, System.Func<int, bool> isSoil)
        {
            this.capi = capi;
            this.isSoil = isSoil;
            file = "soilfinder-own-" + capi.World.SavegameIdentifier + ".json";
            OwnSoilFile saved = null;
            try { saved = capi.LoadModConfig<OwnSoilFile>(file); }
            catch (Exception e) { capi.Logger.Warning("[fertilesoilfinder] could not read " + file + ": " + e.Message); }
            List<int> p = saved?.Placed ?? new List<int>();
            for (int i = 0; i + 2 < p.Count; i += 3) placed.Add((p[i], p[i + 1], p[i + 2]));
            Zones = saved?.Zones ?? new List<Zone>();

            capi.Event.BlockChanged += OnBlockChanged;
            capi.Event.RegisterGameTickListener(dt => Save(), 5000);
            capi.Event.LeaveWorld += Save;
        }

        public int Count => placed.Count;
        public bool IsPlaced(int x, int y, int z) => placed.Contains((x, y, z));

        public bool InZone(int x, int z)
        {
            foreach (Zone o in Zones)
                if (Math.Abs(x - o.X) <= o.Radius && Math.Abs(z - o.Z) <= o.Radius) return true;
            return false;
        }

        public void ZonesChanged() { dirty = true; Save(); }

        void OnBlockChanged(BlockPos pos, Block old)
        {
            if (pos == null || pos.dimension != 0) return;
            bool now = isSoil(capi.World.BlockAccessor.GetBlockId(pos.X, pos.Y, pos.Z));
            var key = (pos.X, pos.Y, pos.Z);

            bool? before = old != null ? isSoil(old.Id) : LastView?.WasSoil(pos.X, pos.Y, pos.Z);
            if (placed.Contains(key)) before = true;
            if (before == null || before == now) return;

            long time = capi.ElapsedMilliseconds;
            dug.RemoveAll(d => time - d.time > FallMs);
            if (!now)
            {
                bool own = placed.Remove(key);
                if (own) dirty = true;
                if (dug.Count < 2000) dug.Add((key.X, key.Y, key.Z, time, own));
                return;
            }

            // Soil that slid down is as natural as it was before
            int fell = dug.FindIndex(d => d.y > key.Y && Math.Abs(d.x - key.X) <= 1 && Math.Abs(d.z - key.Z) <= 1);
            bool mine = true;
            if (fell >= 0) { mine = dug[fell].own; dug.RemoveAt(fell); }
            if (mine && placed.Add(key)) dirty = true;
        }

        void Save()
        {
            if (!dirty) return;
            dirty = false;
            var data = new OwnSoilFile { Zones = Zones };
            foreach (var p in placed) { data.Placed.Add(p.x); data.Placed.Add(p.y); data.Placed.Add(p.z); }
            capi.StoreModConfig(data, file);
        }
    }
}
