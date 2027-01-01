using System;
using System.Collections.Generic;
using ChissiMarkers;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace ResinMarker
{
    public class ResinMarkerSystem : ModSystem
    {
        // ---- tweak these ----
        const int RadiusXZ = 28;
        const int DownY = 16;
        const int UpY = 32;
        const int ScanIntervalMs = 750;
        const int HighlightSlot = 4217;
        const string ConfigFile = "resinmarker-colors.json";

        ICoreClientAPI capi;
        byte[] leaking;            // indexed by block id: 0 = none, 1 = ready, 2 = harvested
        ResinConfig config = new ResinConfig();

        public override bool ShouldLoad(EnumAppSide forSide)
        {
            return forSide == EnumAppSide.Client;
        }

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            LoadConfig();
            capi.Event.LevelFinalize += OnLevelFinalize;
        }

        void OnLevelFinalize()
        {
            int count = capi.World.Blocks.Count;
            leaking = new byte[count + 1];
            int found = 0;
            for (int i = 0; i < count; i++)
            {
                Block b = capi.World.Blocks[i];
                if (b == null || b.Code == null) continue;
                if (b.BlockId >= leaking.Length) continue;
                // ready to harvest: log-resin-<wood>-<rotation>
                // already harvested: log-resinharvested-<wood>-<rotation>
                if (b.Code.Path.StartsWith("log-resin-")) { leaking[b.BlockId] = 1; found++; }
                else if (b.Code.Path.StartsWith("log-resinharvested-")) { leaking[b.BlockId] = 2; found++; }
            }

            if (found == 0)
            {
                capi.Logger.Warning("[resinmarker] this game has no resin logs, nothing to mark");
                return;
            }
            capi.Logger.Notification("[resinmarker] tracking " + found + " leaking log block types");
            new MarkerSettings(capi, "resinmarker", "Resin").Switch("on", "Highlight resin trees",
                "The colored blocks on resin logs and at the bottom of the tree. This mod puts nothing on your map.",
                () => config.Enabled, SetOn);
            capi.ChatCommands.Create("resin")
                .WithDescription("Turn the resin highlights on or off")
                .HandleWith(args =>
                {
                    SetOn(!config.Enabled);
                    return TextCommandResult.Success("Resin highlights are " + (config.Enabled ? "on" : "off") + ".");
                });
            capi.Event.RegisterGameTickListener(Scan, ScanIntervalMs);
        }

        // Settings live in VintagestoryData/ModConfig/resinmarker-colors.json
        void LoadConfig()
        {
            try
            {
                config = capi.LoadModConfig<ResinConfig>(ConfigFile) ?? new ResinConfig();
                SaveConfig();       // so settings added by an update show up in the file
            }
            catch (Exception e)
            {
                config = new ResinConfig();
                capi.Logger.Warning("[resinmarker] could not read " + ConfigFile + ", using defaults: " + e.Message);
            }
        }

        void SaveConfig() => capi.StoreModConfig(config, ConfigFile);

        void SetOn(bool on)
        {
            config.Enabled = on;
            SaveConfig();
            if (!on) capi.World.HighlightBlocks(capi.World.Player, HighlightSlot, new List<BlockPos>(), new List<int>());
        }

        // Highlight colors are packed red-first, so this must be ColorFromRgba (not ToRgba)
        static int Color(string hex, int alpha, int fallback)
        {
            int rgb = fallback;
            try { if (hex != null && hex.TrimStart('#').Length == 6) rgb = Convert.ToInt32(hex.TrimStart('#'), 16); }
            catch (FormatException) { }
            return ColorUtil.ColorFromRgba((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255, alpha);
        }

        void Scan(float dt)
        {
            IPlayer player = capi.World.Player;
            if (player == null || player.Entity == null || !config.Enabled) return;

            IBlockAccessor acc = capi.World.BlockAccessor;
            BlockPos p = player.Entity.Pos.AsBlockPos;

            MarkSet marks = new MarkSet();

            int readyLog   = Color(config.ReadyResinLog, 190, 0xFFE000);
            int readyBase  = Color(config.ReadyTrunkBase, 130, 0x00C800);
            int usedLog    = Color(config.HarvestedResinLog, 190, 0xFF8000);
            int usedBase   = Color(config.HarvestedTrunkBase, 130, 0xFF0000);

            for (int x = p.X - RadiusXZ; x <= p.X + RadiusXZ; x++)
            for (int z = p.Z - RadiusXZ; z <= p.Z + RadiusXZ; z++)
            for (int y = p.Y - DownY; y <= p.Y + UpY; y++)
            {
                int id = acc.GetBlockId(x, y, z);
                if (id <= 0 || id >= leaking.Length || leaking[id] == 0) continue;

                bool ready = leaking[id] == 1;
                int logColor = ready ? readyLog : usedLog;
                int baseColor = ready ? readyBase : usedBase;

                BlockPos leak = new BlockPos(x, y, z);
                // priority: a resin log's own color always beats a trunk base color
                marks.Add(leak, logColor, ready ? 4 : 3);

                string wood = WoodOf(acc.GetBlock(leak));
                BlockPos bottom = leak.Copy();
                for (int i = 0; i < 64; i++)
                {
                    BlockPos below = bottom.DownCopy();
                    if (!IsLogOf(acc.GetBlock(below), wood)) break;
                    bottom = below;
                }

                // only the bottom-most log: green if any leak on this trunk is ready, else red
                marks.Add(bottom, baseColor, ready ? 2 : 1);
            }

            var posList = new List<BlockPos>();
            var colList = new List<int>();
            for (int i = 0; i < marks.Count; i++)
            {
                posList.Add(marks.Pos[i]);
                colList.Add(marks.Color[i]);
            }
            capi.World.HighlightBlocks(player, HighlightSlot, posList, colList);
        }

        static string WoodOf(Block b)
        {
            if (b == null || b.Code == null) return null;
            string[] parts = b.Code.Path.Split('-');
            return parts.Length >= 3 ? parts[2] : null;
        }

        static bool IsLogOf(Block b, string wood)
        {
            if (b == null || b.Code == null || wood == null) return false;
            return b.Code.Path.StartsWith("log-") && WoodOf(b) == wood;
        }
    }

    public class ResinConfig
    {
        public bool Enabled = true;
        public string ReadyResinLog = "#FFE000";
        public string HarvestedResinLog = "#FF8000";
        public string ReadyTrunkBase = "#00C800";
        public string HarvestedTrunkBase = "#FF0000";
    }

    // One color per block position
    class MarkSet
    {
        public BlockPos[] Pos = new BlockPos[64];
        public int[] Color = new int[64];
        int[] priority = new int[64];
        public int Count;

        public void Add(BlockPos pos, int color, int prio)
        {
            for (int i = 0; i < Count; i++)
            {
                if (Pos[i].X != pos.X || Pos[i].Y != pos.Y || Pos[i].Z != pos.Z) continue;
                if (prio > priority[i]) { Color[i] = color; priority[i] = prio; }
                return;
            }
            if (Count == Pos.Length)
            {
                Array.Resize(ref Pos, Count * 2);
                Array.Resize(ref Color, Count * 2);
                Array.Resize(ref priority, Count * 2);
            }
            Pos[Count] = pos; Color[Count] = color; priority[Count] = prio;
            Count++;
        }
    }
}
