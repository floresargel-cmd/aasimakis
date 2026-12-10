using System;
using System.Security.Cryptography;
using System.Text;

namespace ApexStackPlan.Wpf
{
    internal sealed class DestinationChangeState
    {
        internal int BasketId, BasketNumber, FillGeneration;
        internal string Item = "", Destination = "Unknown";
        internal bool Held, StartConfirmed;
        internal bool PlanBased;
    }

    internal sealed class DestinationChangeStatus
    {
        internal bool Blocked;
        internal int RequiredBasketNumber;
        internal string Message = "", PromptKey = "";
    }

    internal static class DestinationChangeHold
    {
        internal static DestinationChangeStatus EvaluatePlan(DestinationChangeState state, int basketNumber,
            string recordedItem, string recordedRoute, string nextItem, string nextRoute, bool orderStarted)
        {
            // Future basket sequence numbers are not recorded basket identities.
            // Moving to a new/unassigned plan releases holds belonging to the previous plan.
            if (basketNumber <= 0 || state.BasketNumber != basketNumber)
            {
                state.Held = state.StartConfirmed = false;
                state.Item = recordedItem;
                state.Destination = recordedRoute;
            }
            state.PlanBased = true;
            state.BasketId = state.FillGeneration = 0;
            state.BasketNumber = Math.Max(0, basketNumber);
            if (state.Held && !state.StartConfirmed) { state.Held = false; }
            if (state.Item.Length == 0 && orderStarted)
            {
                state.Item = nextItem;
                state.Destination = nextRoute;
            }
            if (orderStarted && (nextRoute == "Unknown" || (state.Item != nextItem && state.Destination == "Unknown")))
            {
                return new DestinationChangeStatus { Blocked = true,
                    Message = "Publishing blocked: destination information for the current stacking plan is unavailable. Refresh the order's destination data." };
            }
            if (basketNumber > 0 && !state.Held && orderStarted && state.Item != nextItem && state.Destination != nextRoute)
            {
                state.Held = state.StartConfirmed = true;
            }
            if (state.Held)
            {
                return new DestinationChangeStatus { Blocked = true, RequiredBasketNumber = basketNumber,
                    PromptKey = "plan/" + basketNumber,
                    Message = "DESTINATION CHANGE - NEXT ORDER BLOCKED. Current stacking-plan basket " + basketNumber
                        + " (" + state.Destination + ") cannot include the next destination. Start a new basket in the stacking plan. "
                        + "The hold clears when a fresh stacking plan no longer continues this basket. Closing this message does not release the hold." };
            }
            if (orderStarted)
            {
                state.Item = nextItem;
                state.Destination = nextRoute;
            }
            return new DestinationChangeStatus();
        }
        internal static string ItemIdentity(string so)
        {
            string key = DetackerRouting.ItemKey(so);
            if (key.Length > 0 || string.IsNullOrWhiteSpace(so))
            {
                return key;
            }
            using (var hash = SHA256.Create())
            {
                return "RAW:" + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(so.Trim().ToUpperInvariant()))).Replace("-", "");
            }
        }

        internal static bool SameRoute(string item, string route, string nextItem, string nextRoute)
        {
            return route != "Unknown" && nextRoute != "Unknown" ? route == nextRoute
                : !string.IsNullOrEmpty(item) && item == nextItem;
        }

    }
}
