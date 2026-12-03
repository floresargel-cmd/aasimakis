using System;
using System.Data;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf.Infrastructure.Data
{
    internal sealed class DestinationChangeStore
    {
        internal const string SchemaSql = @"IF OBJECT_ID('dbo.WpfDestinationChangeState','U') IS NULL
 CREATE TABLE dbo.WpfDestinationChangeState(
 PressNumber int NOT NULL PRIMARY KEY, BasketId int NOT NULL, BasketNumber int NOT NULL,
 FillGeneration int NOT NULL, ItemKey varchar(80) NOT NULL, Destination varchar(10) NOT NULL,
 Held bit NOT NULL, StartConfirmed bit NOT NULL DEFAULT(0), UpdatedAtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
IF COL_LENGTH('dbo.WpfDestinationChangeState','StartConfirmed') IS NULL
 ALTER TABLE dbo.WpfDestinationChangeState ADD StartConfirmed bit NOT NULL DEFAULT(0);";
        private readonly string _source, _crane;
        private readonly OperatorSession _user;
        private readonly ISqlUnitOfWork _unitOfWork;

        internal DestinationChangeStore(string source, string crane, OperatorSession user, ISqlUnitOfWork unitOfWork = null)
        {
            var main = new SqlConnectionStringBuilder(source);
            var inventory = new SqlConnectionStringBuilder(crane);
            if (!string.Equals(main.DataSource, inventory.DataSource, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Destination interlock requires main and crane databases on the same server.");
            }
            _source = source;
            _crane = "[" + inventory.InitialCatalog.Replace("]", "]]") + "].dbo.";
            _user = user;
            _unitOfWork = unitOfWork ?? SqlUnitOfWork.Default;
        }

        private static SqlCommand Command(SqlConnection connection, SqlTransaction transaction, string sql, int press)
        {
            var command = new SqlCommand(sql, connection, transaction) { CommandTimeout = 10 };
            command.Parameters.Add("@press", SqlDbType.Int).Value = press;
            return command;
        }

        // Read-only polling avoids repeatedly loading DXFs/layouts while the operator changes a basket.
        internal async Task<bool> HasReleaseEvidenceAsync(int press, CancellationToken token)
        {
            if ((press != 1 && press != 2) || _user == null)
            {
                return false;
            }
            using (var connection = new SqlConnection(_source))
            {
                await connection.OpenAsync(token).ConfigureAwait(false);
                using (var command = new SqlCommand(@"IF OBJECT_ID('dbo.WpfDestinationChangeState','U') IS NULL SELECT 0;
ELSE EXEC sys.sp_executesql N'SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.WpfDestinationChangeState s WHERE s.PressNumber=@p AND
 (s.Held=0 OR ((SELECT COUNT(*) FROM " + _crane.Replace("'", "''") + @"positions p JOIN " + _crane.Replace("'", "''") + @"baskets b ON b.pid=p.basketTableId WHERE p.posNumber=@pos AND b.type=1)=1
 AND EXISTS(SELECT 1 FROM " + _crane.Replace("'", "''") + @"positions p JOIN " + _crane.Replace("'", "''") + @"baskets b ON b.pid=p.basketTableId WHERE p.posNumber=@pos AND b.type=1 AND b.pid<>s.BasketId AND p.locked=1 AND p.targetNumber=0 AND p.targetIndex=0))))
 THEN 1 ELSE 0 END',N'@p int,@pos int',@press,@position;", connection) { CommandTimeout = 5 })
                {
                    command.Parameters.Add("@press", SqlDbType.Int).Value = press;
                    command.Parameters.Add("@position", SqlDbType.Int).Value = press == 1 ? 900 : 910;
                    return Convert.ToInt32(await command.ExecuteScalarAsync(token).ConfigureAwait(false)) == 1;
                }
            }
        }

        internal static ProductionOrder StartedOrder(LiveProductionData data, bool startingOrder = false)
        {
            if (startingOrder) { return data.Orders.FirstOrDefault(order => order.Remaining > 0); }
            string active = data.PreviewContext.CurrentJob?.Trim();
            if (string.IsNullOrEmpty(active)) { return null; }
            // The active saw order may already be On press or outside the visible queue limit.
            return data.Orders.FirstOrDefault(order => string.Equals(order.So?.Trim(), active, StringComparison.OrdinalIgnoreCase))
                ?? new ProductionOrder { So = active, Press = data.PreviewContext.Press, Required = 1 };

        }

        internal async Task<DestinationChangeStatus> EvaluateAsync(int press, LiveProductionData data, CancellationToken token, bool startingOrder = false)
        {
            if (press != 1 && press != 2 || data == null || data.HasPreviewEdits || data.PreviewContext == null || data.PreviewContext.Press != press
                || DateTime.Now - data.RefreshedAt > TimeSpan.FromSeconds(30) || data.RefreshedAt > DateTime.Now.AddSeconds(5))
            {
                throw new InvalidDataException("Destination interlock requires fresh, unedited live production data for this press.");
            }
            if (_user == null)
            {
                throw new UnauthorizedAccessException("Sign in before evaluating the destination interlock.");
            }
            var first = StartedOrder(data, startingOrder);
            if (first != null && first.Press != press)
            {
                throw new InvalidDataException("Destination interlock data belongs to another press.");
            }
            var routes = data.PreviewContext.Destinations;
            Func<string, string> route = so => { string value; return routes != null && routes.TryGetValue(DetackerRouting.ItemKey(so), out value) && !string.IsNullOrWhiteSpace(value) ? value : "Unknown"; };
            return await _unitOfWork.ExecuteAsync(_source, async (connection, transaction, cancellation) =>
            {
                await _user.RevalidateAsync(connection, transaction, cancellation).ConfigureAwait(false);
                using (var command = Command(connection, transaction,
                    "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource='ApexStackPlan.Wpf.DestinationChange',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000; IF @r<0 THROW 50001,'Destination interlock ownership unavailable',1; " + SchemaSql, press))
                {
                    try
                    {
                        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
                    }
                    catch (SqlException error) when (error.Number == 229 || error.Number == 262)
                    {
                        throw new InvalidDataException("Destination interlock storage is unavailable. Apply the supplied 001_BasketReadyReceipts.sql before publishing.");
                    }
                }
                if (first != null && first.Id <= 0)
                {
                    using (var command = Command(connection, transaction,
                        "SELECT CASE WHEN ISNULL((SELECT TOP(1) CONCAT(SONUM,'-',SOITEMNUM,'-',LOT) FROM [SAE01PRESS0" + press
                        + "].[apex].[dbo].[SAW_JOB] WHERE START_DT IS NOT NULL AND STOP_DT IS NULL ORDER BY START_DT DESC),'')=@so THEN 1 ELSE 0 END", press))
                    {
                        command.Parameters.Add("@so", SqlDbType.VarChar, 80).Value = first.So;
                        if (Convert.ToInt32(await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false)) != 1)
                        {
                            throw new EditConflictException("The active saw order changed during destination checking. Refresh production.");
                        }
                    }
                }
                if (first != null && first.Id > 0)
                {
                    using (var command = Command(connection, transaction,
                        "SELECT COUNT(*) FROM dbo.epicsProduction2 WITH(UPDLOCK,HOLDLOCK) WHERE tid=@id AND pressNum=@press AND status=0 AND LTRIM(RTRIM(soNum))=@so AND productionOrder=@sequence"
                        + " AND ISNULL((SELECT SUM(total_pcs) FROM dbo.LayerSummary WITH(HOLDLOCK) WHERE sonum=@so),0)=@recorded"
                        + (first.QueueSource == null ? "" : " AND ISNULL(totalQuantity,0)=@total AND ISNULL(quantityInBaskets,0)=@stacked"), press))
                    {
                        command.Parameters.Add("@id", SqlDbType.Int).Value = first.Id;
                        command.Parameters.Add("@so", SqlDbType.VarChar, 80).Value = first.So;
                        command.Parameters.Add("@sequence", SqlDbType.Int).Value = first.Sequence;
                        command.Parameters.Add("@recorded", SqlDbType.Int).Value = first.Stacked;
                        if (first.QueueSource != null)
                        {
                            command.Parameters.Add("@total", SqlDbType.Int).Value = first.QueueSource.Total;
                            command.Parameters.Add("@stacked", SqlDbType.Int).Value = first.QueueSource.InBaskets;
                        }
                        if (Convert.ToInt32(await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false)) != 1)
                        {
                            throw new EditConflictException("Production changed during destination checking. Refresh before publishing.");
                        }
                    }
                }
                int basketId = 0, number = 0, generation = 0, count = 0;
                bool stable = false;
                using (var command = Command(connection, transaction,
                    "SELECT b.pid,b.number,b.secFilled,p.locked,p.targetNumber,p.targetIndex FROM " + _crane + "positions p WITH(UPDLOCK,HOLDLOCK) JOIN " + _crane
                    + "baskets b WITH(UPDLOCK,HOLDLOCK) ON b.pid=p.basketTableId WHERE p.posNumber=@position AND b.type=1", press))
                {
                    command.Parameters.Add("@position", SqlDbType.Int).Value = press == 1 ? 900 : 910;
                    using (var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
                        {
                            count++;
                            basketId = Convert.ToInt32(reader[0]);
                            number = Convert.ToInt32(reader[1]);
                            generation = Convert.ToInt32(reader[2]);
                            stable = Convert.ToInt32(reader[3]) == 1 && Convert.ToInt32(reader[4]) == 0 && Convert.ToInt32(reader[5]) == 0;
                        }
                    }
                }
                stable &= count == 1;
                DestinationChangeState state = null;
                using (var command = Command(connection, transaction, "SELECT BasketId,BasketNumber,FillGeneration,ItemKey,Destination,Held,StartConfirmed FROM dbo.WpfDestinationChangeState WITH(UPDLOCK,HOLDLOCK) WHERE PressNumber=@press", press))
                using (var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(cancellation).ConfigureAwait(false))
                    {
                        state = new DestinationChangeState { BasketId = reader.GetInt32(0), BasketNumber = reader.GetInt32(1), FillGeneration = reader.GetInt32(2), Item = reader.GetString(3), Destination = reader.GetString(4), Held = reader.GetBoolean(5), StartConfirmed = reader.GetBoolean(6) };
                    }
                }
                bool exists = state != null;
                if (state == null)
                {
                    if (!stable)
                    {
                        return new DestinationChangeStatus { Blocked = true, Message = "Publishing blocked: physical basket identity is unavailable or moving." };
                    }
                    var recorded = data.RecordedBaskets.Baskets.FirstOrDefault(b => b.Number == number);
                    var profile = recorded?.Profiles.LastOrDefault(p => p.Quantity > 0);
                    string so = profile?.So ?? first?.So ?? "";
                    state = new DestinationChangeState { BasketId = basketId, BasketNumber = number, FillGeneration = generation, Item = DestinationChangeHold.ItemIdentity(so), Destination = route(so) };
                }
                var status = DestinationChangeHold.Evaluate(state, basketId, number, generation, stable,
                    DestinationChangeHold.ItemIdentity(first?.So), first == null ? state.Destination : route(first.So), first != null);
                using (var command = Command(connection, transaction, exists
                    ? "UPDATE dbo.WpfDestinationChangeState SET BasketId=@basket,BasketNumber=@number,FillGeneration=@generation,ItemKey=@item,Destination=@destination,Held=@held,StartConfirmed=@confirmed,UpdatedAtUtc=SYSUTCDATETIME() WHERE PressNumber=@press"
                    : "INSERT dbo.WpfDestinationChangeState(PressNumber,BasketId,BasketNumber,FillGeneration,ItemKey,Destination,Held,StartConfirmed) VALUES(@press,@basket,@number,@generation,@item,@destination,@held,@confirmed)", press))
                {
                    command.Parameters.Add("@basket", SqlDbType.Int).Value = state.BasketId;
                    command.Parameters.Add("@number", SqlDbType.Int).Value = state.BasketNumber;
                    command.Parameters.Add("@generation", SqlDbType.Int).Value = state.FillGeneration;
                    command.Parameters.Add("@item", SqlDbType.VarChar, 80).Value = state.Item;
                    command.Parameters.Add("@destination", SqlDbType.VarChar, 10).Value = state.Destination;
                    command.Parameters.Add("@held", SqlDbType.Bit).Value = state.Held;
                    command.Parameters.Add("@confirmed", SqlDbType.Bit).Value = state.StartConfirmed;
                    await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
                }
                return status;
            }, token).ConfigureAwait(false);
        }

        internal static BasketSnapshot[] PublishableBaskets(LiveProductionData data)
        {
            var baskets = data.Future.Plan.Baskets.Take(2).ToArray();
            if (baskets.Length < 2)
            {
                return baskets;
            }
            return baskets[1].Profiles.Where(p => p.DrawnPieces > 0).All(p => DetackerRouting.CanShare(baskets[0], p.So, data.PreviewContext.Destinations))
                ? baskets : baskets.Take(1).ToArray();
        }

        internal static BasketSnapshot ReadyPlan(LiveProductionData data, DestinationChangeStatus status, BasketSnapshot fallback)
        {
            if (status?.RequiredBasketNumber <= 0 || status == null)
            {
                return fallback;
            }
            var recorded = data.RecordedBaskets.Baskets.FirstOrDefault(b => b.Number == status.RequiredBasketNumber);
            if (recorded == null)
            {
                throw new InvalidDataException("The held basket's recorded contents are unavailable. Refresh and inspect the physical basket before confirming Ready.");
            }
            return new BasketSnapshot
            {
                Number = recorded.Number,
                ReportedBasketId = recorded.Number,
                SourceBasketId = recorded.Number,
                IsPlanned = true,
                PlanSequence = 1,
                Profiles = recorded.Profiles.Select(p => p.CopyForLayout()).ToList(),
                LayoutLayers = recorded.LayoutLayers,
                LayoutRules = recorded.LayoutRules,
                WeightKg = recorded.WeightKg,
                WeightAvailable = recorded.WeightAvailable
            };
        }

        internal static async Task DemandNoHoldAsync(SqlConnection connection, SqlTransaction transaction, int press, CancellationToken token, string nextSo = null)
        {
            using (var command = Command(connection, transaction,
                "IF OBJECT_ID('dbo.WpfDestinationChangeState','U') IS NOT NULL EXEC sys.sp_executesql N'SELECT COUNT(*) FROM dbo.WpfDestinationChangeState WITH(UPDLOCK,HOLDLOCK) WHERE PressNumber=@p AND Held=1',N'@p int',@press; ELSE SELECT 0", press))
            {
                if (Convert.ToInt32(await command.ExecuteScalarAsync(token).ConfigureAwait(false)) > 0)
                {
                    throw new InvalidDataException("Destination change: starting the next order is blocked until a different stationary physical basket has been detected automatically.");
                }
            }
            if (nextSo == null)
            {
                return;
            }
            string item = null, destination = null;
            using (var command = Command(connection, transaction,
                "IF OBJECT_ID('dbo.WpfDestinationChangeState','U') IS NOT NULL EXEC sys.sp_executesql N'SELECT ItemKey,Destination FROM dbo.WpfDestinationChangeState WITH(UPDLOCK,HOLDLOCK) WHERE PressNumber=@p',N'@p int',@press", press))
            using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                if (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    item = reader.GetString(0);
                    destination = reader.GetString(1);
                }
            }
            if (item == null || item.Length == 0 || item == DestinationChangeHold.ItemIdentity(nextSo))
            {
                return;
            }
            string key = DetackerRouting.ItemKey(nextSo), nextRoute = "Unknown";
            var parts = key.Split('-');
            if (parts.Length == 2)
            {
                using (var command = Command(connection, transaction, @"SELECT s.StdPract,s.CustShip,
 CASE WHEN COUNT(r.CurrentFinCode)=COUNT(*) AND MIN(LTRIM(RTRIM(r.CurrentFinCode)))=MAX(LTRIM(RTRIM(r.CurrentFinCode))) THEN MIN(LTRIM(RTRIM(r.CurrentFinCode))) END
 FROM Epics.foy.SOItem s LEFT JOIN Epics.foy.RackDetail r ON r.SONum=s.SONum AND r.SOItemNum=s.SOItemNum AND r.Pc<>0
 WHERE s.SONum=@so AND s.SOItemNum=@item GROUP BY s.StdPract,s.CustShip", press))
                {
                    command.Parameters.Add("@so", SqlDbType.Int).Value = int.Parse(parts[0]);
                    command.Parameters.Add("@item", SqlDbType.Int).Value = int.Parse(parts[1]);
                    using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            nextRoute = DetackerRouting.Destination(reader.IsDBNull(0) ? null : Convert.ToString(reader[0]), reader.IsDBNull(1) ? null : Convert.ToString(reader[1]), reader.IsDBNull(2) ? null : Convert.ToString(reader[2]));
                            if (await reader.ReadAsync(token).ConfigureAwait(false))
                            {
                                nextRoute = "Unknown";
                            }
                        }
                    }
                }
            }
            if (destination == "Unknown" || nextRoute == "Unknown")
            {
                throw new InvalidDataException("Destination information is unavailable. Refresh the order's destination before starting it.");
            }
            if (!DestinationChangeHold.SameRoute(item, destination, DestinationChangeHold.ItemIdentity(nextSo), nextRoute))
            {
                throw new InvalidDataException("Destination change: replace the physical basket and wait for automatic verification before starting this order.");
            }
        }

        internal static async Task ValidateReadyAsync(SqlConnection connection, SqlTransaction transaction, BasketOperationRequest request)
        {
            if (!request.Complete)
            {
                return;
            }
            int id = 0, number = 0, generation = 0;
            using (var command = Command(connection, transaction,
                "IF OBJECT_ID('dbo.WpfDestinationChangeState','U') IS NOT NULL EXEC sys.sp_executesql N'SELECT BasketId,BasketNumber,FillGeneration FROM dbo.WpfDestinationChangeState WITH(UPDLOCK,HOLDLOCK) WHERE PressNumber=@p AND Held=1',N'@p int',@press", request.Snapshot.Press))
            using (var reader = await command.ExecuteReaderAsync().ConfigureAwait(false))
            {
                if (!await reader.ReadAsync().ConfigureAwait(false))
                {
                    return;
                }
                id = reader.GetInt32(0);
                number = reader.GetInt32(1);
                generation = reader.GetInt32(2);
            }
            if (request.Snapshot.Basket.Id != id || request.Snapshot.Basket.FillGeneration != generation)
            {
                throw new InvalidDataException("During a destination hold, optional Ready saves must refer to the held physical basket load, not another basket.");
            }
            foreach (var row in request.Quantities.Where(q => q.QuantityToAdd > 0))
            {
                using (var command = Command(connection, transaction,
                    "SELECT COUNT(*) FROM dbo.LayerSummary WITH(UPDLOCK,HOLDLOCK) WHERE pressnum=@press AND basket_id=@number AND LTRIM(RTRIM(sonum))=@so AND dienumber=@die AND total_pcs>0", request.Snapshot.Press))
                {
                    command.Parameters.Add("@number", SqlDbType.Int).Value = number;
                    command.Parameters.Add("@so", SqlDbType.VarChar, 80).Value = row.So;
                    command.Parameters.Add("@die", SqlDbType.Int).Value = row.Die;
                    if (Convert.ToInt32(await command.ExecuteScalarAsync().ConfigureAwait(false)) == 0)
                    {
                        throw new InvalidDataException("Destination hold: Ready quantities must belong to profiles recorded in the held basket, not the next order.");
                    }
                }
            }
        }
    }

    internal sealed class DestinationChangeBlockedException : Exception
    {
        internal DestinationChangeBlockedException(string message) : base(message) { }
    }
}
