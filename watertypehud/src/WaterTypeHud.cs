using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace WaterTypeHud
{
    public class WaterTypeHudSystem : ModSystem
    {
        ICoreClientAPI capi;
        HudWaterInfo hud;

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            api.Event.LevelFinalize += () =>
            {
                hud = new HudWaterInfo(api);
                api.Event.RegisterGameTickListener(OnTick, 100);
            };
        }

        void OnTick(float dt)
        {
            var plr = capi.World.Player;
            if (plr?.Entity == null) return;

            Vec3d eye = plr.Entity.Pos.XYZ.Add(0, plr.Entity.LocalEyePos.Y, 0);
            Vec3f v = plr.Entity.Pos.GetViewVector();
            BlockPos pos = new BlockPos();
            Block found = null;

            for (double d = 0; d < 6; d += 0.1)
            {
                pos.Set((int)System.Math.Floor(eye.X + v.X * d),
                        (int)System.Math.Floor(eye.Y + v.Y * d),
                        (int)System.Math.Floor(eye.Z + v.Z * d));

                Block solid = capi.World.BlockAccessor.GetBlock(pos, BlockLayersAccess.Solid);
                if (solid.Id != 0 && solid.CollisionBoxes != null && solid.CollisionBoxes.Length > 0) break;

                Block fluid = capi.World.BlockAccessor.GetBlock(pos, BlockLayersAccess.Fluid);
                if (fluid.Id != 0 && fluid.IsLiquid()) { found = fluid; break; }
            }
            hud.Show(found);
        }
    }

    public class HudWaterInfo : HudElement
    {
        public override string ToggleKeyCombinationCode => null;
        public override bool Focusable => false;

        string lastCode;

        // red, green, blue, alpha (0 to 1)
        static readonly double[] RapidsColor = { 0.45, 0.8, 1.0, 1.0 };   // light blue
        static readonly double[] WaterColor  = { 1.0, 1.0, 1.0, 1.0 };    // white
        static readonly double[] SaltColor   = { 0.35, 1.0, 0.7, 1.0 };   // sea green
        static readonly double[] HotColor    = { 1.0, 0.35, 0.35, 1.0 };  // red
        static readonly double[] OtherColor  = { 1.0, 1.0, 1.0, 1.0 };    // white

        public HudWaterInfo(ICoreClientAPI capi) : base(capi)
        {
            ElementBounds dialog = ElementBounds.Fixed(EnumDialogArea.CenterTop, 0, 110, 300, 48);
            ElementBounds back = ElementBounds.Fixed(0, 0, 300, 48);
            ElementBounds title = ElementBounds.Fixed(0, 6, 300, 22);
            ElementBounds detail = ElementBounds.Fixed(0, 28, 300, 16);

            CairoFont titleFont = CairoFont.WhiteSmallText()
                .WithFontSize(16)
                .WithWeight(Cairo.FontWeight.Bold)
                .WithStroke(new double[] { 0, 0, 0, 1 }, 2)
                .WithOrientation(EnumTextOrientation.Center);
            CairoFont detailFont = CairoFont.WhiteSmallText().WithFontSize(12).WithOrientation(EnumTextOrientation.Center);

            SingleComposer = capi.Gui.CreateCompo("watertypehud", dialog)
                .AddShadedDialogBG(back, false)
                .AddDynamicText("", titleFont, title, "title")
                .AddDynamicText("", detailFont, detail, "detail")
                .Compose();
        }

        // Pass null to hide the panel
        public void Show(Block fluid)
        {
            string code = fluid?.Code.ToString();
            if (code == lastCode) return;
            lastCode = code;

            if (fluid == null) { TryClose(); return; }

            string path = fluid.Code.Path;
            string name;
            double[] color;
            // The game's block code for rapids is "rapidwater-..."
            if (path.StartsWith("rapidwater")) { name = "RAPIDS"; color = RapidsColor; }
            else if (path.StartsWith("boilingwater")) { name = "BOILING WATER"; color = HotColor; }
            else if (path.StartsWith("saltwater")) { name = "SALT WATER"; color = SaltColor; }
            else if (path.StartsWith("water-")) { name = "REGULAR WATER"; color = WaterColor; }
            else if (path.StartsWith("lava")) { name = "LAVA"; color = HotColor; }
            else { name = "LIQUID"; color = OtherColor; }

            // only a full "still" block (level 7) is a source
            bool source = path.EndsWith("-still-7");

            var title = SingleComposer.GetDynamicText("title");
            title.Font.Color = color;
            title.SetNewText(name + "  |  " + (source ? "SOURCE" : "FLOWING"), false, true);
            SingleComposer.GetDynamicText("detail").SetNewText(code, false, true);
            TryOpen();
        }
    }
}
