using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace WildBeehiveMarker
{
    public class HiveConfig
    {
        public int Radius = 100;            // blocks, only in areas your game has loaded
        public string Color = "#FFD000";
        public string Icon = "bee";         // falls back to a circle if the game has no such icon
    }

    public class WildBeehiveMarkerSystem : ModSystem
    {
        const string ConfigFile = "wildbeehivemarker.json";
        const string MarkerName = "Wild beehive";
        const int SameHive = 1;             // blocks

        ICoreClientAPI capi;
        HiveConfig config = new HiveConfig();
        Waypoints waypoints;
        string icon = "circle", color = "#FFD000";

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            LoadConfig();
            api.Event.LevelFinalize += () =>
            {
                icon = FindIcon(config.Icon);
                color = CheckColor(config.Color);
                waypoints = new Waypoints(api, "wildbeehivemarker");
                api.Event.RegisterGameTickListener(Scan, 2000);
            };
        }

        void LoadConfig()
        {
            try
            {
                config = capi.LoadModConfig<HiveConfig>(ConfigFile);
                if (config == null) capi.StoreModConfig(config = new HiveConfig(), ConfigFile);
            }
            catch (Exception e)
            {
                config = new HiveConfig();
                capi.Logger.Warning("[wildbeehivemarker] could not read " + ConfigFile + ", using defaults: " + e.Message);
            }
        }

        string FindIcon(string wanted)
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

        static string CheckColor(string hex)
        {
            hex = (hex ?? "").TrimStart('#');
            return hex.Length == 6 && int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out _) ? "#" + hex : "#FFD000";
        }

        // Wild hives are "wildbeehive-..." (hanging) or "wildbeehive-inlog-..." (inside a trunk). Skeps are "skep-...".
        public static bool IsWildHive(string path) => path != null && path.StartsWith("wildbeehive");

        void Scan(float dt)
        {
            var player = capi.World.Player;
            if (player?.Entity == null) return;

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
                        if (waypoints.Has(MarkerName, pos.X, pos.Z, SameHive)) continue;
                        waypoints.Add(MarkerName, pos.X, pos.Y, pos.Z, icon, color);
                        return;   // one per pass, so chat isn't flooded
                    }
                }
                catch (InvalidOperationException) { }   // the chunk changed while reading; the next pass tries again
            }
        }

        const int ChunkSize = 32;
        static int Chunk(int block) => (int)Math.Floor(block / (double)ChunkSize);
    }
}
