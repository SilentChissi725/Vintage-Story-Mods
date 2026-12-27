using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace RapidsMarker
{
    public class RapidsConfig
    {
        public int Radius = 100;            // blocks, only in areas your game has loaded
        public string Color = "#73CCFF";
        public string Icon = "circle";      // any map icon name
        public int GroupDistance = 4;       // sources this close together share one waypoint
    }

    public class RapidsMarkerSystem : ModSystem
    {
        const string ConfigFile = "rapidsmarker.json";
        const string MarkerName = "Rapids source";
        const int ChunkSize = 32;
        const int SourceLevel = 7;          // the game's level for a full source block
        const int RescanMs = 60000;         // look at a chunk again after this long
        const int ChunksPerTick = 6;        // keeps the work per tick small

        ICoreClientAPI capi;
        RapidsConfig config = new RapidsConfig();
        Waypoints waypoints;
        string icon = "circle", color = "#73CCFF";
        readonly HashSet<int> sources = new HashSet<int>();                 // block ids
        readonly Dictionary<Vec3i, long> scanned = new Dictionary<Vec3i, long>();
        readonly Queue<BlockPos> found = new Queue<BlockPos>();

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            LoadConfig();
            api.Event.LevelFinalize += () =>
            {
                foreach (Block b in api.World.Blocks)
                    if (b?.Code != null && IsRapidsSource(b.Code.Path, b.LiquidLevel)) sources.Add(b.BlockId);
                if (sources.Count == 0)
                {
                    api.Logger.Warning("[rapidsmarker] this game has no rapids source block, nothing to mark");
                    return;
                }
                icon = FindIcon(config.Icon);
                color = CheckColor(config.Color);
                waypoints = new Waypoints(api, "rapidsmarker");
                api.Event.RegisterGameTickListener(Scan, 100);
                api.Event.RegisterGameTickListener(AddNext, 1500);          // spaced out, so chat isn't flooded
            };
        }

        // Rapids are "rapidwater-<flow>-<level>"; regular water is "water-..."
        public static bool IsRapidsSource(string path, int level) => level == SourceLevel && path.StartsWith("rapidwater-");

        void LoadConfig()
        {
            try
            {
                config = capi.LoadModConfig<RapidsConfig>(ConfigFile);
                if (config == null) capi.StoreModConfig(config = new RapidsConfig(), ConfigFile);
            }
            catch (Exception e)
            {
                config = new RapidsConfig();
                capi.Logger.Warning("[rapidsmarker] could not read " + ConfigFile + ", using defaults: " + e.Message);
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
            return hex.Length == 6 && int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out _) ? "#" + hex : "#73CCFF";
        }

        void Scan(float dt)
        {
            var player = capi.World.Player;
            if (player?.Entity == null) return;
            var acc = capi.World.BlockAccessor;
            BlockPos p = player.Entity.Pos.AsBlockPos;
            if (p.dimension != 0) return;

            int radius = GameMath.Clamp(config.Radius, 8, 256);
            long now = capi.ElapsedMilliseconds;
            if (scanned.Count > 20000) scanned.Clear();
            int budget = ChunksPerTick;
            int topY = Chunk(acc.MapSizeY - 1);

            for (int cx = Chunk(p.X - radius); cx <= Chunk(p.X + radius); cx++)
            for (int cz = Chunk(p.Z - radius); cz <= Chunk(p.Z + radius); cz++)
            for (int cy = Math.Max(0, Chunk(p.Y - radius)); cy <= Math.Min(topY, Chunk(p.Y + radius)); cy++)
            {
                var key = new Vec3i(cx, cy, cz);
                if (scanned.TryGetValue(key, out long last) && now - last < RescanMs) continue;
                IWorldChunk chunk = acc.GetChunk(cx, cy, cz);
                if (chunk == null || chunk.Disposed) continue;              // not loaded yet, try again next time
                scanned[key] = now;
                if (chunk.Empty) continue;
                ScanChunk(chunk, cx, cy, cz);
                if (--budget <= 0) return;
            }
        }

        void ScanChunk(IWorldChunk chunk, int cx, int cy, int cz)
        {
            chunk.Unpack_ReadOnly();
            IChunkBlocks data = chunk.Data;
            if (data == null) return;
            for (int i = 0; i < ChunkSize * ChunkSize * ChunkSize; i++)
            {
                int fluid = data.GetFluid(i);
                if (fluid == 0 || !sources.Contains(fluid)) continue;
                // index = (y * size + z) * size + x
                found.Enqueue(new BlockPos(cx * ChunkSize + i % ChunkSize, cy * ChunkSize + i / (ChunkSize * ChunkSize),
                    cz * ChunkSize + i / ChunkSize % ChunkSize, 0));
            }
        }

        void AddNext(float dt)
        {
            int near = GameMath.Clamp(config.GroupDistance, 0, 64);
            while (found.Count > 0)
            {
                BlockPos pos = found.Dequeue();
                if (waypoints.Has(MarkerName, pos.X, pos.Z, near)) continue;
                waypoints.Add(MarkerName, pos.X, pos.Y, pos.Z, icon, color);
                return;
            }
        }

        static int Chunk(int block) => (int)Math.Floor(block / (double)ChunkSize);
    }
}
