using System;
using System.Security.Cryptography;
using System.Text;

namespace ApexStackPlan.Wpf
{
    internal sealed class DestinationChangeState
    {
        internal int BasketId, BasketNumber, FillGeneration;
        internal string Item = "", Destination = "Unknown";
        internal bool Held;
    }

    internal sealed class DestinationChangeStatus
    {
        internal bool Blocked;
        internal int RequiredBasketNumber;
        internal string Message = "", PromptKey = "";
    }

    internal static class DestinationChangeHold
    {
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

        internal static DestinationChangeStatus Evaluate(DestinationChangeState state, int basketId, int basketNumber,
            int generation, bool stable, string nextItem, string nextRoute)
        {
            if (state.Item.Length == 0 && !state.Held)
            {
                state.Item = nextItem;
                state.Destination = nextRoute;
            }
            if (!string.IsNullOrEmpty(nextItem) && !SameRoute(state.Item, state.Destination, nextItem, nextRoute))
            {
                state.Held = true;
            }
            if (state.Held)
            {
                if (!stable || basketId <= 0 || basketId == state.BasketId)
                {
                    return new DestinationChangeStatus
                    {
                        Blocked = true,
                        RequiredBasketNumber = state.BasketNumber,
                        PromptKey = state.BasketId + "/" + state.FillGeneration,
                        Message = "DESTINATION CHANGE - NEXT ORDER BLOCKED. Basket " + state.BasketNumber + " (" + state.Destination
                            + ") to " + nextRoute + ". Change the physical basket. "
                            + "The next order stays blocked until a different stationary basket is detected at this press. Closing this message does not release the hold."
                    };
                }
                state.Held = false;
                state.Item = nextItem;
                state.Destination = nextRoute;
            }
            if (!stable || basketId <= 0)
            {
                return new DestinationChangeStatus { Blocked = true, Message = "Publishing blocked: a single stationary physical basket could not be verified at this press's stacker." };
            }
            if (string.IsNullOrEmpty(nextItem) && basketId != state.BasketId)
            {
                // A verified new basket starts a fresh routing baseline when no order is pending.
                state.Item = "";
                state.Destination = "Unknown";
            }
            state.BasketId = basketId;
            state.BasketNumber = basketNumber;
            state.FillGeneration = generation;
            if (!string.IsNullOrEmpty(nextItem))
            {
                state.Item = nextItem;
                state.Destination = nextRoute;
            }
            return new DestinationChangeStatus();
        }
    }
}
