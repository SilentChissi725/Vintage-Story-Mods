using System;
using System.Collections.Generic;
using ChissiMarkers;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace WildBeehiveMarker
{
    public class HiveConfig
    {
        public bool Markers = true;
        public bool RemoveOldMarkers = true;
        public int Radius = 100;            // blocks, only in areas your game has loaded
        public string Color = "#FFD000";
        public string Icon = "bee";         // falls back to a circle if the game has no such icon
    }

    public class WildBeehiveMarkerSystem : ModSystem
    {
        const string ConfigFile = "wildbeehivemarker.json";
        const string MarkerName = "Wild beehive";
        const int SameHive = 1;             // blocks
        const int ChunkSize = 32;

        ICoreClientAPI capi;
        HiveConfig config = new HiveConfig();
        MarkerBook markers;
        string icon = "circle", color = "#FFD000";

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            LoadConfig();
            api.Event.LevelFinalize += () =>
            {
                icon = MapIcons.Find(api, config.Icon);
                color = MapIcons.Color(config.Color, "#FFD000");
                markers = new MarkerBook(api, "wildbeehivemarker");
                new MarkerSettings(api, "wildbeehivemarker", "Wild beehives").Standard(markers, "beehives", "wild beehives", "the hive is gone",
                    () => config.Markers, on => { config.Markers = on; SaveConfig(); },
                    () => config.RemoveOldMarkers, on => { config.RemoveOldMarkers = on; SaveConfig(); });
                api.Event.RegisterGameTickListener(Scan, 2000);
                api.Event.RegisterGameTickListener(CheckOldMarkers, 2000);
            };
        }

        void LoadConfig()
        {
            try
            {
                config = capi.LoadModConfig<HiveConfig>(ConfigFile) ?? new HiveConfig();
                SaveConfig();       // so settings added by an update show up in the file
            }
            catch (Exception e)
            {
                config = new HiveConfig();
                capi.Logger.Warning("[wildbeehivemarker] could not read " + ConfigFile + ", using defaults: " + e.Message);
            }
        }

        void SaveConfig() => capi.StoreModConfig(config, ConfigFile);

        // Wild hives are "wildbeehive-..." (hanging) or "wildbeehive-inlog-..." (inside a trunk). Skeps are "skep-...".
        public static bool IsWildHive(string path) => path != null && path.StartsWith("wildbeehive");

        void Scan(float dt)
        {
            var player = capi.World.Player;
            if (player?.Entity == null || !config.Markers) return;

            var acc = capi.World.BlockAccessor;
            BlockPos p = player.Entity.Pos.AsBlockPos;
            if (p.dimension != 0) return;
            int radius = GameMath.Clamp(config.Radius, 8, 256);

            // Hives store data, so each chunk lists them. That is much cheaper than checking every block.
            for (int cx = Chunk(p.X - radius); cx <= Chunk(p.X + radius); cx++)
            for (int cz = Chunk(p.Z - radius); cz <= Chunk(p.Z + radius); cz++)
            for (int cy = Math.Max(0, Chunk(p.Y - radius)); cy <= Math.Min(Chunk(acc.MapSizeY - 1), Chunk(p.Y + radius)); cy++)
            {
                var entities = acc.GetChunk(cx, cy, cz)?.BlockEntities;
                if (entities == null || entities.Count == 0) continue;
                try
                {
                    foreach (BlockEntity be in entities.Values)
                    {
                        BlockPos pos = be?.Pos;
                        if (pos == null || Math.Abs(pos.X - p.X) > radius || Math.Abs(pos.Z - p.Z) > radius) continue;
                        if (!IsWildHive(acc.GetBlock(pos)?.Code?.Path)) continue;
                        if (markers.Has(MarkerName, pos.X, pos.Z, SameHive)) continue;
                        markers.Add(MarkerName, pos.X, pos.Y, pos.Z, icon, color);
                        return;   // one per pass, so chat isn't flooded
                    }
                }
                catch (InvalidOperationException) { }   // the chunk changed while reading; the next pass tries again
            }
        }

        void CheckOldMarkers(float dt)
        {
            if (!config.RemoveOldMarkers) return;
            foreach (Placed p in markers.Near(GameMath.Clamp(config.Radius, 8, 256)))
            {
                int y = markers.HeightOf(p);
                if (y < 0 || !MarkerBook.Loaded(capi, p.X - 1, p.X + 1, y - 1, y + 1, p.Z - 1, p.Z + 1)) continue;
                markers.Report(p, HiveAt(p.X, y, p.Z), 2);
            }
        }

        bool HiveAt(int px, int py, int pz)
        {
            BlockPos pos = new BlockPos(0);
            for (int x = px - 1; x <= px + 1; x++)
            for (int y = py - 1; y <= py + 1; y++)
            for (int z = pz - 1; z <= pz + 1; z++)
                if (IsWildHive(capi.World.BlockAccessor.GetBlock(pos.Set(x, y, z))?.Code?.Path)) return true;
            return false;
        }

        static int Chunk(int block) => (int)Math.Floor(block / (double)ChunkSize);
    }
}
