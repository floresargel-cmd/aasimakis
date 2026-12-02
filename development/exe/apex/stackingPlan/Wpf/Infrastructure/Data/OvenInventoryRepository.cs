using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal sealed class OvenInventoryRepository
    {
        private readonly string source;
        internal OvenInventoryRepository(string source)
        {
            this.source = new SqlConnectionStringBuilder(source) { ApplicationIntent = ApplicationIntent.ReadOnly, ApplicationName = "ApexStackPlan.Wpf.Ovens" }.ConnectionString;
        }
        internal async Task<OvenInventory> LoadAsync(int[] positions, CancellationToken token)
        {
            if (positions == null || positions.Length != 6 || positions.Any(value => value <= 0) || positions.Distinct().Count() != 6)
            {
                throw new InvalidDataException("Oven planning requires six distinct positive position numbers.");
            }

            var result = new OvenInventory { Positions = (int[])positions.Clone(), CapturedUtc = DateTime.UtcNow };
            var found = new HashSet<int>();
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync(token);
                using (var command = new SqlCommand("SELECT p.pid,p.posNumber,p.posIndex,p.basketTableId,b.number,p.description FROM dbo.positions p LEFT JOIN dbo.baskets b ON b.pid=p.basketTableId WHERE p.posNumber IN(@p0,@p1,@p2,@p3,@p4,@p5) ORDER BY p.posNumber,p.posIndex,p.pid", connection) { CommandTimeout = 8 })
                {
                    for (int i = 0; i < 6; i++)
                    {
                        command.Parameters.Add("@p" + i, SqlDbType.Int).Value = positions[i];
                    }

                    using (var reader = await command.ExecuteReaderAsync(token))
                    {
                        while (await reader.ReadAsync(token))
                        {
                            int position = Convert.ToInt32(reader.GetValue(1));
                            int stack = Array.IndexOf(positions, position) + 1;
                            found.Add(position);
                            int id = reader.IsDBNull(3) ? 0 : Convert.ToInt32(reader.GetValue(3));
                            if (id != 0)
                            {
                                result.Baskets.Add(new OvenOccupiedBasket
                                {
                                    PositionId = Convert.ToInt32(reader.GetValue(0)),
                                    Stack = stack,
                                    PositionIndex = reader.IsDBNull(2) ? 0 : Convert.ToInt32(reader.GetValue(2)),
                                    BasketId = id,
                                    Number = reader.IsDBNull(4) ? 0 : Convert.ToInt32(reader.GetValue(4)),
                                    Location = Convert.ToString(reader.GetValue(5)).Trim()
                                });
                            }
                        }
                    }
                }
            }
            result.Known = found.Count == 6;
            if (!result.Known)
            {
                result.Notice = "Entrance position mapping is incomplete. Missing: " + string.Join(", ", positions.Where(position => !found.Contains(position))) + ". Future batches assume an empty entrance.";
            }

            return result;
        }
    }
}
