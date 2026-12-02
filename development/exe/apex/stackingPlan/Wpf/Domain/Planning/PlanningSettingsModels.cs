using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal sealed class PlanningSettingsValues
    {
        internal int MinimumSupport, ProfileLimit;
        internal double ArcAngle;
        internal void Validate()
        {
            if (MinimumSupport < 66 || MinimumSupport > 90)
            {
                throw new InvalidDataException("Minimum stable width must be a whole percentage from 66 to 90.");
            }

            if (double.IsNaN(ArcAngle) || double.IsInfinity(ArcAngle) || ArcAngle < 10 || ArcAngle > 45 || Math.Abs(ArcAngle - Math.Round(ArcAngle, 2)) > 1e-9)
            {
                throw new InvalidDataException("Arc angle must be from 10 to 45 degrees, with at most two decimal places.");
            }

            if (ProfileLimit < 0)
            {
                throw new InvalidDataException("Profile limit must be a whole number from 0 to 2147483647. Zero loads all profiles.");
            }
        }
    }

    internal sealed class PlanningSettingRow
    {
        internal bool Exists;
        internal string Raw;
        internal PlanningSettingRow Copy()
        {
            return (PlanningSettingRow)MemberwiseClone();
        }
    }

    internal sealed class PlanningSettingsSnapshot
    {
        internal string Source;
        internal int UserId;
        internal bool HasLimitColumn;
        internal int FallbackLimit = 20;
        internal double FallbackArc = 20;
        internal PlanningSettingRow Support = new PlanningSettingRow(), Arc = new PlanningSettingRow(), Limit = new PlanningSettingRow();
        internal PlanningSettingsValues Values(int fallbackLimit, double fallbackArc)
        {
            double support, arc;
            int limit;
            return new PlanningSettingsValues
            {
                MinimumSupport = PlanningSettingNumbers.TryParse(Support.Raw, out support) && support >= 66 && support <= 90 && support == Math.Truncate(support) ? (int)support : 66,
                ArcAngle = PlanningSettingNumbers.TryParse(Arc.Raw, out arc) && arc >= 10 && arc <= 45 ? Math.Round(arc, 2) : Math.Min(45, Math.Max(10, fallbackArc)),
                ProfileLimit = int.TryParse(Limit.Raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out limit) && limit >= 0 ? (limit == int.MaxValue ? 0 : limit) : (fallbackLimit == int.MaxValue ? 0 : fallbackLimit)
            };
        }
    }

    internal sealed class EffectivePlanningSettings
    {
        internal double MinimumSupport, ArcAngle;
        internal int ProfileLimit;
        internal string Notice;
        internal int SqlLimit
        {
            get
            {
                return ProfileLimit == 0 ? int.MaxValue : ProfileLimit;
            }
        }
    }
}
