using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    internal sealed class ColoredProfileRun
    {
        public Geometry Outline;
        public string Color;
        public Brush Brush;
        public int PhysicalCount;
    }

    internal static class LegacyDrawingColors
    {
        // ppG.h getGlobalColor(), including its black entry before restarting.
        private static readonly string[] palette = {
            "#1D8BD1", "#8FBC8B", "#D2B48C", "#20B2AA", "#B0C4DE", "#DDA0DD", "#630063",
            "#FF8284", "#0065CE", "#CECFFF", "#000084", "#FF00FF", "#FFFF00", "#00FFFF",
            "#840084", "#840000", "#0000FF", "#00CFFF", "#CEFFFF", "#9CCFFF", "#FF9ACE",
            "#CE9AFF", "#FFCF9C", "#3165FF", "#31CFCE", "#FFCF00", "#FF6500", "#000000"
        };
        private static readonly Dictionary<string, Brush> brushes = new Dictionary<string, Brush>();
        internal static string OrderColor(int queueIndex)
        {
            return palette[Math.Max(0, queueIndex) % palette.Length];
        }
        // The scheduler runs on one background worker per repository. Avoid
        // sharing mutable WPF brushes across calculation threads.
        internal static Brush BrushFor(string color)
        {
            lock (brushes)
            {
                Brush brush;
                if (!brushes.TryGetValue(color, out brush))
                {
                    brush = (Brush)new BrushConverter().ConvertFromInvariantString(color);
                    brush.Freeze();
                    brushes[color] = brush;
                }
                return brush;
            }
        }
        internal static string ProfileColor(string original, long drawn, long recorded, int physicalIndex, int multiplier)
        {
            if (recorded <= 0)
            {
                return original;
            }

            if (drawn == recorded)
            {
                return "#CCAA00";
            }

            if (drawn < recorded)
            {
                return "#8B0000";
            }

            long physicalRecorded = (recorded + Math.Max(1, multiplier) - 1) / Math.Max(1, multiplier);
            return physicalIndex < physicalRecorded ? "#006400" : original;
        }
        internal static void Apply(PlanSnapshot plan, IReadOnlyList<ProductionOrder> orders)
        {
            var originalColors = new Dictionary<string, string>();
            var identityByOrder = new Dictionary<string, string>();
            Func<string, int, string> key = (so, die) => (so ?? "").Trim() + "\n" + die;
            for (int i = 0; i < orders.Count; i++)
            {
                var order = orders[i];
                // Production IDs distinguish entries even if a die repeats.
                if (order.Id > 0)
                {
                    originalColors["id:" + order.Id] = OrderColor(i);
                }

                string orderKey = key(order.So, order.Die);
                if (!originalColors.ContainsKey(orderKey))
                {
                    originalColors[orderKey] = OrderColor(i);
                }

                if (!identityByOrder.ContainsKey(orderKey))
                {
                    identityByOrder[orderKey] = order.Id > 0 ? "id:" + order.Id : orderKey;
                }
            }
            // Historical orders outside the live queue have no current Qt
            // queue index; give them a consistent fallback from the same palette.
            int historicalIndex = orders.Count;
            foreach (var entry in plan.Baskets.SelectMany(basket => basket.Profiles).Select(profile => key(profile.So, profile.Die)).Distinct().OrderBy(value => value, StringComparer.Ordinal))
            {
                if (!originalColors.ContainsKey(entry))
                {
                    originalColors[entry] = OrderColor(historicalIndex++);
                }
            }

            foreach (var basket in plan.Baskets)
            {
                Func<ProfileSnapshot, string> identity = profile =>
                {
                    if (profile.ProductionId > 0)
                    {
                        return "id:" + profile.ProductionId;
                    }

                    string orderKey = key(profile.So, profile.Die), resolved;
                    return identityByOrder.TryGetValue(orderKey, out resolved) ? resolved : orderKey;
                };
                foreach (var group in basket.Profiles.GroupBy(profile => new { profile.Layer, Identity = identity(profile) }))
                {
                    var first = group.First();
                    string original;
                    if (!originalColors.TryGetValue(group.Key.Identity, out original))
                    {
                        original = originalColors[key(first.So, first.Die)];
                    }
                    if (basket.UseRecordedPieceColors) { original = "#1D8BD1"; }
                    // Seeded recorded groups and new placements for the same SO
                    // are handled together below, regardless of their source ID.
                    long actual = BasketDisplayLabels.ActualQuantity(basket, group.Key.Layer, group);
                    int multiplier = Math.Max(1, group.Max(profile => profile.PhysicalMultiplicity));
                    long drawn = group.Sum(profile => (long)profile.DrawnPieces);
                    int matchingIndex = 0;
                    foreach (var profile in group)
                    {
                        profile.ColorRuns = null;
                        if (profile.PhysicalProfileCount <= 0 && !profile.IsProfileOutline)
                        {
                            continue;
                        }

                        profile.Color = original;
                        profile.Brush = BrushFor(original);
                        if (profile.PhysicalProfileCount <= 0 || !(profile.Outline is GeometryGroup))
                        {
                            continue;
                        }

                        var geometry = (GeometryGroup)profile.Outline;
                        if (geometry.Children.Count != profile.PhysicalProfileCount)
                        {
                            continue;
                        }

                        var runs = new List<ColoredProfileRun>();
                        GeometryGroup runGeometry = null;
                        string previous = null;
                        for (int i = 0; i < geometry.Children.Count; i++, matchingIndex++)
                        {
                            string color = basket.UseRecordedPieceColors
                                ? (matchingIndex < (actual + multiplier - 1) / multiplier ? "#006400" : "#1D8BD1")
                                : ProfileColor(profile.Color, drawn, actual, matchingIndex, multiplier);
                            if (color != previous)
                            {
                                runGeometry = new GeometryGroup { FillRule = geometry.FillRule, Transform = geometry.Transform };
                                runs.Add(new ColoredProfileRun { Outline = runGeometry, Color = color, Brush = BrushFor(color) });
                                previous = color;
                            }
                            runGeometry.Children.Add(geometry.Children[i]);
                            runs[runs.Count - 1].PhysicalCount++;
                        }
                        foreach (var run in runs)
                        {
                            run.Outline.Freeze();
                        }

                        profile.ColorRuns = runs;
                    }
                }
            }
        }
    }
}
