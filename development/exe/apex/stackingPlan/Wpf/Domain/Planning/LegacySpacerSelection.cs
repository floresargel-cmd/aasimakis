using System;
using System.Linq;

namespace ApexStackPlan.Wpf
{
    public static class LegacySpacerSelection
    {
        // pp.cpp calculateSpacers: lengths are cut lengths, before doubling.
        public static bool[] Calculate(int lengthMm, bool doubleLength)
        {
            if (lengthMm <= 0)
            {
                return new bool[8];
            }

            int[] slots = doubleLength
                ? (lengthMm < 3000 ? new[] { 2, 3, 6, 7 } : new[] { 1, 2, 4, 5, 8 })
                : lengthMm < 4110 ? new[] { 3, 4, 6 }
                : lengthMm < 5750 ? new[] { 2, 4, 5, 7 } : new[] { 1, 3, 6, 8 };
            var result = new bool[8];
            foreach (int slot in slots)
            {
                result[slot - 1] = true;
            }

            return result;
        }

        public static ProfileDrawing ForOrder(ProfileDrawing source, int lengthMm, bool doubleLength)
        {
            if (source == null)
            {
                return null;
            }

            bool saved = source.ExplicitSpacers || source.Spacers.Any(value => value);
            return new ProfileDrawing
            {
                Outline = source.Outline,
                Preview = source.Preview,
                Status = source.Status,
                ContactGeometry = source.ContactGeometry,
                SelfOverlap = source.SelfOverlap,
                CalculationSafetyLimit = source.CalculationSafetyLimit,
                Spacing = source.Spacing,
                Multiplicity = source.Multiplicity,
                InComb = source.InComb,
                Spacers = saved ? (bool[])source.Spacers.Clone() : Calculate(lengthMm, doubleLength),
                ExplicitSpacers = source.ExplicitSpacers
            };
        }

        public static string Summary(ProfileDrawing source, int lengthMm, bool doubleLength)
        {
            if (source == null)
            {
                return "Spacer selection unavailable";
            }

            bool saved = source.ExplicitSpacers || source.Spacers.Any(value => value);
            if (!saved && lengthMm <= 0)
            {
                return "Spacer selection needs profile length";
            }

            var selected = ForOrder(source, lengthMm, doubleLength).Spacers;
            return (source.ExplicitSpacers ? "Preview spacers · " : saved ? "Saved spacers · " : "Auto spacers · ")
                + (selected.Any(value => value) ? string.Join(", ", Enumerable.Range(1, 8).Where(slot => selected[slot - 1])) : "None");
        }
    }
}
