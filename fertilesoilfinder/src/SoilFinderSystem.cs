using System;
using System.Collections.Generic;
using ChissiMarkers;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace SoilFinder
{
    public class SoilConfig
    {
        public bool ShowDirection = true;    // the line of text on screen, Alt+F
        public int Radius = 40;              // blocks, horizontal
        public int MinPatchSize = 1;         // 1 = point to any exposed block
        public int FarmlandDistance = 10;    // ignore soil this close to farmland and planted berry bushes, 0 = off
        public bool IgnorePlacedSoil = true;
        public bool Waypoints = true;
        public bool RemoveOldWaypoints = true;
        public int WaypointMinPatchSize = 12;
        public string WaypointColor = "#00C8FF";
        public int IgnoreAreaRadius = 16;    // for the "Ignore soil around me" button
    }

    public class SoilFinderSystem : ModSystem
    {
        const string ConfigFile = "soilfinder-settings.json";
        const string MarkerName = "High fertility soil";
        const int Vertical = 24;
        const int SameMarker = 32;           // soil this close to a marker belongs to it

        ICoreClientAPI capi;
        SoilConfig config = new SoilConfig();
        MarkerBook markers;
        OwnSoil own;
        SoilHud hud;
        byte[] kind;                         // by block id
        int nextCheck;

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            api.Input.RegisterHotKey("soilfinder", "Toggle fertile soil direction", GlKeys.F,
                HotkeyType.GUIOrOtherControls, altPressed: true);
            api.Input.SetHotKeyHandler("soilfinder", key =>
            {
                if (hud == null) return true;
                SetDirection(!config.ShowDirection);
                capi.ShowChatMessage("[Soil Finder] direction " + (config.ShowDirection ? "on" : "off"));
                return true;
            });
            api.Event.LevelFinalize += OnLevelFinalize;
        }

        void OnLevelFinalize()
        {
            try
            {
                config = capi.LoadModConfig<SoilConfig>(ConfigFile) ?? new SoilConfig();
                SaveConfig();       // so settings added by an update show up in the file
            }
            catch (Exception e)
            {
                config = new SoilConfig();
                capi.Logger.Warning("[fertilesoilfinder] bad " + ConfigFile + ", using defaults: " + e.Message);
            }

            int count = capi.World.Blocks.Count;
            kind = new byte[count + 1];
            for (int i = 0; i < count; i++)
            {
                Block b = capi.World.Blocks[i];
                if (b?.Code == null || b.BlockId >= kind.Length) continue;
                kind[b.BlockId] = KindOf(b.Code.Path);
            }

            markers = new MarkerBook(capi, "soilfinder");
            own = new OwnSoil(capi, id => id > 0 && id < kind.Length && kind[id] == SoilView.Soil);
            hud = new SoilHud(capi);
            AddSettings();
            capi.Event.RegisterGameTickListener(Scan, 2000);
            capi.Event.RegisterGameTickListener(CheckOldMarkers, 1000);
        }

        public static byte KindOf(string path)
        {
            // "soil-compost" is high fertility; "soil-high" is terra preta, deliberately left out
            if (path.StartsWith("soil-compost")) return SoilView.Soil;
            // berry bushes: "fruitingbush-wild-..." is natural, "-grown-" and cuttings were planted
            if (path.StartsWith("farmland") || path.StartsWith("fruitingbush-grown") || path.StartsWith("fruitingbushcutting")) return SoilView.Farm;
            return 0;
        }

        void SaveConfig() => capi.StoreModConfig(config, ConfigFile);

        void SetDirection(bool on)
        {
            config.ShowDirection = on;
            SaveConfig();
            Scan(0);
        }

        void AddSettings()
        {
            var s = new MarkerSettings(capi, "fertilesoilfinder", "Fertile soil");
            s.Switch("direction", "Show direction on screen", "The line with the direction and distance to the nearest soil. Same as Alt+F.",
                () => config.ShowDirection, SetDirection);
            s.Standard(markers, "soilfinder", "high fertility soil", "all of its soil has been dug up",
                () => config.Waypoints, on => { config.Waypoints = on; SaveConfig(); },
                () => config.RemoveOldWaypoints, on => { config.RemoveOldWaypoints = on; SaveConfig(); });
            s.Slider("patch", "Smallest patch to mark", "Patches with fewer blocks get no marker.", 1, 60, 1, "0 'blocks'",
                () => config.WaypointMinPatchSize, v => { config.WaypointMinPatchSize = v; SaveConfig(); });
            s.Switch("placed", "Ignore soil you placed", "Skips high fertility soil placed by you, or by others near you, while this mod is on.",
                () => config.IgnorePlacedSoil, on => { config.IgnorePlacedSoil = on; SaveConfig(); });
            s.Slider("farm", "Ignore soil near farms", "Skips soil this close to farmland and planted berry bushes. 0 = don't skip.", 0, 32, 1, "0 'blocks'",
                () => config.FarmlandDistance, v => { config.FarmlandDistance = v; SaveConfig(); });
            s.Slider("size", "Size of an ignored area", "How far the button below reaches in each direction.", 4, 48, 1, "0 'blocks'",
                () => config.IgnoreAreaRadius, v => { config.IgnoreAreaRadius = v; SaveConfig(); });
            s.Button("ignore", "Ignore soil around me", () => "For a farm or garden you already built. Its marker goes away too.", "Ignore here", false, IgnoreHere);
            s.Button("unignore", "Forget ignored areas", () => own.Zones.Count + (own.Zones.Count == 1 ? " area is" : " areas are") + " ignored in this world.",
                "Forget all", true, () => { own.Zones.Clear(); own.ZonesChanged(); Scan(0); });
        }

        void IgnoreHere()
        {
            BlockPos p = capi.World.Player?.Entity?.Pos.AsBlockPos;
            if (p == null) return;
            own.Zones.Add(new Zone { X = p.X, Z = p.Z, Radius = config.IgnoreAreaRadius });
            own.ZonesChanged();
            Scan(0);
        }

        SoilView Look(int cx, int cz, int radius, int top, int bottom, int minSize) =>
            new SoilView(capi.World.BlockAccessor, kind, own, config.IgnorePlacedSoil, cx, cz, radius,
                GameMath.Clamp(config.FarmlandDistance, 0, 32), top, bottom, minSize);

        void Scan(float dt)
        {
            var player = capi.World.Player;
            if (player?.Entity == null) return;
            BlockPos p = player.Entity.Pos.AsBlockPos;
            if (p.dimension != 0) { hud.Show(null); return; }

            SoilView view = Look(p.X, p.Z, GameMath.Clamp(config.Radius, 8, 64), p.Y + Vertical, p.Y - Vertical, config.MinPatchSize);
            own.LastView = view;

            ShowNearest(view, p);
            GrowAreas(view);
            if (config.Waypoints) MarkOne(view);
        }

        void ShowNearest(SoilView view, BlockPos p)
        {
            int bestI = 0, bestK = 0, best = int.MaxValue, half = view.N / 2;
            for (int i = 0; i < view.N; i++)
            for (int k = 0; k < view.N; k++)
            {
                if (view.Patch[i, k] == 0) continue;
                int d = (i - half) * (i - half) + (k - half) * (k - half);
                if (d < best) { best = d; bestI = i; bestK = k; }
            }
            if (!config.ShowDirection || best == int.MaxValue) { hud.Show(null); return; }   // nothing found: hide the panel

            int dist = (int)Math.Round(Math.Sqrt(best));
            string dir = PatchFinder.Direction(bestI - half, bestK - half);
            hud.Show((dist == 0 ? "Fertile soil: right here" : "Fertile soil: " + dir + ", " + dist + (dist == 1 ? " block" : " blocks"))
                + " (patch of " + view.Size[view.Patch[bestI, bestK]] + ")");
        }

        // One waypoint per pass, at the first block found of a big enough patch without a marker
        void MarkOne(SoilView view)
        {
            bool[] marked = new bool[view.Size.Length];
            for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i < view.N; i++)
            for (int k = 0; k < view.N; k++)
            {
                int id = view.Patch[i, k];
                if (id == 0 || marked[id] || view.Size[id] < config.WaypointMinPatchSize) continue;
                int x = view.X0 + i, z = view.Z0 + k, y = view.Height[i, k];
                if (pass == 0) { marked[id] = markers.Has(MarkerName, x, z, SameMarker); continue; }

                Placed p = markers.Add(MarkerName, x, y + 1, z, "circle", MapIcons.Color(config.WaypointColor, "#00C8FF"));
                p.Area = new[] { x, x, z, z, y, y };
                Grow(p, view, id);
                markers.Changed();
                return;
            }
        }

        // ---- removing markers whose soil is gone ----

        // A marker stands for one patch. Remember how far that patch reaches, as more of it comes into view.
        void GrowAreas(SoilView view)
        {
            foreach (Placed p in markers.Near(config.Radius + SameMarker + 32))
            {
                if (p.Name != MarkerName || p.Area == null || p.Area.Length != 6) continue;
                var ids = new HashSet<int>();
                for (int x = Math.Max(view.X0, p.Area[0]); x <= Math.Min(view.X0 + view.N - 1, p.Area[1]); x++)
                for (int z = Math.Max(view.Z0, p.Area[2]); z <= Math.Min(view.Z0 + view.N - 1, p.Area[3]); z++)
                {
                    int id = view.Patch[x - view.X0, z - view.Z0];
                    if (id != 0) ids.Add(id);
                }
                bool grew = false;
                foreach (int id in ids) grew |= Grow(p, view, id);
                if (grew) markers.Changed();
            }
        }

        static bool Grow(Placed p, SoilView view, int id)
        {
            bool grew = false;
            for (int i = 0; i < view.N; i++)
            for (int k = 0; k < view.N; k++)
            {
                int x = view.X0 + i, z = view.Z0 + k, y = view.Height[i, k];
                if (view.Patch[i, k] != id || Math.Abs(x - p.X) > SameMarker || Math.Abs(z - p.Z) > SameMarker) continue;
                int[] a = p.Area;
                if (x < a[0]) { a[0] = x; grew = true; }
                if (x > a[1]) { a[1] = x; grew = true; }
                if (z < a[2]) { a[2] = z; grew = true; }
                if (z > a[3]) { a[3] = z; grew = true; }
                if (y < a[4]) { a[4] = y; grew = true; }
                if (y > a[5]) { a[5] = y; grew = true; }
            }
            return grew;
        }

        // Looks at one nearby marker per call
        void CheckOldMarkers(float dt)
        {
            if (!config.RemoveOldWaypoints) return;
            List<Placed> near = markers.Near(64);
            if (near.Count == 0) return;
            Placed p = near[nextCheck++ % near.Count];
            if (p.Name != MarkerName) return;
            int y = markers.HeightOf(p);
            if (y < 0) return;

            int top = (p.Area != null ? p.Area[5] : y) + 4, bottom = (p.Area != null ? p.Area[4] : y) - 8;
            if (p.Area == null) { top += 12; bottom -= 12; }
            int reach = SameMarker + GameMath.Clamp(config.FarmlandDistance, 0, 32);
            if (!MarkerBook.Loaded(capi, p.X - reach, p.X + reach, bottom, top, p.Z - reach, p.Z + reach)) return;

            SoilView view = Look(p.X, p.Z, SameMarker, top, bottom, 1);
            if (p.Area == null) FindArea(p, view, near);
            markers.Report(p, p.Area != null && SoilLeft(p, view), 3);
        }

        static bool SoilLeft(Placed p, SoilView view)
        {
            int[] a = p.Area;
            for (int x = Math.Max(view.X0, a[0] - 2); x <= Math.Min(view.X0 + view.N - 1, a[1] + 2); x++)
            for (int z = Math.Max(view.Z0, a[2] - 2); z <= Math.Min(view.Z0 + view.N - 1, a[3] + 2); z++)
                if (view.Patch[x - view.X0, z - view.Z0] != 0) return true;
            return false;
        }

        // For markers made by an older version: the nearest patch that is at the marker or big enough for one
        void FindArea(Placed p, SoilView view, List<Placed> near)
        {
            int best = int.MaxValue, id = 0, bx = 0, by = 0, bz = 0;
            for (int i = 0; i < view.N; i++)
            for (int k = 0; k < view.N; k++)
            {
                int patch = view.Patch[i, k];
                if (patch == 0) continue;
                int x = view.X0 + i, z = view.Z0 + k, far = Math.Max(Math.Abs(x - p.X), Math.Abs(z - p.Z));
                if (far >= best || (far > 3 && view.Size[patch] < config.WaypointMinPatchSize)) continue;
                if (near.Exists(o => o != p && Math.Max(Math.Abs(x - o.X), Math.Abs(z - o.Z)) < far)) continue;   // belongs to that one
                best = far; id = patch; bx = x; by = view.Height[i, k]; bz = z;
            }
            if (id == 0) return;
            p.Area = new[] { bx, bx, bz, bz, by, by };
            Grow(p, view, id);
            markers.Changed();
        }
    }

    public class SoilHud : HudElement
    {
        public override string ToggleKeyCombinationCode => null;
        public override bool Focusable => false;
        string last;

        public SoilHud(ICoreClientAPI capi) : base(capi) { }

        void Compose()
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
            if (SingleComposer == null) Compose();
            SingleComposer.GetDynamicText("text").SetNewText(text, false, true);
            TryOpen();
        }
    }
}
