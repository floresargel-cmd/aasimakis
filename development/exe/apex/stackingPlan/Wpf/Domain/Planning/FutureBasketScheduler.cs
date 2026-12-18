using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ApexStackPlan.Wpf
{
    public static class DetackerRouting
    {
        public static string ItemKey(string so)
        {
            var parts = (so ?? "").Split('-');
            int order, item;
            return parts.Length >= 2 && int.TryParse(parts[0].Trim(), out order) && int.TryParse(parts[1].Trim(), out item) && order > 0 && item > 0 ? order + "-" + item : "";
        }
        public static string Destination(string standard, string customer, string finish)
        {
            if (standard == null || customer == null)
            {
                return "Unknown";
            }

            string[] practices = { "ANODIZING", "PAINT", "CUTBACK", "STOCK", "DEPOT", "O TEMPER @ AGGRESSIVE", "CRIMP", "PUNCH", "AZOBRADE", "AZO", "ANODIZE", "ANO", "PRETREAT", "COMPONENT MILL" };
            bool hcb = new[] { "STARLINE", "STAARC", "MILTAC2" }.Any(value => customer.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0)
                || practices.Any(value => standard.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0);
            finish = (finish ?? "").Trim();
            return hcb || (finish.Length > 0 && finish != "000") ? "HCB" : finish == "000" ? "HCA" : "Unknown";
        }
        public static bool CanShare(BasketSnapshot basket, string so, IReadOnlyDictionary<string, string> destinations)
        {
            string key = ItemKey(so), next;
            if (!destinations.TryGetValue(key, out next))
            {
                next = "Unknown";
            }

            foreach (var profile in basket.Profiles.Where(profile => profile.DrawnPieces > 0))
            {
                string existing = ItemKey(profile.So), previous;
                if (key.Length > 0 && key == existing)
                {
                    continue;
                }

                if (!destinations.TryGetValue(existing, out previous))
                {
                    previous = "Unknown";
                }

                if (next == "Unknown" || previous == "Unknown" || next != previous)
                {
                    return false;
                }
            }
            return true;
        }
    }

    public sealed class FutureSchedule
    {
        public PlanSnapshot Plan
        {
            get; set;
        }
        public int UnplannedPieces
        {
            get; set;
        }
        public string Notice
        {
            get; set;
        }
    }

    public sealed class FutureBasketScheduler
    {
        private readonly LayoutRules rules;
        private readonly LegacyLayoutEngine engine;
        public FutureBasketScheduler(LayoutRules rules)
        {
            this.rules = rules;
            engine = new LegacyLayoutEngine(rules);
        }
        public static double PieceWeight(int lengthMm, double densityKgPerMetre, bool doubleLength)
        {
            // pp.cpp calculates from QDoubleSpinBox's two-decimal value (min 0.1),
            // rather than raw SQL precision. Preserve unavailable metadata checks.
            double density = densityKgPerMetre > 0 && !double.IsInfinity(densityKgPerMetre)
                ? Math.Max(0.1, Math.Round(densityKgPerMetre, 2, MidpointRounding.AwayFromZero)) : densityKgPerMetre;
            return 0.001 * lengthMm * density * (doubleLength ? 2 : 1);
        }
        public static double BasketWeight(BasketSnapshot basket, LayoutRules rules)
        {
            return basket.LayoutLayers.Sum(layer => layer.ProfileWeightKg + layer.Spacers.Count(value => value) * rules.SpacerWeight);
        }

        private BasketSnapshot NewBasket(int sequence)
        {
            return new BasketSnapshot
            {
                Number = -sequence,
                PlanSequence = sequence,
                IsPlanned = true,
                WeightAvailable = true,
                WeightLimitKg = rules.MaxBasketWeight,
                Profiles = new List<ProfileSnapshot>(),
                LayoutLayers = new List<LayerPlacement>(),
                LayoutRules = rules
            };
        }

        private static LayerPlacement CopyLayer(LayerPlacement layer)
        {
            return new LayerPlacement
            {
                Layer = layer.Layer,
                Comb = layer.Comb,
                BaseHeight = layer.BaseHeight,
                ProfileHeight = layer.ProfileHeight,
                Spacers = (bool[])layer.Spacers.Clone(),
                Notice = layer.Notice,
                UsedWidth = layer.UsedWidth,
                FlatSupport = layer.FlatSupport,
                HighestProfile = layer.HighestProfile,
                Die = layer.Die,
                Count = layer.Count,
                LastProfile = layer.LastProfile,
                LastX = layer.LastX,
                LastY = layer.LastY,
                ProfileWeightKg = layer.ProfileWeightKg
            };
        }

        private int Add(BasketSnapshot basket, ProductionOrder order, ProfileDrawing profile, int requested, int remainingPieces)
        {
            double unitWeight = PieceWeight(order.LengthMm, order.LinearDensity, order.DoubleLength);
            basket.WeightKg = BasketWeight(basket, rules);
            if (unitWeight <= 0 || double.IsInfinity(unitWeight) || double.IsNaN(unitWeight) || unitWeight + basket.WeightKg > rules.MaxBasketWeight)
            {
                return 0;
            }

            var layer = basket.LayoutLayers.LastOrDefault();
            bool recordedLayer = layer != null && basket.Profiles.Any(p => p.IsRecorded && p.Layer == layer.Layer);
            if (layer == null || recordedLayer || order.OnNextLayer || (profile.InComb && layer.Comb == 0))
            {
                var created = engine.CreateLayer(basket.LayoutLayers.Count + 1, profile, layer, false);
                if (created.Notice != null)
                {
                    return 0;
                }

                basket.LayoutLayers.Add(created);
                layer = created;
            }
            // Preserve the original conservative reservation, including on an
            // existing layer whose spacer slots may already be populated.
            int byWeight = (int)Math.Max(0, Math.Min(int.MaxValue, (rules.MaxBasketWeight - basket.WeightKg - profile.Spacers.Count(value => value) * rules.SpacerWeight) / unitWeight));
            int allowed = Math.Min(requested, byWeight);
            var placed = engine.AddProfiles(layer, order.Die, profile, allowed);
            if (placed.Drawn == 0)
            {
                var created = engine.CreateLayer(basket.LayoutLayers.Count + 1, profile, layer, true);
                if (created.Notice != null)
                {
                    return 0;
                }

                basket.LayoutLayers.Add(created);
                layer = created;
                placed = engine.AddProfiles(layer, order.Die, profile, allowed);
            }
            if (placed.Drawn == 0)
            {
                return 0;
            }

            return RecordPlacement(basket, order, profile, layer, placed, unitWeight, remainingPieces);
        }

        private int RecordPlacement(BasketSnapshot basket, ProductionOrder order, ProfileDrawing profile,
            LayerPlacement layer, PlacementResult placed, double unitWeight, int remainingPieces)
        {
            layer.ProfileWeightKg += placed.Drawn * unitWeight;
            int pieces = Math.Min(remainingPieces, LegacyProductionRules.Product(placed.Drawn, LegacyProductionRules.Multiplier(profile.Multiplicity, order.DoubleLength)));
            basket.Profiles.Add(new ProfileSnapshot
            {
                CalculationSafetyLimit = placed.CalculationSafetyLimit,
                So = order.So,
                Die = order.Die,
                LengthMm = order.LengthMm,
                Layer = layer.Layer,
                Quantity = pieces,
                DrawnPieces = pieces,
                ProductionId = order.Id,
                PhysicalProfileCount = placed.Drawn,
                PhysicalMultiplicity = LegacyProductionRules.Multiplier(profile.Multiplicity, order.DoubleLength),
                UnitWeightKg = unitWeight,
                DisplayUnitWeightKg = PieceWeight(order.LengthMm, Math.Max(0.1, Math.Round(order.LinearDensity, 2, MidpointRounding.AwayFromZero)), order.DoubleLength),
                Outline = placed.Outline,
                KnownBounds = placed.Bounds,
                IsProfileOutline = true,
                CombNumber = layer.Comb,
                Color = order.DrawingColor
            });
            basket.WeightKg = BasketWeight(basket, rules);
            if (basket.WeightKg > rules.MaxBasketWeight + 1e-7)
            {
                throw new InvalidOperationException("The calculated basket exceeds its configured weight limit.");
            }

            return pieces;
        }

        private void AttachCapacityReferences(BasketSnapshot basket)
        {
            if (basket.SourceBasketId <= 0) { return; }
            basket.CapacityReferences = new List<LayerCapacityReference>();
            foreach (var layer in basket.LayoutLayers)
            {
                var recorded = basket.Profiles.LastOrDefault(p => p.IsRecorded && p.Layer == layer.Layer);
                if (recorded == null || layer.LastProfile?.Outline == null || !string.IsNullOrEmpty(layer.Notice)) { continue; }
                // Extend a copy for drawing only. These outlines never enter Profiles,
                // layer occupancy, weights, production counters or equipment plans.
                var copy = CopyLayer(layer);
                var placed = engine.AddProfiles(copy, layer.Die, layer.LastProfile, 5000);
                if (placed.Drawn <= 0) { continue; }
                basket.CapacityReferences.Add(new LayerCapacityReference {
                    Layer = layer.Layer, Die = recorded.Die, So = recorded.So,
                    Pieces = LegacyProductionRules.Product(placed.Drawn, Math.Max(1, recorded.PhysicalMultiplicity)),
                    Outline = placed.Outline, Bounds = placed.Bounds
                });
            }
        }

        public FutureSchedule Build(IReadOnlyList<ProductionOrder> queue, IReadOnlyDictionary<int, ProfileDrawing> drawings,
            PlanSnapshot recorded, IReadOnlyDictionary<string, string> destinations, DateTime capturedAt, CancellationToken token)
        {
            var plan = new PlanSnapshot { SchemaVersion = 1, CapturedAt = capturedAt.ToString("yyyy-MM-dd HH:mm:ss"), Baskets = new List<BasketSnapshot>() };
            var notices = new List<string>();
            for (int i = 0; i < queue.Count; i++)
            {
                queue[i].FuturePlanned = 0;
                queue[i].PlanningNotice = "";
                queue[i].PlannedLocations = "";
                queue[i].DrawingColor = LegacyDrawingColors.OrderColor(i);
            }
            if (queue.Count == 0)
            {
                return new FutureSchedule { Plan = plan, Notice = "No outstanding scheduled production." };
            }

            // The repository supplies only the active basket. Its existing load
            // remains the starting point even when production has moved to another SO/die.
            var seed = recorded.Baskets.FirstOrDefault();
            var current = NewBasket(1);
            // A recorded width mismatch is a drawing warning, not a reason to
            // discard the active basket. Other placement/metadata failures still block continuation.
            bool widthWarningOnly = seed != null && seed.Profiles.Any(profile => profile.RecordedWidthOverflow)
                && seed.Profiles.All(profile => string.IsNullOrEmpty(profile.LayoutNotice) || profile.RecordedWidthOverflow)
                && seed.LayoutLayers.All(layer => string.IsNullOrEmpty(layer.Notice));
            if (seed != null && seed.WeightAvailable && (string.IsNullOrEmpty(seed.LayoutNotice) || widthWarningOnly))
            {
                current.SourceBasketId = seed.Number;
                current.Profiles.AddRange(seed.Profiles.Select(profile => profile.CopyForLayout()));
                current.LayoutLayers.AddRange(seed.LayoutLayers.Select(CopyLayer));
                if (widthWarningOnly)
                {
                    current.LayoutNotice = seed.LayoutNotice;
                    notices.Add(seed.LayoutNotice);
                    foreach (var layer in current.LayoutLayers.Where(layer => current.Profiles.Any(profile =>
                        profile.Layer == layer.Layer && profile.RecordedWidthOverflow)))
                    {
                        layer.UsedWidth = rules.LayerWidth;
                    }
                }
                current.LoadedSpacerCount = seed.LayoutLayers
                    .Where(layer => seed.Profiles.Any(profile => profile.IsRecorded && profile.Quantity > 0 && profile.Layer == layer.Layer))
                    .Sum(layer => layer.Spacers.Count(value => value));
                current.WeightKg = BasketWeight(current, rules);
            }
            else if (seed != null)
            {
                notices.Add("The current basket cannot be continued with the available weight/layout data; future planning starts in a new basket.");
            }

            plan.Baskets.Add(current);
            string blocked = null;
            Func<bool> nextBasket = () =>
            {
                if (plan.Baskets.Count >= rules.MaxBaskets)
                {
                    blocked = "Maximum planned basket count reached.";
                    return false;
                }
                current = NewBasket(plan.Baskets.Count + 1);
                plan.Baskets.Add(current);
                return true;
            };
            for (int index = 0; index < queue.Count && blocked == null; index++)
            {
                token.ThrowIfCancellationRequested();
                var order = queue[index];
                int remaining = order.Remaining;
                if (remaining <= 0)
                {
                    continue;
                }

                ProfileDrawing profile;
                if (!drawings.TryGetValue(order.Die, out profile) || profile.Outline == null)
                {
                    blocked = "Profile drawing is unavailable for die " + order.Die + ".";
                    break;
                }
                profile = LegacySpacerSelection.ForOrder(profile, order.LengthMm, order.DoubleLength);
                double weight = PieceWeight(order.LengthMm, order.LinearDensity, order.DoubleLength);
                if (weight <= 0 || double.IsNaN(weight) || double.IsInfinity(weight))
                {
                    blocked = "Profile length or linear density is unavailable for die " + order.Die + ".";
                    break;
                }
                if (weight + profile.Spacers.Count(value => value) * rules.SpacerWeight > rules.MaxBasketWeight)
                {
                    blocked = "One profile and its spacers exceed the basket weight limit.";
                    break;
                }
                bool sameSo = index > 0 && (order.So ?? "").Split('-')[0].Trim() == (queue[index - 1].So ?? "").Split('-')[0].Trim();
                // Qt evaluates this before loading recorded layers into its empty
                // first basket. The WPF seed must not make the first order split.
                bool manualSplit = index > 0 && !sameSo && ((order.OnNextBasket && current.WeightKg > 0) || order.TemperType != queue[index - 1].TemperType);
                if (manualSplit && !nextBasket())
                {
                    break;
                }

                if (!DetackerRouting.CanShare(current, order.So, destinations) && !nextBasket())
                {
                    break;
                }

                int multiplier = LegacyProductionRules.Multiplier(profile.Multiplicity, order.DoubleLength);
                while (remaining > 0 && blocked == null)
                {
                    token.ThrowIfCancellationRequested();
                    int requested = (int)Math.Ceiling((double)remaining / multiplier);
                    int added = Add(current, order, profile, requested, remaining);
                    if (added <= 0)
                    {
                        if (!nextBasket()) { break; }
                        added = Add(current, order, profile, requested, remaining);
                        if (added <= 0)
                        {
                            blocked = "The next order cannot fit an empty basket under the saved layout and weight limits.";
                            break;
                        }
                    }
                    order.FuturePlanned = checked(order.FuturePlanned + added);
                    remaining -= added;
                }
            }
            if (blocked != null)
            {
                notices.Add(blocked);
            }

            foreach (var order in queue)
            {
                if (order.FutureUnplanned > 0 && string.IsNullOrEmpty(order.PlanningNotice))
                {
                    order.PlanningNotice = blocked ?? "Not scheduled within the available basket limits.";
                }
            }

            plan.Baskets.RemoveAll(basket => basket.Profiles.Count == 0);
            foreach (var basket in plan.Baskets) { AttachCapacityReferences(basket); }
            foreach (var order in queue)
            {
                order.PlannedLocations = string.Join(Environment.NewLine, plan.Baskets.Select(basket => new {
                    basket.Title,
                    Profiles = basket.Profiles.Where(profile => !profile.IsRecorded && (order.Id > 0
                        ? profile.ProductionId == order.Id : profile.So == order.So && profile.Die == order.Die)).ToList()
                }).Where(item => item.Profiles.Count > 0).Select(item => item.Title + ": "
                    + string.Join(", ", item.Profiles.GroupBy(profile => profile.Layer).OrderBy(group => group.Key)
                        .Select(group => "L" + group.Key + " +" + group.Sum(profile => (long)profile.Quantity).ToString("N0"))) + " pcs"));
            }
            plan.Validate();
            int unplanned = queue.Sum(order => order.FutureUnplanned);
            if (unplanned > 0)
            {
                notices.Add(unplanned.ToString("N0") + " outstanding pieces remain unscheduled.");
            }

            return new FutureSchedule { Plan = plan, UnplannedPieces = unplanned, Notice = string.Join(" ", notices) };
        }
    }
}
