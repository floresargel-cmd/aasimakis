using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal sealed class OvenPlanningRepository
    {
        private readonly LiveProductionRepository production;
        private readonly OvenInventoryRepository inventory;
        private readonly int press;
        private readonly int[] positions;
        internal OvenPlanningRepository(ProductionConnectionSettings settings, int press)
        {
            this.press = press;
            positions = settings.OvenPositionsForPress(press);
            production = new LiveProductionRepository(settings);
            inventory = new OvenInventoryRepository(settings.TemperConnectionString);
        }
        internal async Task<OvenPlanningData> LoadAsync(CancellationToken token)
        {
            var live = await production.LoadAsync(press, token);
            OvenInventory occupied;
            try
            {
                occupied = await inventory.LoadAsync(positions, token);
            }
            catch (Exception error) when (error is SqlException || error is InvalidDataException)
            {
                occupied = new OvenInventory
                {
                    Known = false,
                    Positions = positions,
                    CapturedUtc = DateTime.UtcNow,
                    Notice = "Entrance occupancy is unavailable. Current entrance placement is disabled; future batches assume an empty entrance."
                };
            }
            token.ThrowIfCancellationRequested();
            return new OvenPlanningData { Production = live, Inventory = occupied, Plan = OvenPlanningEngine.Build(live.Future.Plan, live.Orders, live.PreviewContext?.Layers, occupied) };
        }
    }
}
