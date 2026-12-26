using System;
using System.Reflection;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

// NOTE: like Resin Marker, this avoids naming List<>/HashSet<>/Dictionary<>, because
// the in-game source compiler can fail with CS0012 on them.

namespace BushTraitMarker
{
    public class Tier
    {
        public string Name = "";
        public string Color = "#FF0000";
        public int Opacity = 150;                    // 0 to 255, higher is more solid
        public string[] MustHave = new string[0];
        public string[] MustNotHave = new string[0];
        public int MinGood = 0;                      // at least this many good traits
        public int MinBad = 0;                       // at least this many bad traits
        public int MaxBad = 4;                       // 0 means no bad traits allowed
    }

    public class BushConfig
    {
        // Checked from top to bottom; a bush gets the color of the first tier it matches
        public Tier[] Tiers = {
            new Tier { Name = "All 4 good", Color = "#D020FF", Opacity = 230,
                       MustHave = new[] { "heavybearer", "strongrooted" }, MinGood = 4, MaxBad = 0 },
            new Tier { Name = "Yield and roots + 1", Color = "#30C030", Opacity = 170,
                       MustHave = new[] { "heavybearer", "strongrooted" }, MinGood = 3, MaxBad = 0 },
            new Tier { Name = "Yield and roots", Color = "#0A7A20", Opacity = 130,
                       MustHave = new[] { "heavybearer", "strongrooted" }, MinGood = 2, MaxBad = 0 },
            new Tier { Name = "High yield + 2", Color = "#FFE000", Opacity = 210,
                       MustHave = new[] { "heavybearer" }, MinGood = 3, MaxBad = 0 },
            new Tier { Name = "High yield + 1", Color = "#FF9000", Opacity = 160,
                       MustHave = new[] { "heavybearer" }, MinGood = 2, MaxBad = 0 },
            new Tier { Name = "High yield", Color = "#C85000", Opacity = 110,
                       MustHave = new[] { "heavybearer" }, MinGood = 1, MaxBad = 0 },
            new Tier { Name = "Strong roots + 2", Color = "#70E8FF", Opacity = 210,
                       MustHave = new[] { "strongrooted" }, MinGood = 3, MaxBad = 0 },
            new Tier { Name = "Strong roots + 1", Color = "#0090FF", Opacity = 160,
                       MustHave = new[] { "strongrooted" }, MinGood = 2, MaxBad = 0 },
            new Tier { Name = "Strong roots", Color = "#0038C8", Opacity = 110,
                       MustHave = new[] { "strongrooted" }, MinGood = 1, MaxBad = 0 },
            new Tier { Name = "All 4 bad", Color = "#FF0000", Opacity = 170, MinBad = 4 }
        };
        // bushes with all of these (and a color mark) also get a map waypoint
        public bool Waypoints = true;
        public string[] WaypointTraits = { "heavybearer", "strongrooted" };
        // Bushes grown from cuttings, and the cuttings themselves. Off: only wild bushes are marked
        public bool HighlightPlanted = false;
        public bool WaypointsForPlanted = false;
        public int Radius = 32;                      // blocks, horizontal
        public string AvailableTraits = "Good: heavybearer, thickskinnedfruit, strongrooted, strongclusteredberries. "
            + "Bad: shybearer, thinskinnedfruit, weakrooted, weakclusteredberries.";
    }

    public static class TraitFilter
    {
        static readonly string[] Good = { "heavybearer", "thickskinnedfruit", "strongrooted", "strongclusteredberries" };
        static readonly string[] Bad = { "shybearer", "thinskinnedfruit", "weakrooted", "weakclusteredberries" };

        // Accepts "Heavy bearer", "heavy-bearer", and the in-game dense/sparse wording
        public static string Clean(string t)
        {
            if (t == null) return "";
            t = t.ToLowerInvariant().Replace(" ", "").Replace("-", "").Replace("_", "");
            if (t.StartsWith("dense")) return "strongclusteredberries";
            if (t.StartsWith("sparse")) return "weakclusteredberries";
            return t;
        }

        public static bool IsKnown(string t) =>
            Array.IndexOf(Good, Clean(t)) >= 0 || Array.IndexOf(Bad, Clean(t)) >= 0;

        // Index of the first matching tier, or -1 for no mark
        public static int FindTier(string[] bush, Tier[] tiers)
        {
            for (int i = 0; i < tiers.Length; i++)
                if (tiers[i] != null && Matches(bush, tiers[i])) return i;
            return -1;
        }

