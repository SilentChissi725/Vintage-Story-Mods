using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;

namespace TraderMarker
{
    public class TraderMarkerSystem : ModSystem
    {
        ICoreClientAPI capi;
        Waypoints waypoints;

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            api.Event.LevelFinalize += () =>
            {
                waypoints = new Waypoints(api, "tradermarker");
                api.Event.RegisterGameTickListener(Scan, 3000);
            };
        }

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
            if (player?.Entity == null) return;

            Entity[] found = capi.World.GetEntitiesAround(player.Entity.Pos.XYZ, 200, 100,
                e => e.Code != null && e.Alive && TraderName(e.Code.Path) != null);

            foreach (Entity e in found)
            {
                string name = TraderName(e.Code.Path);
                Vec3d p = e.Pos.XYZ;
                int x = (int)System.Math.Floor(p.X), y = (int)System.Math.Floor(p.Y), z = (int)System.Math.Floor(p.Z);
                if (waypoints.Has(name, x, z, 32)) continue;
                waypoints.Add(name, x, y, z, "home", "#FF8000");
                return;   // one per pass, so chat isn't flooded
            }
        }
    }
}
