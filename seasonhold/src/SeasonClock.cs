using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SeasonHold
{
    /// <summary>
    /// Pure bookkeeping, no game types. The world calendar always runs forward. The season date is
    /// "calendar date minus OffsetDays". While held, each time the season date would reach the next day,
    /// OffsetDays grows by one, so the season date goes back to the start of the same day.
    /// </summary>
    public class SeasonClock
    {
        public int OffsetDays;
        public bool Held;
        public long HeldDay;
        public double HoldStartHours;
        /// <summary>Past holds in calendar hours, used so food in unloaded areas does not age for held time.</summary>
        public readonly List<(double From, double To)> Holds = new();

        public double SeasonDays(double totalDays) => totalDays - OffsetDays;

        public float SeasonRel(double totalDays, int daysPerYear) => Frac(SeasonDays(totalDays) / daysPerYear);

        public static float Frac(double v)
        {
            float f = (float)(v - Math.Floor(v));
            return f >= 1f ? 0f : f;
        }

        /// <summary>Distance between two points of the year, 0..0.5</summary>
        public static double Apart(double a, double b)
        {
            double d = Math.Abs(a - b) % 1;
            return Math.Min(d, 1 - d);
        }

        /// <summary>The base game's yearly warmth curve: 0 in mid January, 1 in mid July.</summary>
        public static double Warmth(double northRel)
        {
            double x = Apart(northRel, 0.5 / 12) * 2;
            return x * x * x * (x * (x * 6 - 15) + 10);
        }

        /// <summary>Degrees to add so a place shows its own hemisphere's season instead of the override's.</summary>
        public static double TemperatureCorrection(double latitude, double heldNorthRel, double usedOverride)
        {
            double wanted = latitude < 0 ? heldNorthRel + 0.5 : heldNorthRel;
            return Math.Abs(latitude) * 65 * (Warmth(wanted) - Warmth(usedOverride));
        }

        /// <returns>true if anything that must be saved or sent to clients changed</returns>
        public bool Update(double totalDays, double totalHours, bool shouldHold)
        {
            bool changed = false;

            if (shouldHold && !Held)
            {
                Held = true;
                HeldDay = (long)Math.Floor(SeasonDays(totalDays));
                HoldStartHours = totalHours;
                changed = true;
            }

            if (Held)
            {
                long day = (long)Math.Floor(SeasonDays(totalDays));
                if (day > HeldDay) { OffsetDays += (int)(day - HeldDay); changed = true; }
                else if (day < HeldDay) { HeldDay = day; changed = true; } // an admin turned time back
            }

            if (!shouldHold && Held)
            {
                Held = false;
                if (totalHours > HoldStartHours) Holds.Add((HoldStartHours, totalHours));
                changed = true;
            }

            return changed;
        }

        /// <summary>How many of the hours between the two times were spent held.</summary>
        public double HeldHoursBetween(double from, double to)
        {
            double sum = 0;
            foreach (var h in Holds) sum += Math.Max(0, Math.Min(to, h.To) - Math.Max(from, h.From));
            if (Held) sum += Math.Max(0, to - Math.Max(from, HoldStartHours));
            return sum;
        }

        public string Serialize()
        {
            var c = CultureInfo.InvariantCulture;
            string holds = string.Join(",", Holds.Select(h => h.From.ToString("R", c) + ":" + h.To.ToString("R", c)));
            return string.Join(";", "1", OffsetDays.ToString(c), Held ? "1" : "0", HeldDay.ToString(c), HoldStartHours.ToString("R", c), holds);
        }

        public static SeasonClock Deserialize(string s)
        {
            var clock = new SeasonClock();
            if (string.IsNullOrEmpty(s)) return clock;
            var c = CultureInfo.InvariantCulture;
            var p = s.Split(';');
            clock.OffsetDays = int.Parse(p[1], c);
            clock.Held = p[2] == "1";
            clock.HeldDay = long.Parse(p[3], c);
            clock.HoldStartHours = double.Parse(p[4], c);
            foreach (var part in p[5].Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var ab = part.Split(':');
                clock.Holds.Add((double.Parse(ab[0], c), double.Parse(ab[1], c)));
            }
            return clock;
        }
    }
}
