using System.Globalization;

namespace ApexStackPlan.Wpf
{
    internal static class PlanningSettingNumbers
    {
        internal static bool TryParse(string value, out double result)
        {
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result)
                && !double.IsNaN(result) && !double.IsInfinity(result);
        }
    }
}
