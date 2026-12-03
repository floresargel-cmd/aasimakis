using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal static class LegacyProductionRules
    {
        internal static bool IsDouble(int code, int lengthMm)
        {
            return code == 2 || (code != 1 && lengthMm < 3352.8);
        }
        internal static int Product(int count, int multiplier)
        {
            try
            {
                return checked(count * multiplier);
            }
            catch (OverflowException) { throw new InvalidDataException("Profile quantity exceeds the supported whole-number range. Reduce multiplicity or demand."); }
        }
        internal static int Multiplier(int multiplicity, bool doubled)
        {
            return Product(Math.Max(1, multiplicity), doubled ? 2 : 1);
        }
        internal static int? BilletQuantity(double billets, double billetLength, double butt, double front, double rear, double runOut, double multiplicity, int length, double density)
        {
            if (!(billets > 0 && billetLength > 0))
            {
                return null;
            }

            double runWeight = runOut * 0.001 * multiplicity * density;
            double runs = runWeight > 0 ? Math.Truncate(billets * (billetLength - butt) * 0.0871 / runWeight) : 0;
            double pieces = length > 0 ? Math.Truncate(multiplicity * (runOut - front - rear) / length) : 0;
            double total = runs * pieces;
            if (double.IsNaN(total) || double.IsInfinity(total) || total < 0 || total > int.MaxValue)
            {
                throw new InvalidDataException("Billet-derived production quantity is outside the supported range.");
            }

            return (int)total;
        }

    }
}
