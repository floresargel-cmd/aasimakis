using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    public static class NestedRecordedLayout
    {
        public static PlanSnapshot Build(IEnumerable<RecordedLayer> rows, DateTime capturedAt, IReadOnlyDictionary<int, ProfileDrawing> drawings, LayoutRules rules, CancellationToken token = default(CancellationToken))
        {
            var plan = new PlanSnapshot { SchemaVersion = 1, CapturedAt = capturedAt.ToString("yyyy-MM-dd HH:mm:ss"), Baskets = new List<BasketSnapshot>() };
            var engine = new LegacyLayoutEngine(rules);
            foreach (var basket in rows.GroupBy(row => row.Basket))
            {
                token.ThrowIfCancellationRequested();
                var item = new BasketSnapshot
                {
                    Number = basket.Key,
                    IsRecorded = true,
                    Profiles = new List<ProfileSnapshot>(),
                    LayoutLayers = new List<LayerPlacement>(),
                    LayoutRules = rules,
                    WeightAvailable = true,
                    WeightLimitKg = rules.MaxBasketWeight
                };
                LayerPlacement previous = null;
                var notices = new List<string>();
                foreach (var recorded in basket.GroupBy(row => row.Layer).OrderBy(layer => layer.Key))
                {
                    token.ThrowIfCancellationRequested();
                    var positive = recorded.Where(row => row.Quantity > 0).ToList();
                    if (positive.Count == 0)
                    {
                        continue;
                    }

                    ProfileDrawing first;
                    drawings.TryGetValue(positive[0].Die, out first);
                    var layer = first != null && first.Outline != null ? engine.CreateLayer(recorded.Key, first, previous)
                        : new LayerPlacement { Layer = recorded.Key, BaseHeight = previous == null ? rules.FirstLayerHeight : previous.TotalHeight(rules.SpacerThickness), Notice = "DXF unavailable; comb and nesting cannot be calculated for this layer." };
                    item.LayoutLayers.Add(layer);
                    foreach (var row in positive)
                    {
                        ProfileDrawing profile;
                        drawings.TryGetValue(row.Die, out profile);
                        profile = LegacySpacerSelection.ForOrder(profile, row.LengthMm, row.DoubleLength);
                        PlacementResult placed;
                        int multiplicity = LegacyProductionRules.Multiplier(profile?.Multiplicity ?? 1, row.DoubleLength);
                        double unitWeight = FutureBasketScheduler.PieceWeight(row.LengthMm, row.LinearDensity, row.DoubleLength);
                        bool weightKnown = unitWeight > 0 && !double.IsNaN(unitWeight) && !double.IsInfinity(unitWeight);
                        if (!weightKnown)
                        {
                            item.WeightAvailable = false;
                        }

                        if (profile?.Outline != null)
                        {
                            int requested = Math.Max(row.Quantity, engine.PlannedLayerQuantity(profile, multiplicity));
                            int byWeight = item.WeightAvailable ? (int)Math.Max(0, Math.Min(int.MaxValue, (rules.MaxBasketWeight - item.WeightKg - profile.Spacers.Count(value => value) * rules.SpacerWeight) / unitWeight)) : requested;
                            if (item.WeightAvailable && unitWeight + item.WeightKg > rules.MaxBasketWeight)
                            {
                                byWeight = 0;
                            }

                            placed = engine.AddProfiles(layer, row.Die, profile, Math.Min(requested, byWeight));
                            if (weightKnown)
                            {
                                // Retain the calculated fill reservation, but never omit
                                // recorded physical profiles merely because they cannot be drawn.
                                double recordedPhysical = Math.Ceiling((double)row.Quantity / multiplicity);
                                layer.ProfileWeightKg += Math.Max(placed.Drawn, recordedPhysical) * unitWeight;
                            }

                            item.WeightKg = FutureBasketScheduler.BasketWeight(item, rules);
                            if (byWeight == 0 && requested > 0)
                            {
                                placed.Notice = "Recorded contents exceed the calculated basket weight allowance.";
                                layer.Notice = placed.Notice;
                            }
                        }
                        else
                        {
                            item.IsSchematic = true;
                            placed = new PlacementResult { Notice = "Profile drawing unavailable." };
                        }
                        string notice = placed.Notice;
                        if (placed.Drawn > 0 && LegacyProductionRules.Product(placed.Drawn, multiplicity) >= row.Quantity && layer.Notice == null)
                        {
                            notice = null; // Planned fill request may exceed the actual geometric capacity.
                        }

                        if (!weightKnown)
                        {
                            notice = string.IsNullOrEmpty(notice) ? "Weight metadata is unavailable for this recorded profile." : notice + " Weight metadata is unavailable.";
                        }

                        if (notice != null)
                        {
                            notices.Add("Layer " + row.Layer + ": " + notice);
                        }

                        Geometry shape = placed.Outline;
                        if (shape == null)
                        {
                            // Retain the recorded count visibly, without inventing a physical placement.
                            double y = layer.BaseHeight + rules.SpacerThickness;
                            var marker = new GeometryGroup();
                            marker.Children.Add(new LineGeometry(new Point(-10, y - 10), new Point(10, y + 10)));
                            marker.Children.Add(new LineGeometry(new Point(-10, y + 10), new Point(10, y - 10)));
                            marker.Freeze();
                            shape = marker;
                        }
                        item.Profiles.Add(new ProfileSnapshot
                        {
                            RecordedWidthOverflow = placed.WidthLimited && placed.Drawn > 0 && weightKnown
                                && LegacyProductionRules.Product(placed.Drawn, multiplicity) < row.Quantity && layer.Notice == null,
                            LivePlacementFailed = profile?.Outline != null && weightKnown && placed.Drawn == 0 && row.Quantity > 0,
                            CalculationSafetyLimit = placed.CalculationSafetyLimit,
                            So = row.So,
                            Die = row.Die,
                            LengthMm = row.LengthMm,
                            Layer = row.Layer,
                            Quantity = row.Quantity,
                            IsRecorded = true,
                            PhysicalProfileCount = placed.Drawn,
                            PhysicalMultiplicity = multiplicity,
                            UnitWeightKg = weightKnown ? unitWeight : 0,
                            DisplayUnitWeightKg = weightKnown ? FutureBasketScheduler.PieceWeight(row.LengthMm, Math.Max(0.1, Math.Round(row.LinearDensity, 2, MidpointRounding.AwayFromZero)), row.DoubleLength) : 0,
                            Outline = shape,
                            KnownBounds = placed.Outline != null ? placed.Bounds : shape.Bounds,
                            IsProfileOutline = placed.Outline != null,
                            DrawnPieces = LegacyProductionRules.Product(placed.Drawn, multiplicity),
                            CombNumber = layer.Comb,
                            LayoutNotice = notice,
                            Color = notice != null ? "#C77712" : LegacyProductionRules.Product(placed.Drawn, multiplicity) == row.Quantity ? "#CCAA00" : LegacyProductionRules.Product(placed.Drawn, multiplicity) > row.Quantity ? "#006400" : "#8B0000"
                        });
                    }
                    previous = layer;
                }
                item.LayoutNotice = string.Join(" ", notices.Distinct());
                if (item.Profiles.Count > 0)
                {
                    plan.Baskets.Add(item);
                }
            }
            plan.Validate();
            return plan;
        }
    }
}
