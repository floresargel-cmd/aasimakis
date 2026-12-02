using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal sealed class ProfileDatabaseEdit
    {
        public int Die;
        public Dictionary<string, object> Original;
        public Dictionary<string, object> Desired;
        public ProductionOrder AutomaticSource;
    }

    internal sealed class OrderDatabaseEdit
    {
        public ProductionOrder Original;
        public Dictionary<string, object> Desired;
    }

    internal sealed class DatabaseEditBatch
    {
        internal DatabaseEditBatch Copy()
        {
            var copy = new DatabaseEditBatch();
            foreach (var profile in Profiles)
            {
                copy.Profiles.Add(new ProfileDatabaseEdit
                {
                    Die = profile.Die,
                    Original = profile.Original == null ? null : new Dictionary<string, object>(profile.Original),
                    Desired = new Dictionary<string, object>(profile.Desired),
                    AutomaticSource = profile.AutomaticSource?.Copy()
                });
            }
            foreach (var order in Orders)
            {
                copy.Orders.Add(new OrderDatabaseEdit
                {
                    Original = order.Original.Copy(),
                    Desired = new Dictionary<string, object>(order.Desired)
                });
            }
            return copy;
        }
        public readonly List<ProfileDatabaseEdit> Profiles = new List<ProfileDatabaseEdit>();
        public readonly List<OrderDatabaseEdit> Orders = new List<OrderDatabaseEdit>();
        public bool Any
        {
            get
            {
                return Profiles.Count > 0 || Orders.Count > 0;
            }
        }

        internal static Dictionary<string, object> Values(ProfilePreviewSettings profile)
        {
            var values = new Dictionary<string, object> { { "angle", profile.Angle }, { "interProfileSpace", (int)profile.Spacing },
                { "multiplicity", profile.Multiplicity }, { "inComb", profile.InComb ? 1 : 0 } };
            for (int i = 0; i < 8; i++)
            {
                values["sp" + (i + 1)] = profile.Spacers[i] ? 1 : 0;
            }

            return values;
        }
        internal static bool Equal(object a, object b)
        {
            return Convert.ToDouble(a, CultureInfo.InvariantCulture) == Convert.ToDouble(b, CultureInfo.InvariantCulture);
        }

        public static DatabaseEditBatch Create(PreviewEdits edits, int press)
        {
            if (press != 1 && press != 2)
            {
                throw new InvalidDataException("Select Press 1 or Press 2 before saving.");
            }

            var result = new DatabaseEditBatch();
            foreach (var pair in edits.Profiles.OrderBy(value => value.Key))
            {
                if (pair.Key <= 0)
                {
                    throw new InvalidDataException("A valid die number is required.");
                }

                var profile = pair.Value.Copy();
                profile.Validate();
                ProfilePreviewSettings original;
                if (!edits.OriginalProfiles.TryGetValue(pair.Key, out original))
                {
                    throw new InvalidDataException("Reopen this profile's editor before saving; the original values are unavailable.");
                }

                ProductionOrder source = null;
                if (profile.AutomaticSpacers)
                {
                    if (!edits.ProfileOrders.TryGetValue(pair.Key, out source) || source.LengthMm <= 0 || source.Press != press || source.Id <= 0)
                    {
                        throw new InvalidDataException("Refresh this order before saving automatic spacer positions.");
                    }

                    profile.Spacers = LegacySpacerSelection.Calculate(source.LengthMm, source.DoubleLength);
                }
                else if (!profile.Spacers.Any(value => value))
                {
                    throw new InvalidDataException("The old app recalculates an empty spacer selection. Select spacer positions or use automatic mode before saving.");
                }

                var desired = Values(profile);
                var before = original == null ? null : Values(original);
                if (before == null || desired.Any(value => !Equal(before[value.Key], value.Value)))
                {
                    result.Profiles.Add(new ProfileDatabaseEdit { Die = pair.Key, Original = before, Desired = desired, AutomaticSource = source });
                }
            }
            foreach (var pair in edits.Orders.OrderBy(value => value.Key, StringComparer.Ordinal))
            {
                ProductionOrder original;
                if (!edits.OriginalOrders.TryGetValue(pair.Key, out original) || original.Id <= 0 || original.Die <= 0 || original.Press != press)
                {
                    throw new InvalidDataException("Refresh this production order before saving its placement flags.");
                }

                var desired = new Dictionary<string, object>();
                if (original.OnNextLayer != pair.Value.NextLayer)
                {
                    desired["onNextLayer"] = pair.Value.NextLayer ? 1 : 0;
                }

                if (original.OnNextBasket != pair.Value.NextBasket)
                {
                    desired["onNextBasket"] = pair.Value.NextBasket ? 1 : 0;
                }

                if (desired.Count > 0)
                {
                    result.Orders.Add(new OrderDatabaseEdit { Original = original.Copy(), Desired = desired });
                }
            }
            return result;
        }
    }
}
