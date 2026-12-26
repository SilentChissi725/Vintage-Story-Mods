using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TraitBooks
{
    /// <summary>One line in a player's personal offer at one trader.</summary>
    public class OfferLine
    {
        /// <summary>The removal manual. Not a trait code.</summary>
        public const string Cure = "*cure";

        public string Code;
        public int Price;
        public int Stock = 1;

        public override string ToString() => string.Join(";", Price.ToString(CultureInfo.InvariantCulture), Stock.ToString(CultureInfo.InvariantCulture), Code);

        public static OfferLine Parse(string s)
        {
            var p = s.Split(';', 3);
            return new OfferLine { Price = int.Parse(p[0], CultureInfo.InvariantCulture), Stock = int.Parse(p[1], CultureInfo.InvariantCulture), Code = p[2] };
        }
    }

    /// <summary>Pure rules, no game types.</summary>
    public static class Offers
    {
        /// <summary>
        /// Made once per player and restock, then left alone: only what could help the player goes in,
        /// and bought books stay listed as sold out until the next restock.
        /// </summary>
        public static List<OfferLine> Create(IEnumerable<string> sellable, ICollection<string> known, bool negativesLeft, int books, Func<int> price, Random rand)
        {
            var lines = sellable.Where(c => !known.Contains(c)).OrderBy(_ => rand.Next()).Take(books)
                .Select(c => new OfferLine { Code = c, Price = price() }).ToList();
            if (negativesLeft) lines.Add(new OfferLine { Code = OfferLine.Cure, Price = price() });
            return lines;
        }
    }
}
