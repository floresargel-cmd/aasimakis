using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ApexStackPlan.Wpf
{
    internal sealed class ProfilePreviewSettings
    {
        public double Angle;
        public double Spacing;
        public int Multiplicity = 1;
        public bool InComb;
        public bool AutomaticSpacers;
        public bool[] Spacers = new bool[8];
        public ProfilePreviewSettings Copy()
        {
            var copy = (ProfilePreviewSettings)MemberwiseClone();
            copy.Spacers = (bool[])Spacers.Clone();
            return copy;
        }
        public void Validate()
        {
            if (double.IsNaN(Angle) || double.IsInfinity(Angle) || Angle < -180 || Angle > 180)
            {
                throw new InvalidDataException("Rotation must be between -180 and 180 degrees.");
            }

            if (double.IsNaN(Spacing) || double.IsInfinity(Spacing) || Spacing < 0 || Spacing > int.MaxValue || Spacing != Math.Truncate(Spacing))
            {
                throw new InvalidDataException("Spacing must be a whole number of millimetres between 0 and 2,147,483,647.");
            }

            if (Multiplicity < 1)
            {
                throw new InvalidDataException("Profile multiplicity must be a positive whole number.");
            }

            if (Spacers == null || Spacers.Length != 8)
            {
                throw new InvalidDataException("Select the eight spacer positions.");
            }
        }
    }

    internal sealed class OrderPreviewSettings
    {
        public bool NextLayer;
        public bool NextBasket;
    }

    internal sealed class PreviewEdits
    {
        public Dictionary<int, ProfilePreviewSettings> Profiles = new Dictionary<int, ProfilePreviewSettings>();
        public Dictionary<string, OrderPreviewSettings> Orders = new Dictionary<string, OrderPreviewSettings>();
        public Dictionary<int, ProfilePreviewSettings> OriginalProfiles = new Dictionary<int, ProfilePreviewSettings>();
        public Dictionary<string, ProductionOrder> OriginalOrders = new Dictionary<string, ProductionOrder>();
        public Dictionary<int, ProductionOrder> ProfileOrders = new Dictionary<int, ProductionOrder>();
        public bool Any
        {
            get
            {
                return Profiles.Count > 0 || Orders.Count > 0;
            }
        }
        public static string Key(ProductionOrder order)
        {
            return order.Id + ":" + order.So + ":" + order.Die;
        }
        public PreviewEdits With(ProductionOrder order, ProfilePreviewSettings profile, OrderPreviewSettings flags, ProductionPreviewContext context = null)
        {
            profile.Validate();
            var copy = new PreviewEdits();
            foreach (var pair in Profiles)
            {
                copy.Profiles[pair.Key] = pair.Value.Copy();
            }

            foreach (var pair in Orders)
            {
                copy.Orders[pair.Key] = new OrderPreviewSettings { NextLayer = pair.Value.NextLayer, NextBasket = pair.Value.NextBasket };
            }

            foreach (var pair in OriginalProfiles)
            {
                copy.OriginalProfiles[pair.Key] = pair.Value?.Copy();
            }

            foreach (var pair in OriginalOrders)
            {
                copy.OriginalOrders[pair.Key] = pair.Value.Copy();
            }

            foreach (var pair in ProfileOrders)
            {
                copy.ProfileOrders[pair.Key] = pair.Value.Copy();
            }

            if (context != null)
            {
                ProfilePreviewSettings original;
                if (!copy.OriginalProfiles.ContainsKey(order.Die))
                {
                    copy.OriginalProfiles[order.Die] = (context.MissingProfileDies == null || !context.MissingProfileDies.Contains(order.Die)) && context.Metadata.TryGetValue(order.Die, out original) ? original.Copy() : null;
                }

                string key = Key(order);
                if (!copy.OriginalOrders.ContainsKey(key))
                {
                    var source = context.Orders.SingleOrDefault(value => Key(value) == key);
                    if (source == null)
                    {
                        throw new InvalidDataException("This order is no longer in the captured production queue. Refresh before editing.");
                    }

                    copy.OriginalOrders[key] = source.Copy();
                }
            }
            copy.ProfileOrders[order.Die] = order.Copy();
            copy.Profiles[order.Die] = profile.Copy();
            copy.Orders[Key(order)] = new OrderPreviewSettings { NextLayer = flags.NextLayer, NextBasket = flags.NextBasket };
            return copy;
        }
    }

    internal sealed class ProductionPreviewContext
    {
        public List<ProductionOrder> Orders;
        public List<RecordedLayer> Layers;
        public List<RecordedLayer> LabelRows;
        public Dictionary<int, ProfilePreviewSettings> Metadata;
        public HashSet<int> MissingProfileDies;
        public List<string> TemperChoices;
        public Dictionary<string, string> Destinations;
        public LayoutRules Rules;
        public DateTime CapturedAt;
        public int Press;
        public string CurrentJob = "";
        public int CurrentSawJobId;
        public int CurrentBasketId;
        public Dictionary<int, List<BasketLayerSettings>> SavedHardware;
        public string HardwareNotice;
        public double DrawingArcAngle;
        public string SettingsNotice;
    }
}
