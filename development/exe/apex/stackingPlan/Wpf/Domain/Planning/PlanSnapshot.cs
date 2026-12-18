using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    internal sealed class LayerCapacityReference
    {
        internal int Layer, Die, Pieces;
        internal string So;
        internal Geometry Outline;
        internal System.Windows.Rect Bounds;
    }

    [DataContract]
    public sealed class PlanSnapshot
    {
        [DataMember(Name = "schemaVersion", IsRequired = true)]
        public int SchemaVersion
        {
            get; set;
        }
        [DataMember(Name = "capturedAt")]
        public string CapturedAt
        {
            get; set;
        }
        [DataMember(Name = "baskets", IsRequired = true)]
        public List<BasketSnapshot> Baskets
        {
            get; set;
        }

        public static PlanSnapshot Load(string filename)
        {
            if (new FileInfo(filename).Length > 50 * 1024 * 1024)
            {
                throw new InvalidDataException("The snapshot is larger than 50 MB.");
            }

            using (var stream = File.OpenRead(filename))
            {
                var plan = (PlanSnapshot)new DataContractJsonSerializer(typeof(PlanSnapshot)).ReadObject(stream);
                plan.Validate();
                return plan;
            }
        }

        public void Validate()
        {
            if (SchemaVersion != 1 || Baskets == null)
            {
                throw new InvalidDataException("Unsupported or incomplete basket snapshot.");
            }

            foreach (var basket in Baskets)
            {
                if (basket == null || basket.Profiles == null || basket.WeightKg < 0 ||
                    double.IsNaN(basket.WeightKg) || double.IsInfinity(basket.WeightKg))
                {
                    throw new InvalidDataException("Invalid basket details.");
                }

                foreach (var profile in basket.Profiles)
                {
                    if (profile == null || profile.Quantity <= 0 || profile.Layer <= 0 || (profile.Outline == null && string.IsNullOrWhiteSpace(profile.Geometry)))
                    {
                        throw new InvalidDataException("Invalid profile details.");
                    }

                    var geometry = profile.Outline ?? System.Windows.Media.Geometry.Parse(profile.Geometry);
                    var bounds = profile.KnownBounds ?? geometry.Bounds;
                    if (bounds.IsEmpty || !Finite(bounds.X) || !Finite(bounds.Y) || !Finite(bounds.Width) || !Finite(bounds.Height))
                    {
                        throw new InvalidDataException("Invalid profile outline for die " + profile.Die + ", layer " + profile.Layer + ": " + bounds);
                    }

                    geometry.Freeze();
                    profile.Outline = geometry;
                    var brush = (SolidColorBrush)new BrushConverter().ConvertFromInvariantString(profile.Color);
                    brush.Freeze();
                    profile.Brush = brush;
                }
            }
        }

        private static bool Finite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        public static PlanSnapshot Sample()
        {
            var plan = new PlanSnapshot { SchemaVersion = 1, CapturedAt = "Sample data", Baskets = new List<BasketSnapshot>() };
            for (int basket = 1; basket <= 3; basket++)
            {
                var item = new BasketSnapshot { Number = basket, WeightKg = 340 + basket * 85, Profiles = new List<ProfileSnapshot>() };
                for (int layer = 1; layer <= 6; layer++)
                {
                    for (int piece = 0; piece < 12; piece++)
                    {
                        int x = piece * 90, y = (layer - 1) * 75;
                        item.Profiles.Add(new ProfileSnapshot
                        {
                            So = basket == 3 ? "95539-2-1" : "95538-1-1",
                            Die = basket == 3 ? 4812 : 3501,
                            Layer = layer,
                            Quantity = 1,
                            Color = basket == 3 ? "#32A38C" : "#4C86C6",
                            Geometry = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                                "F0 M{0},{1} h72 v52 h-72 Z M{2},{3} h56 v36 h-56 Z", x, y, x + 8, y + 8)
                        });
                    }
                }

                plan.Baskets.Add(item);
            }
            plan.Validate();
            return plan;
        }
    }

    [DataContract]
    public sealed class BasketSnapshot
    {
        [DataMember(Name = "number")]
        public int Number
        {
            get; set;
        }
        [DataMember(Name = "weightKg")]
        public double WeightKg
        {
            get; set;
        }
        [DataMember(Name = "profiles", IsRequired = true)]
        public List<ProfileSnapshot> Profiles
        {
            get; set;
        }
        [DataMember(Name = "isSchematic", EmitDefaultValue = false)]
        public bool IsSchematic
        {
            get; set;
        }
        [DataMember(Name = "isRecorded", EmitDefaultValue = false)]
        public bool IsRecorded
        {
            get; set;
        }
        public List<double> LayerSeparators
        {
            get; set;
        }
        public List<LayerPlacement> LayoutLayers
        {
            get; set;
        }
        public LayoutRules LayoutRules
        {
            get; set;
        }
        public string LayoutNotice
        {
            get; set;
        }
        public bool IsPlanned
        {
            get; set;
        }
        public int PlanSequence
        {
            get; set;
        }
        public int SourceBasketId
        {
            get; set;
        }
        public int ReportedBasketId
        {
            get; set;
        }
        internal Dictionary<int, List<RecordedLayer>> ReportedLayers
        {
            get; set;
        }
        internal List<BasketLayerSettings> SavedHardware
        {
            get; set;
        }
        internal bool UseRecordedPieceColors { get; set; }
        internal List<LayerCapacityReference> CapacityReferences { get; set; }
        public string DrawingTitle
        {
            get
            {
                int id = SourceBasketId > 0 ? SourceBasketId : ReportedBasketId;
                return IsPlanned ? (id > 0 ? "Basket " + id : "Unassigned Basket") : "Basket " + Number;
            }
        }
        public bool WeightAvailable
        {
            get; set;
        }
        public double WeightLimitKg
        {
            get; set;
        }
        internal int LoadedSpacerCount { get; set; }
        public double? LoadedWeightKg
        {
            get
            {
                var loaded = Profiles.Where(profile => profile.IsRecorded && profile.Quantity > 0).ToList();
                if (loaded.Any(profile => profile.UnitWeightKg <= 0 || double.IsNaN(profile.UnitWeightKg) || double.IsInfinity(profile.UnitWeightKg)))
                {
                    return null;
                }
                // Quantity is a production-piece count; unit weight belongs to
                // one physical placement (including multiplicity and Double).
                double weight = loaded.GroupBy(profile => new { profile.Layer, profile.So, profile.Die })
                    .Sum(group => Math.Ceiling(group.Sum(profile => (double)profile.Quantity) / Math.Max(1, group.First().PhysicalMultiplicity)) * group.First().UnitWeightKg);
                int spacers = SavedHardware != null
                    ? SavedHardware.Where(row => loaded.Any(profile => profile.Layer == row.Layer)).Sum(row => row.Slots.Count(value => value))
                    : IsRecorded && LayoutLayers != null
                        ? LayoutLayers.Where(layer => loaded.Any(profile => profile.Layer == layer.Layer)).Sum(layer => layer.Spacers.Count(value => value))
                        : LoadedSpacerCount;
                return weight + spacers * (LayoutRules?.SpacerWeight ?? 0);
            }
        }
        public bool IsOverweight
        {
            get
            {
                return BasketWeightWarning.IsOverweight(this);
            }
        }
        public string Title
        {
            get
            {
                return IsPlanned ? (SourceBasketId > 0 ? "Current basket " + SourceBasketId : ReportedBasketId > 0 ? "Basket " + ReportedBasketId + " · Plan " + PlanSequence : "Future basket " + PlanSequence) : "Basket " + Number;
            }
        }
        public int MaxProfileLengthMm
        {
            get
            {
                return Profiles.Where(profile => (LayoutRules != null ? profile.DrawnPieces : profile.Quantity) > 0).Select(profile => profile.LengthMm).DefaultIfEmpty(0).Max();
            }
        }
        public string Summary
        {
            get
            {
                double? loadedWeight = LoadedWeightKg;
                string loadedSummary = "Calc. loaded " + (loadedWeight.HasValue ? string.Format("{0:N1} kg", loadedWeight.Value) : "unavailable");
                string summary = IsPlanned ? loadedSummary
                    + string.Format(" · Total incl. planned {0:N1} / {1:N0} kg · {2:N0} planned pcs", WeightKg, WeightLimitKg, Profiles.Where(profile => !profile.IsRecorded).Sum(profile => (long)profile.Quantity))
                    : IsRecorded ? loadedSummary + string.Format(" · {0:N0} recorded pieces", Profiles.Sum(profile => (long)profile.Quantity))
                    : IsSchematic ? (WeightAvailable ? string.Format("Calc. {0:N1} kg · ", WeightKg) : "") + string.Format("{0:N0} recorded pieces", Profiles.Sum(profile => (long)profile.Quantity)) : string.Format("{0:N0} kg · {1} profile groups", WeightKg, Profiles.Count);
                return summary + (MaxProfileLengthMm > 0 ? string.Format(" · {0:F1} mm max", MaxProfileLengthMm) : "");
            }
        }
    }

    [DataContract]
    public sealed class ProfileSnapshot
    {
        [DataMember(Name = "lengthMm", EmitDefaultValue = false)]
        public int LengthMm
        {
            get; set;
        }
        internal bool LivePlacementFailed
        {
            get; set;
        }
        internal bool CalculationSafetyLimit
        {
            get; set;
        }
        [DataMember(Name = "so")]
        public string So
        {
            get; set;
        }
        [DataMember(Name = "die")]
        public int Die
        {
            get; set;
        }
        [DataMember(Name = "layer")]
        public int Layer
        {
            get; set;
        }
        [DataMember(Name = "quantity")]
        public int Quantity
        {
            get; set;
        }
        [DataMember(Name = "isRecorded", EmitDefaultValue = false)]
        public bool IsRecorded
        {
            get; set;
        }
        [DataMember(Name = "isProfileOutline", EmitDefaultValue = false)]
        public bool IsProfileOutline
        {
            get; set;
        }
        public int DrawnPieces
        {
            get; set;
        }
        public int ProductionId
        {
            get; set;
        }
        public int PhysicalProfileCount
        {
            get; set;
        }
        public int PhysicalMultiplicity { get; set; } = 1;
        internal bool RecordedWidthOverflow { get; set; }
        internal List<ColoredProfileRun> ColorRuns
        {
            get; set;
        }
        internal ProfileSnapshot CopyForLayout()
        {
            return (ProfileSnapshot)MemberwiseClone();
        }
        public double UnitWeightKg
        {
            get; set;
        }
        public double DisplayUnitWeightKg
        {
            get; set;
        }
        public int CombNumber
        {
            get; set;
        }
        public string LayoutNotice
        {
            get; set;
        }
        internal System.Windows.Rect? KnownBounds
        {
            get; set;
        }
        public System.Windows.Rect DrawingBounds
        {
            get
            {
                return KnownBounds ?? Outline.Bounds;
            }
        }
        [DataMember(Name = "color", IsRequired = true)]
        public string Color
        {
            get; set;
        }
        [DataMember(Name = "geometry", IsRequired = true)]
        public string Geometry
        {
            get; set;
        }
        public Geometry Outline
        {
            get; set;
        }
        public Brush Brush
        {
            get; set;
        }
    }
}
