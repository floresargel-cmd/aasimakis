using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    internal sealed class OvenOccupiedBasket
    {
        internal int PositionId, Stack, PositionIndex, BasketId, Number;
        internal string Location;
    }

    internal sealed class OvenInventory
    {
        internal bool Known;
        internal string Notice;
        internal DateTime CapturedUtc;
        internal int[] Positions;
        internal List<OvenOccupiedBasket> Baskets = new List<OvenOccupiedBasket>();
    }

    internal sealed class OvenProfileGroup
    {
        internal int ProductionId, Die, Length;
        internal long Quantity;
        internal string So, Color;
        internal Geometry Outline;
        internal QueueProductionRow QueueRow;
        internal bool IncompleteOutline;
        internal bool Long
        {
            get
            {
                return Length > 7365;
            }
        }
        public string Caption
        {
            get
            {
                return So + " · Die " + Die;
            }
        }
        public string Details
        {
            get
            {
                return Length.ToString("N0") + " mm · " + Quantity.ToString("N0") + " pcs" + (Long ? " · Long profile" : "") + (IncompleteOutline ? " · Outline unavailable" : "");
            }
        }
    }

    internal sealed class OvenPlannedBasket
    {
        internal BasketSnapshot Source;
        internal List<OvenProfileGroup> Profiles;
        internal string InvalidReason;
        internal bool Long
        {
            get
            {
                return Profiles.Any(profile => profile.Long);
            }
        }
        public string Caption
        {
            get
            {
                return Source.IsPlanned && Source.PlanSequence > 0 ? "Plan " + Source.PlanSequence : Source.Title;
            }
        }
    }

    internal sealed class OvenStack
    {
        internal int Number;
        internal List<OvenOccupiedBasket> Occupied = new List<OvenOccupiedBasket>();
        internal List<OvenPlannedBasket> Planned = new List<OvenPlannedBasket>();
        internal int Count
        {
            get
            {
                return Occupied.Count + Planned.Count;
            }
        }
        internal bool Add(OvenPlannedBasket basket)
        {
            if (Count >= 4 || (Number <= 4 && basket.Long))
            {
                return false;
            }

            Planned.Add(basket);
            return true;
        }
    }

    internal sealed class OvenBatch
    {
        internal int Number;
        internal bool Entrance, Blocked;
        internal List<OvenStack> Stacks = Enumerable.Range(1, 6).Select(number => new OvenStack { Number = number }).ToList();
        internal bool Add(OvenPlannedBasket basket)
        {
            if (Blocked)
            {
                return false;
            }

            var s = Stacks;
            if (s[5].Count == 0)
            {
                if (s[3].Add(basket))
                {
                    return true;
                }

                if (s[2].Add(basket))
                {
                    return true;
                }
            }
            if (s[4].Count == 0)
            {
                if (s[1].Add(basket))
                {
                    return true;
                }

                if (s[0].Add(basket))
                {
                    return true;
                }
            }
            if (s[2].Count == 0 && s[3].Count == 0 && s[0].Count < 3 && s[1].Count < 3)
            {
                if (s[5].Add(basket))
                {
                    return true;
                }
            }

            if (s[0].Count == 0 && s[1].Count == 0)
            {
                if (s[4].Add(basket))
                {
                    return true;
                }
            }

            return false;
        }
    }

    internal sealed class OvenPlan
    {
        internal List<OvenBatch> Batches = new List<OvenBatch>();
        internal List<OvenPlannedBasket> Unassigned = new List<OvenPlannedBasket>();
        internal string Notice;
        internal int PlannedCount
        {
            get
            {
                return Batches.Sum(batch => batch.Stacks.Sum(stack => stack.Planned.Count));
            }
        }
    }

    internal sealed class OvenPlanningData
    {
        internal LiveProductionData Production;
        internal OvenInventory Inventory;
        internal OvenPlan Plan;
    }
}