        static bool Matches(string[] bush, Tier tier)
        {
            foreach (string t in tier.MustHave ?? new string[0])
                if (!Has(bush, t)) return false;
            foreach (string t in tier.MustNotHave ?? new string[0])
                if (Has(bush, t)) return false;

            int good = 0, bad = 0;
            foreach (string t in Good) if (Has(bush, t)) good++;
            foreach (string t in Bad) if (Has(bush, t)) bad++;
            return good >= tier.MinGood && bad >= tier.MinBad && bad <= tier.MaxBad;
        }

        public static bool HasAll(string[] bush, string[] traits)
        {
            if (traits == null || traits.Length == 0) return false;
            foreach (string t in traits) if (!Has(bush, t)) return false;
            return true;
        }

        static bool Has(string[] bush, string trait)
        {
            string want = Clean(trait);
            foreach (string b in bush) if (Clean(b) == want) return true;
            return false;
        }
    }

    public class BushTraitMarkerSystem : ModSystem
    {
        const string ConfigFile = "bushtraitmarker-colors.json";
        const int DownY = 16;
        const int UpY = 24;
        const int HighlightSlot = 4218;

        ICoreClientAPI capi;
        BushConfig config = new BushConfig();
        Waypoints waypoints;
        string configStamp;
        bool configError;
        bool[] isBush;              // indexed by block id
        bool[] isPlanted;           // indexed by block id
        bool configSaved;
        MethodInfo highlightMethod;
        Type posListType, intListType;

        public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Client;

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            capi.Event.LevelFinalize += OnLevelFinalize;
        }

        void OnLevelFinalize()
        {
            int count = capi.World.Blocks.Count;
            isBush = new bool[count + 1];
            isPlanted = new bool[count + 1];
            int found = 0;
            for (int i = 0; i < count; i++)
            {
                Block b = capi.World.Blocks[i];
                if (b == null || b.Code == null || b.BlockId >= isBush.Length) continue;
                if (IsFruitingBush(b)) { isBush[b.BlockId] = true; isPlanted[b.BlockId] = IsPlanted(b); found++; }
            }

            foreach (MethodInfo m in typeof(IWorldAccessor).GetMethods())
            {
                if (m.Name != "HighlightBlocks") continue;
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length >= 6 && ps[3].ParameterType.IsGenericType
                    && ps[3].ParameterType.GetGenericArguments()[0] == typeof(int))
                {
                    highlightMethod = m;
                    posListType = ps[2].ParameterType;
                    intListType = ps[3].ParameterType;
                    break;
                }
            }

            if (highlightMethod == null || found == 0)
            {
                capi.Logger.Warning("[bushtraitmarker] could not set up (highlight method found: "
                    + (highlightMethod != null) + ", bush block types: " + found + ")");
                return;
            }
            capi.Logger.Notification("[bushtraitmarker] tracking " + found + " bush block types");

