using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ApexStackPlan.Wpf.Infrastructure.Data;

namespace ApexStackPlan.Wpf
{
    internal sealed class BasketOperationsStore
    {
        private readonly ISqlUnitOfWork _unitOfWork;
        private readonly string source;
        private readonly OperatorSession user;
        private readonly string cranePrefix;
        internal BasketOperationsStore(string mainConnectionString, string craneConnectionString, OperatorSession user, ISqlUnitOfWork unitOfWork = null)
        {
            _unitOfWork = unitOfWork ?? SqlUnitOfWork.Default;
            var main = new SqlConnectionStringBuilder(mainConnectionString) { ApplicationIntent = ApplicationIntent.ReadWrite, ApplicationName = "ApexStackPlan.Wpf.BasketOperations" };
            var crane = new SqlConnectionStringBuilder(craneConnectionString);
            if (!string.Equals(main.DataSource, crane.DataSource, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Basket operations require the configured main and crane databases on the same SQL Server for transactional location checks.");
            }

            source = main.ConnectionString;
            this.user = user;
            cranePrefix = "[" + crane.InitialCatalog.Replace("]", "]]") + "].dbo.";
        }
        private static SqlCommand Command(SqlConnection connection, SqlTransaction transaction, string sql)
        {
            return new SqlCommand(sql, connection, transaction) { CommandTimeout = 10 };
        }
        private static int Int(SqlDataReader reader, int column)
        {
            return reader.IsDBNull(column) ? 0 : Convert.ToInt32(reader.GetValue(column), CultureInfo.InvariantCulture);
        }
        private static void Parameter(SqlCommand command, string name, int value)
        {
            command.Parameters.Add(name, SqlDbType.Int).Value = value;
        }
        private async Task<List<BasketInventoryItem>> Inventory(SqlConnection connection, SqlTransaction transaction, bool locked, int id = 0)
        {
            string hint = locked ? " WITH(UPDLOCK,HOLDLOCK)" : "";
            using (var command = Command(connection, transaction, "SELECT b.pid,b.number,b.type,b.secFilled,p.pid,p.posNumber,p.posIndex,p.description,p.locked,p.targetNumber,p.targetIndex FROM "
                + cranePrefix + "baskets b" + hint + " LEFT JOIN " + cranePrefix + "positions p" + hint + " ON p.basketTableId=b.pid WHERE b.type=1 AND (@id=0 OR b.pid=@id) ORDER BY b.number,p.pid"))
            {
                Parameter(command, "@id", id);
                var rows = new List<BasketInventoryItem>();
                using (var reader = await command.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        rows.Add(new BasketInventoryItem
                        {
                            Id = Int(reader, 0),
                            Number = Int(reader, 1),
                            Type = Int(reader, 2),
                            FillGeneration = Int(reader, 3),
                            PositionId = Int(reader, 4),
                            PositionNumber = Int(reader, 5),
                            PositionIndex = Int(reader, 6),
                            Location = Convert.ToString(reader.GetValue(7)).Trim(),
                            Locked = Int(reader, 8),
                            TargetNumber = Int(reader, 9),
                            TargetIndex = Int(reader, 10)
                        });
                    }
                }

                return rows;
            }
        }
        internal async Task<List<BasketInventoryItem>> LoadInventoryAsync()
        {
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                return await Inventory(connection, null, false);
            }
        }
        internal async Task<Dictionary<int, List<BasketLayerSettings>>> LoadSavedHardwareAsync(IEnumerable<int> basketNumbers)
        {
            var numbers = basketNumbers.Where(number => number > 0).Distinct().ToArray();
            var result = new Dictionary<int, List<BasketLayerSettings>>();
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                for (int offset = 0; offset < numbers.Length; offset += 1000)
                {
                    var batch = numbers.Skip(offset).Take(1000).ToArray();
                    using (var command = Command(connection, null, "SELECT b.number,s.layer,s.inComb,s.sp1,s.sp2,s.sp3,s.sp4,s.sp5,s.sp6,s.sp7,s.sp8 FROM dbo.basketSpacers s JOIN " + cranePrefix + "baskets b ON b.pid=s.basket WHERE b.number IN("
                        + string.Join(",", batch.Select((number, i) => "@b" + i)) + ") ORDER BY b.number,s.layer,s.tid"))
                    {
                        for (int i = 0; i < batch.Length; i++)
                        {
                            Parameter(command, "@b" + i, batch[i]);
                        }

                        using (var reader = await command.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                int number = Int(reader, 0);
                                List<BasketLayerSettings> rows;
                                if (!result.TryGetValue(number, out rows))
                                {
                                    result[number] = rows = new List<BasketLayerSettings>();
                                }

                                rows.Add(BasketLayerSettings.Create(Int(reader, 1), Int(reader, 2) != 0, Enumerable.Range(3, 8).Select(i => Int(reader, i) != 0).ToArray()));
                            }
                        }
                    }
                }
            }
            foreach (var pair in result)
            {
                if (pair.Value.Any(row => row.Layer < 1 || row.Layer > 20 || !row.Active) || pair.Value.Select(row => row.Layer).Distinct().Count() != pair.Value.Count)
                {
                    throw new EditConflictException("Saved basket hardware rows are invalid or duplicated.");
                }
            }

            return result;
        }
        private static async Task<List<BasketLayerSettings>> ReadSpacers(SqlConnection connection, SqlTransaction transaction, int basket, bool locked)
        {
            var rows = new List<BasketLayerSettings>();
            using (var command = Command(connection, transaction, "SELECT layer,inComb,sp1,sp2,sp3,sp4,sp5,sp6,sp7,sp8 FROM dbo.basketSpacers" + (locked ? " WITH(UPDLOCK,HOLDLOCK)" : "") + " WHERE basket=@basket ORDER BY layer,tid"))
            {
                Parameter(command, "@basket", basket);
                using (var reader = await command.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        rows.Add(BasketLayerSettings.Create(Int(reader, 0), Int(reader, 1) != 0,
                    Enumerable.Range(2, 8).Select(i => Int(reader, i) != 0).ToArray()));
                    }
                }
            }
            if (rows.Any(row => row.Layer < 1 || row.Layer > 20 || !row.Active) || rows.Select(row => row.Layer).Distinct().Count() != rows.Count)
            {
                throw new EditConflictException("The saved basket spacer rows are invalid or duplicated. Nothing was changed.");
            }

            return rows;
        }
        private static async Task<string> LoadSignature(SqlConnection connection, SqlTransaction transaction, int basketNumber, int press, bool locked)
        {
            using (var command = Command(connection, transaction, "IF OBJECT_ID('dbo.LayerSummary') IS NULL SELECT CONVERT(varchar(30),'no-layer-history') ELSE SELECT CONCAT(ISNULL(MAX(id),0),':',COUNT_BIG(*)) FROM dbo.LayerSummary"
                + (locked ? " WITH(HOLDLOCK)" : "") + " WHERE basket_id=@basket AND pressnum=@press"))
            {
                Parameter(command, "@basket", basketNumber);
                Parameter(command, "@press", press);
                return Convert.ToString(await command.ExecuteScalarAsync());
            }
        }
        private static async Task<QueueProductionRow> ReadOrder(SqlConnection connection, SqlTransaction transaction, ProductionOrder expected, bool locked)
        {
            using (var command = Command(connection, transaction, "SELECT tid,soNum,die,pressNum,status,quantityInBaskets,totalQuantity,length,linearDencity,doubleLength,isVirtual FROM dbo.epicsProduction2"
                + (locked ? " WITH(UPDLOCK,HOLDLOCK)" : "") + " WHERE tid=@id"))
            {
                Parameter(command, "@id", expected.Id);
                using (var reader = await command.ExecuteReaderAsync())
                {
                    if (!await reader.ReadAsync())
                    {
                        throw new EditConflictException("A basket production order was removed. Reload the basket.");
                    }

                    var row = new QueueProductionRow
                    {
                        Id = Int(reader, 0),
                        So = Convert.ToString(reader.GetValue(1)).Trim(),
                        Die = Int(reader, 2),
                        Press = Int(reader, 3),
                        Status = Int(reader, 4),
                        InBaskets = Int(reader, 5),
                        Total = Int(reader, 6),
                        Length = Int(reader, 7),
                        Density = reader.IsDBNull(8) ? 0 : Convert.ToDouble(reader.GetValue(8)),
                        DoubleLengthCode = Int(reader, 9),
                        IsVirtual = Int(reader, 10) != 0
                    };
                    if (await reader.ReadAsync() || row.So != expected.So || row.Die != expected.Die || row.Press != expected.Press || (row.Status != 0 && row.Status != 1))
                    {
                        throw new EditConflictException("A basket production order changed identity, press or status. Reload before confirming.");
                    }

                    return row;
                }
            }
        }
        private static async Task<int> Multiplicity(SqlConnection connection, SqlTransaction transaction, int die, bool locked)
        {
            using (var command = Command(connection, transaction, "SELECT multiplicity FROM dbo.profileCode" + (locked ? " WITH(HOLDLOCK)" : "") + " WHERE die=@die"))
            {
                Parameter(command, "@die", die);
                int value = 1;
                using (var reader = await command.ExecuteReaderAsync())
                {
                    if (await reader.ReadAsync())
                    {
                        value = Math.Max(1, Int(reader, 0));
                        if (await reader.ReadAsync())
                        {
                            throw new EditConflictException("Profile settings are duplicated for die " + die + ".");
                        }
                    }
                }

                return value;
            }
        }
        internal async Task<List<ProductionOrder>> LoadReadyOrderReferencesAsync(int press)
        {
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = Command(connection, null, "SELECT tid,LTRIM(RTRIM(soNum)),die FROM dbo.epicsProduction2 WHERE pressNum=@press AND status IN(0,1)"))
                {
                    Parameter(command, "@press", press);
                    var result = new List<ProductionOrder>();
                    using (var reader = await command.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            result.Add(new ProductionOrder { Id = Int(reader, 0), So = Convert.ToString(reader[1]), Die = Int(reader, 2), Press = press });
                        }
                    }
                    return result;
                }
            }
        }

        internal async Task<BasketOperationSnapshot> LoadAsync(BasketInventoryItem selected, int press, BasketSnapshot plan, IReadOnlyList<ProductionOrder> orders)
        {
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                var matches = await Inventory(connection, null, false, selected.Id);
                if (matches.Count != 1)
                {
                    throw new EditConflictException("The selected basket is missing or has more than one location.");
                }

                var saved = await ReadSpacers(connection, null, selected.Id, false);
                var layers = new List<BasketLayerSettings>();
                bool useSaved = saved.Count > 0;
                for (int i = 1; i <= 20; i++)
                {
                    var existing = saved.FirstOrDefault(row => row.Layer == i);
                    var calculated = plan.LayoutLayers?.FirstOrDefault(row => row.Layer == i);
                    layers.Add(existing?.Copy() ?? BasketLayerSettings.Create(i, !useSaved && calculated?.Comb > 0,
                        !useSaved && calculated != null ? calculated.Spacers : new bool[8]));
                }
                var result = new BasketOperationSnapshot
                {
                    Press = press,
                    Basket = matches[0],
                    OriginalSpacerSignature = BasketLayerSettings.Describe(saved),
                    LoadSignature = await LoadSignature(connection, null, selected.Number, press, false),
                    Layers = layers,
                    Quantities = new List<BasketQuantityEntry>(),
                    CompletionAllowed = plan.IsPlanned && plan.PlanSequence == 1 && (plan.LayoutLayers?.Count ?? 0) <= 20
                };
                bool pendingAvailable;
                using (var command = Command(connection, null, "SELECT CASE WHEN OBJECT_ID('dbo.PEBaskets') IS NULL THEN 0 ELSE 1 END"))
                {
                    pendingAvailable = Convert.ToInt32(await command.ExecuteScalarAsync()) != 0;
                }

                result.PendingFeedAvailable = pendingAvailable;
                foreach (var group in plan.Profiles.Where(profile => profile.DrawnPieces > 0).GroupBy(profile => new { profile.So, profile.Die }))
                {
                    var candidates = orders.Where(order => order.So == group.Key.So && order.Die == group.Key.Die).ToArray();
                    var expected = candidates.Length == 1 ? candidates[0] : null;
                    if (expected == null || expected.Id <= 0)
                    {
                        result.UnresolvedOrders++;
                        continue;
                    }
                    var row = await ReadOrder(connection, null, expected, false);
                    int quantity = checked((int)group.Sum(profile => (long)profile.DrawnPieces));
                    string quantitySource = "Calculated layout";
                    if (pendingAvailable)
                    {
                        using (var command = Command(connection, null, "SELECT TOP(1) quantity FROM dbo.PEBaskets WHERE LTRIM(RTRIM(soNum))=@so AND processed=0 AND basketID=@basket ORDER BY tid"))
                        {
                            command.Parameters.Add("@so", SqlDbType.VarChar, 80).Value = row.So;
                            Parameter(command, "@basket", selected.Id);
                            var pending = await command.ExecuteScalarAsync();
                            if (pending != null && pending != DBNull.Value && Convert.ToInt32(pending) > 0)
                            {
                                quantity = Convert.ToInt32(pending);
                                quantitySource = "Pending production feed";
                            }
                        }
                    }

                    int multiplier = await Multiplicity(connection, null, row.Die, false);
                    result.Quantities.Add(new BasketQuantityEntry
                    {
                        ProductionId = row.Id,
                        So = row.So,
                        Die = row.Die,
                        AlreadyInBaskets = row.InBaskets,
                        QuantityToAdd = quantity,
                        Original = row,
                        Multiplicity = multiplier,
                        WeightPerPiece = FutureBasketScheduler.PieceWeight(row.Length, row.Density, false) / multiplier,
                        QuantitySource = quantitySource
                    });
                }
                return result;
            }
        }
        internal async Task<bool> SaveAsync(BasketOperationRequest request)
        {
            request.Validate();
            if (user == null)
            {
                throw new UnauthorizedAccessException("Sign in with Stacker permission before saving basket operations.");
            }

            return await _unitOfWork.ExecuteAsync(source, async (connection, transaction, cancellationToken) =>
            {
                var roles = await user.RevalidateAsync(connection, transaction, CancellationToken.None);
                OperatorSession.Require(roles, OperatorRole.Stacker);
                await DestinationChangeStore.ValidateReadyAsync(connection, transaction, request);
                string payload = null;
                if (request.Complete)
                {
                    await EnsureReceipts(connection, transaction);
                    payload = PayloadHash(request);
                    using (var command = ReceiptCommand(connection, transaction, "SELECT PayloadHash FROM dbo.WpfBasketReadyReceipts WITH(UPDLOCK,HOLDLOCK) WHERE PressNumber=@press AND BasketId=@basket AND FillGeneration=@generation", request))
                    {
                        var saved = await command.ExecuteScalarAsync();
                        if (saved != null && saved != DBNull.Value)
                        {
                            if (string.Equals(Convert.ToString(saved).Trim(), payload, StringComparison.Ordinal))
                            {
                                return false;
                            }
                            throw new EditConflictException("This physical basket load was already confirmed ready. Use production-counter editing for corrections; do not confirm the load again.");
                        }
                    }
                }
                var currentBasket = await Inventory(connection, transaction, true, request.Snapshot.Basket.Id);
                if (currentBasket.Count != 1 || currentBasket[0].Signature != request.Snapshot.Basket.Signature || currentBasket[0].Locked != 1 || currentBasket[0].TargetNumber != 0 || currentBasket[0].TargetIndex != 0)
                {
                    throw new EditConflictException("The basket moved, is locked, or has a pending move. Reload before saving.");
                }

                if ((request.Snapshot.Press == 1 && currentBasket[0].PositionNumber == 910) || (request.Snapshot.Press == 2 && currentBasket[0].PositionNumber == 900))
                {
                    throw new EditConflictException("The basket is assigned to the other press's stacker.");
                }

                if (request.Complete && currentBasket[0].PositionNumber != (request.Snapshot.Press == 1 ? 900 : 910))
                {
                    throw new EditConflictException("Ready confirmation requires the physical basket in this press's stacker. Other locations can save spacer settings only.");
                }

                if (await LoadSignature(connection, transaction, request.Snapshot.Basket.Number, request.Snapshot.Press, true) != request.Snapshot.LoadSignature)
                {
                    throw new EditConflictException("Recorded basket contents changed while the form was open. Reload before saving.");
                }

                string currentSpacers = BasketLayerSettings.Describe(await ReadSpacers(connection, transaction, currentBasket[0].Id, true));
                string desiredSpacers = BasketLayerSettings.Describe(request.Layers);
                if (currentSpacers != request.Snapshot.OriginalSpacerSignature && currentSpacers != desiredSpacers)
                {
                    throw new EditConflictException("Basket spacer settings changed in another session. Nothing was saved.");
                }

                var rows = new List<Tuple<BasketQuantityEntry, QueueProductionRow>>();
                if (request.Complete)
                {
                    foreach (var item in request.Quantities.Where(row => row.QuantityToAdd > 0).OrderBy(row => row.ProductionId))
                    {
                        var expected = new ProductionOrder { Id = item.Original.Id, So = item.Original.So, Die = item.Original.Die, Press = item.Original.Press };
                        var current = await ReadOrder(connection, transaction, expected, true);
                        if (current.Length != item.Original.Length || current.Density != item.Original.Density || current.DoubleLengthCode != item.Original.DoubleLengthCode || current.Status != item.Original.Status
                            || await Multiplicity(connection, transaction, current.Die, true) != item.Multiplicity)
                        {
                            throw new EditConflictException("Production settings changed after the basket was loaded. Reload before confirming.");
                        }

                        rows.Add(Tuple.Create(item, current));
                    }
                }

                if (rows.Any(row => row.Item2.InBaskets != row.Item1.Original.InBaskets))
                {
                    throw new EditConflictException("Production quantities changed after opening this basket. Nothing was saved.");
                }

                if (currentSpacers != desiredSpacers)
                {
                    using (var command = Command(connection, transaction, "DELETE dbo.basketSpacers WHERE basket=@basket"))
                    {
                        Parameter(command, "@basket", currentBasket[0].Id);
                        await command.ExecuteNonQueryAsync();
                    }
                    foreach (var layer in request.Layers.Where(row => row.Active).OrderBy(row => row.Layer))
                    {
                        using (var command = Command(connection, transaction,
                        "INSERT dbo.basketSpacers(basket,layer,inComb,sp1,sp2,sp3,sp4,sp5,sp6,sp7,sp8) VALUES(@basket,@layer,@comb,@s0,@s1,@s2,@s3,@s4,@s5,@s6,@s7)"))
                        {
                            Parameter(command, "@basket", currentBasket[0].Id);
                            Parameter(command, "@layer", layer.Layer);
                            Parameter(command, "@comb", layer.InComb ? 1 : 0);
                            var slots = layer.Slots;
                            for (int i = 0; i < 8; i++)
                            {
                                Parameter(command, "@s" + i, slots[i] ? 1 : 0);
                            }

                            await command.ExecuteNonQueryAsync();
                        }
                    }
                }
                foreach (var row in rows)
                {
                    using (var command = Command(connection, transaction, "UPDATE dbo.epicsProduction2 SET quantityInBaskets=@quantity WHERE tid=@id AND ISNULL(quantityInBaskets,0)=@before"))
                    {
                        Parameter(command, "@quantity", checked(row.Item1.Original.InBaskets + row.Item1.QuantityToAdd));
                        Parameter(command, "@id", row.Item1.ProductionId);
                        Parameter(command, "@before", row.Item1.Original.InBaskets);
                        if (await command.ExecuteNonQueryAsync() != 1)
                        {
                            throw new EditConflictException("A basket quantity was not updated exactly once.");
                        }
                    }
                }

                if (request.Complete)
                {
                    using (var command = ReceiptCommand(connection, transaction,
                    "INSERT dbo.WpfBasketReadyReceipts(PressNumber,BasketId,BasketNumber,FillGeneration,OperationId,PayloadHash,Payload,OperatorLogin) VALUES(@press,@basket,@number,@generation,@operation,@payload,@details,@login)", request))
                    {
                        Parameter(command, "@number", request.Snapshot.Basket.Number);
                        command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = request.OperationId;
                        command.Parameters.Add("@payload", SqlDbType.Char, 64).Value = payload;
                        command.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = PayloadText(request);
                        command.Parameters.Add("@login", SqlDbType.VarChar, 30).Value = user.Name;
                        await command.ExecuteNonQueryAsync();
                    }
                }

                using (var command = Command(connection, transaction, "UPDATE dbo.users SET needsUpdate=1"))
                {
                    await command.ExecuteNonQueryAsync();
                }

                return true;
            }, CancellationToken.None);
        }
        private static string PayloadHash(BasketOperationRequest request)
        {
            string text = PayloadText(request);
            using (var hash = SHA256.Create())
            {
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");
            }
        }
        private static string PayloadText(BasketOperationRequest request)
        {
            return BasketLayerSettings.Describe(request.Layers) + "\n" + string.Join(";", request.Quantities.OrderBy(row => row.ProductionId).Select(row => row.ProductionId + ":" + row.So + ":" + row.Die + ":" + row.QuantityToAdd));
        }
        private static SqlCommand ReceiptCommand(SqlConnection connection, SqlTransaction transaction, string sql, BasketOperationRequest request)
        {
            var command = Command(connection, transaction, sql);
            Parameter(command, "@press", request.Snapshot.Press);
            Parameter(command, "@basket", request.Snapshot.Basket.Id);
            Parameter(command, "@generation", request.Snapshot.Basket.FillGeneration);
            return command;
        }
        private static async Task EnsureReceipts(SqlConnection connection, SqlTransaction transaction)
        {
            using (var command = Command(connection, transaction, @"IF OBJECT_ID('dbo.WpfBasketReadyReceipts','U') IS NULL
BEGIN
 DECLARE @lock int;
 EXEC @lock=sys.sp_getapplock @Resource='ApexStackPlan.Wpf.BasketReceiptSchema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000;
 IF @lock<0 THROW 50001,'Could not initialize receipt storage',1;
 IF OBJECT_ID('dbo.WpfBasketReadyReceipts','U') IS NULL
 CREATE TABLE dbo.WpfBasketReadyReceipts(
  PressNumber int NOT NULL,BasketId int NOT NULL,BasketNumber int NOT NULL,FillGeneration int NOT NULL,OperationId uniqueidentifier NOT NULL,
  PayloadHash char(64) NOT NULL,Payload nvarchar(max) NOT NULL,OperatorLogin varchar(30) NOT NULL,CompletedAtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
  CONSTRAINT PK_WpfBasketReadyReceipts PRIMARY KEY(PressNumber,BasketId,FillGeneration));
END"))
            {
                try
                {
                    await command.ExecuteNonQueryAsync();
                }
                catch (SqlException error) when (error.Number == 229 || error.Number == 262) { throw new InvalidDataException("Basket-ready receipt storage is not installed and this account cannot create it. Apply the supplied 001_BasketReadyReceipts.sql database script before confirming baskets."); }
            }
        }
    }
}
