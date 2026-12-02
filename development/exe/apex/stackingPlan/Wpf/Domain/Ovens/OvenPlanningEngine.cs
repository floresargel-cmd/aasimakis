using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    internal static class OvenPlanningEngine
    {
        internal static OvenPlan Build(PlanSnapshot source, IReadOnlyList<ProductionOrder> orders, IReadOnlyList<RecordedLayer> recorded, OvenInventory inventory)
        {
            var result = new OvenPlan { Notice = inventory.Notice };
            var entrance = new OvenBatch { Number = 0, Entrance = true, Blocked = !inventory.Known };
            foreach (var occupied in inventory.Baskets)
            {
                if (occupied.Stack < 1 || occupied.Stack > 6)
                {
                    throw new InvalidDataException("Invalid oven stack number.");
                }

                entrance.Stacks[occupied.Stack - 1].Occupied.Add(occupied);
            }
            bool conflict = entrance.Stacks.Any(stack => stack.Count > 4)
                || (entrance.Stacks[4].Count > 0 && (entrance.Stacks[0].Count > 0 || entrance.Stacks[1].Count > 0))
                || (entrance.Stacks[5].Count > 0 && (entrance.Stacks[2].Count > 0 || entrance.Stacks[3].Count > 0 || entrance.Stacks[0].Count >= 3 || entrance.Stacks[1].Count >= 3))
                || inventory.Baskets.GroupBy(row => row.BasketId).Any(group => group.Count() > 1);
            if (conflict)
            {
                entrance.Blocked = true;
                result.Notice = "Entrance occupancy conflicts with the legacy clearance/capacity rules. Current occupancy is shown; new baskets start in future batches.";
            }
            result.Batches.Add(entrance);
            bool incomplete = false;
            foreach (var basket in source.Baskets)
            {
                var projected = new OvenPlannedBasket { Source = basket, Profiles = new List<OvenProfileGroup>() };
                foreach (var group in basket.Profiles.Where(profile => profile.DrawnPieces > 0).GroupBy(profile => new { profile.ProductionId, profile.So, profile.Die }))
                {
                    var order = orders.FirstOrDefault(row => group.Key.ProductionId > 0 ? row.Id == group.Key.ProductionId && row.So == group.Key.So && row.Die == group.Key.Die : row.So == group.Key.So && row.Die == group.Key.Die);
                    int length = order?.LengthMm ?? 0;
                    if (length <= 0 && recorded != null)
                    {
                        int number = basket.SourceBasketId > 0 ? basket.SourceBasketId : basket.ReportedBasketId;
                        var lengths = recorded.Where(row => row.So == group.Key.So && row.Die == group.Key.Die && row.Basket == number && row.LengthMm > 0).Select(row => row.LengthMm).Distinct().ToArray();
                        if (lengths.Length == 1)
                        {
                            length = lengths[0];
                        }
                    }
                    var outline = new GeometryGroup();
                    foreach (var profile in group)
                    {
                        if (profile.IsProfileOutline && profile.Outline != null)
                        {
                            outline.Children.Add(profile.Outline.IsFrozen ? profile.Outline : profile.Outline.CloneCurrentValue());
                        }
                    }

                    outline.Freeze();
                    projected.Profiles.Add(new OvenProfileGroup
                    {
                        ProductionId = order?.Id ?? group.Key.ProductionId,
                        So = group.Key.So,
                        Die = group.Key.Die,
                        Length = length,
                        Quantity = group.Sum(profile => (long)profile.DrawnPieces),
                        Outline = outline,
                        Color = order?.DrawingColor ?? group.First().Color ?? "#4C86C6",
                        QueueRow = order?.QueueSource?.Copy(),
                        IncompleteOutline = group.Any(profile => !profile.IsProfileOutline || profile.Outline == null)
                    });
                    if (length <= 0)
                    {
                        projected.InvalidReason = "Cut length is unavailable for " + group.Key.So + " / die " + group.Key.Die + ".";
                    }
                }
                if (projected.Profiles.Count == 0)
                {
                    projected.InvalidReason = "No planned profile groups are available for this basket.";
                }

                if (incomplete || projected.InvalidReason != null)
                {
                    projected.InvalidReason = projected.InvalidReason ?? "An earlier basket requires review before this sequence can be placed.";
                    result.Unassigned.Add(projected);
                    incomplete = true;
                    continue;
                }
                if (!result.Batches.Last().Add(projected))
                {
                    var batch = new OvenBatch { Number = result.Batches.Count };
                    result.Batches.Add(batch);
                    if (!batch.Add(projected))
                    {
                        throw new InvalidDataException("A basket could not fit an empty oven batch.");
                    }
                }
            }
            return result;
        }
    }
}
