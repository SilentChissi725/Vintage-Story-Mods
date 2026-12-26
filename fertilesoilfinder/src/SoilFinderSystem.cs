using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace SoilFinder
{
    public class SoilConfig
    {
        public int Radius = 40;              // blocks, horizontal
        public int MinPatchSize = 1;         // 1 = point to any exposed block
        public int FarmlandDistance = 10;    // ignore soil this close to farmland, 0 = off
        public bool Waypoints = true;
        public int WaypointMinPatchSize = 12;
        public string WaypointColor = "#00C8FF";
    }

    public class SoilFinderSystem : ModSystem
    {
        const int Vertical = 24;

        ICoreClientAPI capi;
        SoilConfig config = new SoilConfig();
        Waypoints waypoints;
        SoilHud hud;
        bool enabled = true;
        byte[] kind;                 // by block id: 1 = high fertility soil, 2 = farmland

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            api.Input.RegisterHotKey("soilfinder", "Toggle fertile soil finder", GlKeys.F,
                HotkeyType.GUIOrOtherControls, altPressed: true);
            api.Input.SetHotKeyHandler("soilfinder", key =>
            {
                enabled = !enabled;
                capi.ShowChatMessage("[Soil Finder] " + (enabled ? "on" : "off"));
                if (hud != null) Scan(0);
                return true;
            });
            api.Event.LevelFinalize += OnLevelFinalize;
        }

        void OnLevelFinalize()
        {
            try
            {
                SoilConfig loaded = capi.LoadModConfig<SoilConfig>("soilfinder-settings.json");
                if (loaded != null) config = loaded;
                else capi.StoreModConfig<SoilConfig>(config, "soilfinder-settings.json");
            }
            catch (Exception e) { capi.Logger.Warning("[soilfinder] bad soilfinder-settings.json, using defaults: " + e.Message); }

            int count = capi.World.Blocks.Count;
            kind = new byte[count + 1];
            for (int i = 0; i < count; i++)
            {
                Block b = capi.World.Blocks[i];
                if (b == null || b.Code == null || b.BlockId >= kind.Length) continue;
                // "soil-compost" is high fertility; "soil-high" is terra preta, deliberately left out
                if (b.Code.Path.StartsWith("soil-compost")) kind[b.BlockId] = 1;
                else if (b.Code.Path.StartsWith("farmland")) kind[b.BlockId] = 2;
            }

            waypoints = new Waypoints(capi, "soilfinder");
            hud = new SoilHud(capi);
            capi.Event.RegisterGameTickListener(Scan, 2000);
        }

        // Leaves, snow and tree trunks on top still count as wild ground worth showing
        public static bool Buries(Block top)
        {
            if (top.BlockMaterial == EnumBlockMaterial.Leaves || top.BlockMaterial == EnumBlockMaterial.Snow) return false;
            return !top.Code.Path.StartsWith("log-grown");
        }

        static int Rgb(string hex)
        {
            try
            {
                string h = (hex ?? "").TrimStart('#');
                if (h.Length == 6) return Convert.ToInt32(h, 16);
            }
            catch (FormatException) { }
            return 0x00C8FF;
        }

        void Scan(float dt)
        {
            var player = capi.World.Player;
            if (player?.Entity == null) return;

            if (!enabled) { hud.Show(null); return; }

            IBlockAccessor acc = capi.World.BlockAccessor;
            BlockPos p = player.Entity.Pos.AsBlockPos;
            int radius = GameMath.Clamp(config.Radius, 8, 64);
            int farmDist = GameMath.Clamp(config.FarmlandDistance, 0, 32);
            int half = radius + farmDist;        // wider, to see farmland just outside the radius
            int n = half * 2 + 1;
            bool[,] soil = new bool[n, n];
            bool[,] farm = new bool[n, n];
            int[,] height = new int[n, n];
            BlockPos above = new BlockPos();

            for (int i = 0; i < n; i++)
            for (int k = 0; k < n; k++)
            {
                int x = p.X - half + i, z = p.Z - half + k;
                for (int y = p.Y + Vertical; y >= p.Y - Vertical; y--)
                {
                    int id = acc.GetBlockId(x, y, z);
                    if (id <= 0 || id >= kind.Length || kind[id] == 0) continue;
                    if (kind[id] == 2) { farm[i, k] = true; break; }
                    if (Math.Abs(i - half) > radius || Math.Abs(k - half) > radius) break;

                    // exposed: nothing solid and no water on top (grass and flowers are fine)
                    above.Set(x, y + 1, z);
                    Block top = acc.GetBlock(above, BlockLayersAccess.Solid);
                    if (top.Id != 0 && top.CollisionBoxes != null && top.CollisionBoxes.Length > 0 && Buries(top)) continue;
                    if (acc.GetBlock(above, BlockLayersAccess.Fluid).Id != 0) continue;
                    soil[i, k] = true;
                    height[i, k] = y;
                    break;
                }
            }

            int[,] patch = PatchFinder.Find(soil, farm, farmDist, Math.Max(1, config.MinPatchSize));
            int[] size = new int[n * n + 1];
            int bestI = 0, bestK = 0, best = int.MaxValue;
            for (int i = 0; i < n; i++)
            for (int k = 0; k < n; k++)
            {
                int id = patch[i, k];
                if (id == 0) continue;
                size[id]++;
                int d = (i - half) * (i - half) + (k - half) * (k - half);
                if (d < best) { best = d; bestI = i; bestK = k; }
            }

            if (best == int.MaxValue) { hud.Show(null); return; }   // nothing found: hide the panel
            int dist = (int)Math.Round(Math.Sqrt(best));
            string dir = PatchFinder.Direction(bestI - half, bestK - half);
            hud.Show((dist == 0 ? "Fertile soil: right here" : "Fertile soil: " + dir + ", " + dist + (dist == 1 ? " block" : " blocks"))
                + " (patch of " + size[patch[bestI, bestK]] + ")");

            if (!config.Waypoints) return;
            // one waypoint per pass, at the first cell found of a big enough patch
            for (int i = 0; i < n; i++)
            for (int k = 0; k < n; k++)
            {
                int id = patch[i, k];
                if (id == 0 || size[id] < config.WaypointMinPatchSize) continue;
                int x = p.X - half + i, z = p.Z - half + k;
                // skip the whole patch if any part of it is already marked
                if (waypoints.Has("High fertility soil", x, z, 32)) size[id] = 0;
            }
            for (int i = 0; i < n; i++)
            for (int k = 0; k < n; k++)
            {
                int id = patch[i, k];
                if (id == 0 || size[id] < config.WaypointMinPatchSize) continue;
                waypoints.Add("High fertility soil", p.X - half + i, height[i, k] + 1, p.Z - half + k,
                    "circle", "#" + Rgb(config.WaypointColor).ToString("X6"));
                return;
            }
        }
    }

    public class SoilHud : HudElement
    {
        public override string ToggleKeyCombinationCode => null;
        public override bool Focusable => false;
        string last;

        public SoilHud(ICoreClientAPI capi) : base(capi)
        {
            ElementBounds dialog = ElementBounds.Fixed(EnumDialogArea.CenterTop, 0, 165, 340, 30);
            ElementBounds text = ElementBounds.Fixed(0, 6, 340, 20);
            SingleComposer = capi.Gui.CreateCompo("soilfinder", dialog)
                .AddShadedDialogBG(ElementBounds.Fixed(0, 0, 340, 30), false)
                .AddDynamicText("", CairoFont.WhiteSmallText().WithOrientation(EnumTextOrientation.Center), text, "text")
                .Compose();
        }

        public void Show(string text)
        {
            if (text == last) return;
            last = text;
            if (text == null) { TryClose(); return; }
            SingleComposer.GetDynamicText("text").SetNewText(text, false, true);
            TryOpen();
        }
    }
}
