namespace SoilFinder
{
    public static class PatchFinder
    {
        // soil and farm are [x, z] grids of columns. Returns a patch number per cell (0 = none).
        // Cells up to 2 apart belong to one patch. Soil near farmland is dropped.
        public static int[,] Find(bool[,] soil, bool[,] farm, int farmDistance, int minSize)
        {
            int n = soil.GetLength(0);
            bool[,] ok = new bool[n, n];
            for (int x = 0; x < n; x++)
            for (int z = 0; z < n; z++)
                ok[x, z] = soil[x, z];

            if (farmDistance > 0)
                for (int x = 0; x < n; x++)
                for (int z = 0; z < n; z++)
                {
                    if (!farm[x, z]) continue;
                    for (int i = x - farmDistance; i <= x + farmDistance; i++)
                    for (int k = z - farmDistance; k <= z + farmDistance; k++)
                        if (i >= 0 && k >= 0 && i < n && k < n) ok[i, k] = false;
                }

            int[,] patch = new int[n, n];
            int[] queue = new int[n * n];
            int next = 0;
            for (int x = 0; x < n; x++)
            for (int z = 0; z < n; z++)
            {
                if (!ok[x, z]) continue;
                ok[x, z] = false;
                int head = 0, tail = 0;
                queue[tail++] = x * n + z;
                while (head < tail)
                {
                    int cx = queue[head] / n, cz = queue[head] % n;
                    head++;
                    for (int i = cx - 2; i <= cx + 2; i++)
                    for (int k = cz - 2; k <= cz + 2; k++)
                    {
                        if (i < 0 || k < 0 || i >= n || k >= n || !ok[i, k]) continue;
                        ok[i, k] = false;
                        queue[tail++] = i * n + k;
                    }
                }
                if (tail < minSize) continue;
                next++;
                for (int q = 0; q < tail; q++) patch[queue[q] / n, queue[q] % n] = next;
            }
            return patch;
        }

        // North is -Z and east is +X
        public static string Direction(int dx, int dz)
        {
            if (dx == 0 && dz == 0) return "here";
            string[] names = { "E", "SE", "S", "SW", "W", "NW", "N", "NE" };
            int i = (int)System.Math.Round(System.Math.Atan2(dz, dx) / (System.Math.PI / 4));
            return names[(i + 8) % 8];
        }
    }
}
