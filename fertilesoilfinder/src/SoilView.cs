using System;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace SoilFinder
{
    // The high fertility soil in a square around a point
    public class SoilView
    {
        public const byte Soil = 1, Farm = 2;

        public readonly int N, X0, Z0, Top, Bottom;
        public readonly int[,] Height;      // of the exposed soil in each column
        public readonly int[,] Patch;       // patch number in each column, 0 = nothing to show
        public readonly int[] Size;         // by patch number
        readonly int[,] highest;            // highest soil block in each column, exposed or not, -1 = none

        public SoilView(IBlockAccessor acc, byte[] kind, OwnSoil own, bool skipPlaced,
            int cx, int cz, int radius, int farmDistance, int top, int bottom, int minSize)
        {
            int half = radius + farmDistance;       // wider, to see farmland just outside the radius
            N = half * 2 + 1;
            X0 = cx - half;
            Z0 = cz - half;
            Top = Math.Min(top, acc.MapSizeY - 2);
            Bottom = Math.Max(bottom, 1);
            Height = new int[N, N];
            highest = new int[N, N];
            bool[,] soil = new bool[N, N];
            bool[,] farm = new bool[N, N];
            BlockPos above = new BlockPos(0);

            for (int i = 0; i < N; i++)
            for (int k = 0; k < N; k++)
            {
                int x = X0 + i, z = Z0 + k;
                highest[i, k] = -1;
                bool inside = Math.Abs(i - half) <= radius && Math.Abs(k - half) <= radius;
                bool ignored = own.InZone(x, z);
                for (int y = Top; y >= Bottom; y--)
                {
                    int id = acc.GetBlockId(x, y, z);
                    if (id <= 0 || id >= kind.Length || kind[id] == 0) continue;
                    if (kind[id] == Farm) { farm[i, k] = true; continue; }
                    if (highest[i, k] < 0) highest[i, k] = y;
                    if (!inside || ignored || soil[i, k]) break;
                    if (skipPlaced && own.IsPlaced(x, y, z)) continue;

                    // exposed: nothing solid and no water on top (grass and flowers are fine)
                    above.Set(x, y + 1, z);
                    Block over = acc.GetBlock(above, BlockLayersAccess.Solid);
                    if (over.Id != 0 && over.CollisionBoxes != null && over.CollisionBoxes.Length > 0 && Buries(over)) continue;
                    if (acc.GetBlock(above, BlockLayersAccess.Fluid).Id != 0) continue;
                    soil[i, k] = true;
                    Height[i, k] = y;
                    break;
                }
            }

            Patch = PatchFinder.Find(soil, farm, farmDistance, Math.Max(1, minSize));
            Size = new int[N * N + 1];
            foreach (int id in Patch) if (id != 0) Size[id]++;
        }

        // Leaves, snow and tree trunks on top still count as wild ground worth showing
        static bool Buries(Block top)
        {
            if (top.BlockMaterial == EnumBlockMaterial.Leaves || top.BlockMaterial == EnumBlockMaterial.Snow) return false;
            return !top.Code.Path.StartsWith("log-grown");
        }

        // Was this block high fertility soil when this view was made? null = can't tell
        public bool? WasSoil(int x, int y, int z)
        {
            int i = x - X0, k = z - Z0;
            if (i < 0 || k < 0 || i >= N || k >= N || y > Top || y < Bottom) return null;
            if (y > highest[i, k]) return false;
            return y == highest[i, k] ? true : (bool?)null;
        }
    }
}