            waypoints = new Waypoints(capi, "bushtraitmarker");
            ReloadConfig(0);
            capi.Event.RegisterGameTickListener(ReloadConfig, 3000);
            capi.Event.RegisterGameTickListener(Scan, 1000);
        }

        static bool IsFruitingBush(Block b)
        {
            if (b.BlockBehaviors != null)
                foreach (BlockBehavior bh in b.BlockBehaviors)
                    if (bh.GetType().Name.StartsWith("BlockBehaviorFruitingBush")) return true;
            if (b.BlockEntityBehaviors != null)
                foreach (BlockEntityBehaviorType t in b.BlockEntityBehaviors)
                    if (t.Name != null && t.Name.Contains("FruitingBush")) return true;
            return false;
        }

        // The game uses separate blocks: "wild" for natural bushes, "grown" for ones that came from a cutting
        static bool IsPlanted(Block b)
        {
            if (Array.IndexOf(b.Code.Path.Split('-'), "grown") >= 0) return true;
            if (b.BlockBehaviors != null)
                foreach (BlockBehavior bh in b.BlockBehaviors)
                    if (bh.GetType().Name == "BlockBehaviorFruitingBushCutting") return true;
            if (b.BlockEntityBehaviors != null)
                foreach (BlockEntityBehaviorType t in b.BlockEntityBehaviors)
                    if (t.Name != null && t.Name.Contains("FruitingBushCutting")) return true;
            return false;
        }

        // Re-reads the file every few seconds, so edits apply without restarting
        void ReloadConfig(float dt)
        {
            try
            {
                BushConfig loaded = capi.LoadModConfig<BushConfig>(ConfigFile);
                if (loaded == null) loaded = new BushConfig();
                if (loaded.Tiers == null) loaded.Tiers = new Tier[0];
                // once per session, so settings added by an update show up in the file
                if (!configSaved) { capi.StoreModConfig<BushConfig>(loaded, ConfigFile); configSaved = true; }
                config = loaded;
                configError = false;

                string names = "", stamp = "";
                foreach (Tier t in config.Tiers)
                {
                    if (t == null) continue;
                    names += (names.Length > 0 ? ", " : "") + t.Name;
                    stamp += t.Name + t.Color + t.Opacity + t.MinGood + t.MinBad + t.MaxBad
                        + string.Join(",", t.MustHave ?? new string[0]) + "/"
                        + string.Join(",", t.MustNotHave ?? new string[0]) + ";";
                }
                if (stamp == configStamp) return;
                configStamp = stamp;

                capi.ShowChatMessage("[Bush Marker] loaded tiers: " + names);
                foreach (Tier t in config.Tiers)
                {
                    if (t == null) continue;
                    Warn(t.MustHave);
                    Warn(t.MustNotHave);
                }
            }
            catch (Exception e)
            {
                if (!configError) capi.ShowChatMessage("[Bush Marker] " + ConfigFile + " has a typo, keeping previous settings: " + e.Message);
                configError = true;
            }
        }

        void Warn(string[] traits)
        {
            foreach (string t in traits ?? new string[0])
                if (!TraitFilter.IsKnown(t)) capi.ShowChatMessage("[Bush Marker] unknown trait: " + t);
        }

        string[] ReadTraits(BlockPos pos)
        {
            BlockEntity be = capi.World.BlockAccessor.GetBlockEntity(pos);
            if (be == null) return new string[0];
            // Reading the saved attributes works for both bushes and cuttings
            TreeAttribute tree = new TreeAttribute();
            be.ToTreeAttributes(tree);
            string s = tree.GetString("traits");
            if (string.IsNullOrEmpty(s)) return new string[0];
            return s.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
        }

        static int ColorOf(Tier tier)
        {
            int rgb = 0xFF0000;
            try
            {
                string hex = (tier.Color ?? "").TrimStart('#');
                if (hex.Length == 6) rgb = Convert.ToInt32(hex, 16);
            }
            catch (FormatException) { }
            // Highlight colors are packed red-first, so this must be ColorFromRgba (not ToRgba)
            return ColorUtil.ColorFromRgba((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255,
                GameMath.Clamp(tier.Opacity, 0, 255));
        }

        void Scan(float dt)
        {
            IPlayer player = capi.World.Player;
            if (player == null || player.Entity == null) return;

            IBlockAccessor acc = capi.World.BlockAccessor;
            BlockPos p = player.Entity.Pos.AsBlockPos;
            int radius = GameMath.Clamp(config.Radius, 4, 64);
            Tier[] tiers = config.Tiers;

            System.Collections.IList posList = (System.Collections.IList)Activator.CreateInstance(posListType);
            System.Collections.IList colList = (System.Collections.IList)Activator.CreateInstance(intListType);

            bool waypointSent = false;   // one per pass, so chat is not flooded

            for (int x = p.X - radius; x <= p.X + radius; x++)
            for (int z = p.Z - radius; z <= p.Z + radius; z++)
            for (int y = p.Y - DownY; y <= p.Y + UpY; y++)
            {
                int id = acc.GetBlockId(x, y, z);
                if (id <= 0 || id >= isBush.Length || !isBush[id]) continue;
                bool planted = isPlanted[id];
                if (planted && !config.HighlightPlanted && !config.WaypointsForPlanted) continue;

                BlockPos pos = new BlockPos(x, y, z);
                string[] traits = ReadTraits(pos);
                int tier = TraitFilter.FindTier(traits, tiers);
                if (tier < 0) continue;

                if (!planted || config.HighlightPlanted)
                {
                    posList.Add(pos);
                    colList.Add(ColorOf(tiers[tier]));
                }

                if (planted && !config.WaypointsForPlanted) continue;
                if (!config.Waypoints || waypointSent || !TraitFilter.HasAll(traits, config.WaypointTraits)) continue;
                string name = "Bush: " + tiers[tier].Name;
                if (waypoints.Has(name, x, z, 16)) continue;   // one marker per group of bushes
                string hex = (tiers[tier].Color ?? "").TrimStart('#');
                waypoints.Add(name, x, y, z, "star1", "#" + (hex.Length == 6 ? hex : "30C030"));
                waypointSent = true;
            }

            ParameterInfo[] ps = highlightMethod.GetParameters();
            object[] args = new object[ps.Length];
            args[0] = player;
            args[1] = HighlightSlot;
            args[2] = posList;
            args[3] = colList;
            args[4] = EnumHighlightBlocksMode.Absolute;
            args[5] = EnumHighlightShape.Arbitrary;
            for (int i = 6; i < ps.Length; i++) args[i] = ps[i].DefaultValue;
            highlightMethod.Invoke(capi.World, args);
        }
    }
}
