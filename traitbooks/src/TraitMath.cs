using System.Collections.Generic;
using System.Linq;

namespace TraitBooks
{
    /// <summary>Pure rules, no game types.</summary>
    public static class TraitMath
    {
        /// <summary>Class traits minus the cured ones, plus everything gained outside the class.</summary>
        public static List<string> Effective(IEnumerable<string> classTraits, IEnumerable<string> extra, ICollection<string> removed)
        {
            var result = new List<string>();
            foreach (var t in classTraits.Where(t => !removed.Contains(t)).Concat(extra))
                if (!result.Contains(t)) result.Add(t);
            return result;
        }

        public static bool WorthSelling(int statCount, bool classRecipes, bool always) => statCount > 0 || classRecipes || always;

        /// <summary>Adds up the same stat across traits. The base game keeps only the last one.</summary>
        public static Dictionary<string, float> SumStats(IEnumerable<IEnumerable<KeyValuePair<string, double>>> traits, ICollection<string> multiplied)
        {
            var sum = new Dictionary<string, float>();
            foreach (var trait in traits)
                foreach (var kv in trait)
                {
                    if (!sum.TryGetValue(kv.Key, out float cur)) sum[kv.Key] = (float)kv.Value;
                    else sum[kv.Key] = multiplied.Contains(kv.Key) ? cur * (float)kv.Value : cur + (float)kv.Value;
                }
            return sum;
        }
    }
}
