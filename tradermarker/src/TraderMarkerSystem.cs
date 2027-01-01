using System;
using System.Collections.Generic;
using ChissiMarkers;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;

namespace TraderMarker
{
    public class TraderConfig
    {
        public bool Markers = true;
        public bool RemoveOldMarkers = true;
        public string Color = "#FF8000";
        public string Icon = "home";
    }

    public class TraderMarkerSystem : ModSystem
    {
        const string ConfigFile = "tradermarker.json";
        const int SameTrader = 32;          // blocks
        const int CheckDistance = 24;       // close enough that the trader must be visible to the game

        ICoreClientAPI capi;
        TraderConfig config = new TraderConfig();
        MarkerBook markers;
        string icon = "home", color = "#FF8000";

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            try
            {
                config = api.LoadModConfig<TraderConfig>(ConfigFile) ?? new TraderConfig();
                SaveConfig();
            }
            catch (Exception e)
            {
                config = new TraderConfig();
                api.Logger.Warning("[tradermarker] could not read " + ConfigFile + ", using defaults: " + e.Message);
            }
            api.Event.LevelFinalize += () =>
            {
                icon = MapIcons.Find(api, config.Icon);
                color = MapIcons.Color(config.Color, "#FF8000");
                markers = new MarkerBook(api, "tradermarker");
                new MarkerSettings(api, "tradermarker", "Traders").Standard(markers, "traders", "traders", "the trader is gone",
                    () => config.Markers, on => { config.Markers = on; SaveConfig(); },
                    () => config.RemoveOldMarkers, on => { config.RemoveOldMarkers = on; SaveConfig(); });
                api.Event.RegisterGameTickListener(Scan, 3000);
            };
        }

        void SaveConfig() => capi.StoreModConfig(config, ConfigFile);

        // "trader-male-artisan-cold" or "humanoid-trader-artisan" -> "Artisan"; null if not a trader
        public static string TraderName(string path)
        {
            if (!path.StartsWith("trader-") && !path.StartsWith("humanoid-trader-")) return null;
            string[] parts = path.Split('-');
            int i = parts[0] == "humanoid" ? 2 : 1;
            while (i < parts.Length && (parts[i] == "male" || parts[i] == "female")) i++;
            if (i >= parts.Length) return null;
            string t = parts[i];
            if (t == "buildmaterials") return "Building materials";
            if (t == "survivalgoods") return "Survival goods";
            if (t == "treasurehunter") return "Treasure hunter";
            return t.Length == 0 ? null : char.ToUpperInvariant(t[0]) + t.Substring(1);
        }

        void Scan(float dt)
        {
            var player = capi.World.Player;
            if (player?.Entity == null || player.Entity.Pos.Dimension != 0) return;

            Entity[] found = capi.World.GetEntitiesAround(player.Entity.Pos.XYZ, 200, 100,
                e => e.Code != null && e.Alive && TraderName(e.Code.Path) != null);

            if (config.RemoveOldMarkers) CheckOldMarkers(found);
            if (!config.Markers) return;

            foreach (Entity e in found)
            {
                string name = TraderName(e.Code.Path);
                Vec3d p = e.Pos.XYZ;
                int x = (int)Math.Floor(p.X), y = (int)Math.Floor(p.Y), z = (int)Math.Floor(p.Z);
                if (markers.Has(name, x, z, SameTrader)) continue;
                markers.Add(name, x, y, z, icon, color);
                return;   // one per pass, so chat isn't flooded
            }
        }

        void CheckOldMarkers(Entity[] found)
        {
            double playerY = capi.World.Player.Entity.Pos.Y;
            foreach (Placed p in markers.Near(CheckDistance))
            {
                int y = markers.HeightOf(p);
                if (y < 0 || Math.Abs(playerY - y) > CheckDistance) continue;
                if (!MarkerBook.Loaded(capi, p.X - SameTrader, p.X + SameTrader, y - 8, y + 8, p.Z - SameTrader, p.Z + SameTrader)) continue;
                bool there = Array.Exists(found, e => TraderName(e.Code.Path) == p.Name
                    && Math.Abs(e.Pos.X - p.X) <= SameTrader + 1 && Math.Abs(e.Pos.Z - p.Z) <= SameTrader + 1);
                markers.Report(p, there, 10);       // half a minute next to where the trader was
            }
        }
    }
}
