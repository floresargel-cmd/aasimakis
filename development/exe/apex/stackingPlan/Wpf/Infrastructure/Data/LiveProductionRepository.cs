using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    public sealed class ProductionOrder : INotifyPropertyChanged
    {
        public int Id
        {
            get; set;
        }
        public int Press
        {
            get; set;
        }
        public int Sequence
        {
            get; set;
        }
        public string So
        {
            get; set;
        }
        public int Die
        {
            get; set;
        }
        public string Temper
        {
            get; set;
        }
        public string Destination { get; set; } = "Unknown";
        public int LengthMm
        {
            get; set;
        }
        public int Required
        {
            get; set;
        }
        public int Stacked
        {
            get; set;
        }
        public bool IsCurrentJob { get; set; }
        public int? SawRequired { get; set; }
        public int Excess { get { return Math.Max(0, Stacked - (SawRequired ?? Required)); } }
        public string CurrentJobSummary { get { return IsCurrentJob ? "Current saw job" : ""; } }
        public string ExcessSummary
        {
            get
            {
                return IsSnapshot ? "" : SawRequired.HasValue
                    ? string.Format("Saw target {0:N0} pcs · Excess {1:N0} pcs", SawRequired.Value, Excess)
                    : string.Format("Excess {0:N0} pcs above required quantity", Excess);
            }
        }
        public int? RecordedBasketNumber { get; set; }
        public bool HasRecordedBasket { get { return RecordedBasketNumber.HasValue; } }
        public string RecordedBasketCaption { get { return "Show recorded basket " + RecordedBasketNumber; } }
        public double LinearDensity
        {
            get; set;
        }
        public bool DoubleLength
        {
            get; set;
        }
        public bool OnNextBasket
        {
            get; set;
        }
        public bool OnNextLayer
        {
            get; set;
        }
        public int TemperType
        {
            get; set;
        }
        public int? FuturePlanned
        {
            get; set;
        }
        public string PlanningNotice
        {
            get; set;
        }
        public string PlannedLocations { get; set; }
        public string SpacerSummary
        {
            get; set;
        }
        public string PreviewSummary
        {
            get; set;
        }
        public event PropertyChangedEventHandler PropertyChanged;
        internal ProductionOrder Copy()
        {
            var copy = (ProductionOrder)MemberwiseClone();
            copy.PropertyChanged = null;
            copy.detailsDraft = null;
            return copy;
        }
        public int FutureUnplanned
        {
            get
            {
                return Math.Max(0, Remaining - (FuturePlanned ?? 0));
            }
        }
        public string PlanningSummary
        {
            get
            {
                return FuturePlanned.HasValue ? string.Format("Plan {0:N0} pcs · Unscheduled {1:N0}", FuturePlanned.Value, FutureUnplanned) : "";
            }
        }
        public int Remaining
        {
            get
            {
                return Math.Max(0, Required - Stacked);
            }
        }
        public bool IsSnapshot
        {
            get; set;
        }
        public System.Windows.Media.Geometry PreviewGeometry
        {
            get; set;
        }
        public string DrawingStatus { get; set; } = "Profile drawing unavailable";
        public string DrawingColor { get; set; } = "#1D8BD1";
        private ProductionDetailsDraft detailsDraft;
        public ProductionDetailsDraft DetailsDraft
        {
            get
            {
                return detailsDraft;
            }
            set
            {
                detailsDraft = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DetailsDraft)));
            }
        }
        internal QueueProductionRow QueueSource
        {
            get; set;
        }
        public string QuantityCaption
        {
            get
            {
                return IsSnapshot ? "Profiles in snapshot" : "Order quantity";
            }
        }
        public string RequiredDisplay
        {
            get
            {
                return Required.ToString("N0");
            }
        }
        public string RequiredCaption
        {
            get
            {
                return IsSnapshot ? "Drawn" : "Required";
            }
        }
        public string StackedDisplay
        {
            get
            {
                return IsSnapshot ? "—" : Stacked.ToString("N0");
            }
        }
        public string RemainingDisplay
        {
            get
            {
                return IsSnapshot ? "—" : Remaining.ToString("N0");
            }
        }
        public double CompletionPercent
        {
            get
            {
                return IsSnapshot || Required <= 0 ? 0 : Math.Max(0, Math.Min(100, 100.0 * Stacked / Required));
            }
        }
        public string LengthDisplay
        {
            get
            {
                return IsSnapshot ? "Exported profile group" : string.Format("Length {0:N0} mm · Sequence {1}", LengthMm, Sequence);
            }
        }
    }

    public sealed class RecordedLayer
    {
        public int SawJobId { get; set; }
        public int Basket
        {
            get; set;
        }
        public int Layer
        {
            get; set;
        }
        public string So
        {
            get; set;
        }
        public int Die
        {
            get; set;
        }
        public int Quantity
        {
            get; set;
        }
        public bool DoubleLength
        {
            get; set;
        }
        public int LengthMm
        {
            get; set;
        }
        public double LinearDensity
        {
            get; set;
        }
    }

    public sealed class LiveProductionData
    {
        public List<ProductionOrder> Orders
        {
            get; set;
        }
        public PlanSnapshot RecordedBaskets
        {
            get; set;
        }
        public FutureSchedule Future
        {
            get; set;
        }
        public DateTime RefreshedAt
        {
            get; set;
        }
        public string DrawingSummary
        {
            get; set;
        }
        internal List<int> DrawingSafetyLimits
        {
            get; set;
        }
        internal string LoadTimings
        {
            get; set;
        }
        internal ProductionPreviewContext PreviewContext
        {
            get; set;
        }
        internal bool HasPreviewEdits
        {
            get; set;
        }
    }

    public sealed class LiveProductionRepository
    {
        private readonly ProductionConnectionSettings settings;
        private readonly DxfProfileStore drawings;
        internal IReadOnlyDictionary<int, ProfileDrawing> LastDrawings
        {
            get; private set;
        }
        public LiveProductionRepository(ProductionConnectionSettings settings)
        {
            this.settings = settings;
            drawings = new DxfProfileStore(settings.DrawingDirectory, settings.ArcAngleForLine);
        }

        internal static string ActiveSawJobSql(int press)
        {
            string database = "[SAE01PRESS0" + press + "].[apex].[dbo].";
            return @"SELECT CONCAT(job.SONUM,'-',job.SOITEMNUM,'-',job.LOT),job.ID,ISNULL(basket.BASKET_ID,0)
FROM (SELECT TOP(1) ID,SONUM,SOITEMNUM,LOT FROM " + database + @"[SAW_JOB]
 WHERE START_DT IS NOT NULL AND STOP_DT IS NULL ORDER BY START_DT DESC,ID DESC) job
OUTER APPLY (SELECT TOP(1) BASKET_ID FROM " + database + @"[LAYER]
 WHERE SAW_JOB_ID=job.ID ORDER BY ID DESC) basket";
        }

        internal static readonly string QueueSql = @"
WITH source AS (
 SELECT ep.*," + LegacyProductionProjection.QuantitySql + @" requiredQty,ISNULL(stacked.totalPcs,0) stackedQty
 FROM dbo.epicsProduction2 ep
 OUTER APPLY (SELECT TOP(1) sid.RunPc FROM Epics.foy.SOItemDept sid
 WHERE sid.SONum=TRY_CONVERT(int,PARSENAME(REPLACE(LTRIM(RTRIM(ep.soNum)),'-','.'),3))
 AND sid.SOItemNum=TRY_CONVERT(int,PARSENAME(REPLACE(LTRIM(RTRIM(ep.soNum)),'-','.'),2)) AND sid.deptNum='ORDER') src
 OUTER APPLY (SELECT SUM(total_pcs) totalPcs FROM dbo.LayerSummary WHERE sonum=ep.soNum) stacked
 WHERE ep.pressNum=@press AND (ep.status=0 OR (@currentJob<>'' AND LTRIM(RTRIM(ep.soNum))=@currentJob))
 AND (@currentJob='' OR LTRIM(RTRIM(ep.soNum))=@currentJob OR ep.productionOrder>=ISNULL((SELECT TOP(1) productionOrder FROM dbo.epicsProduction2 WHERE pressNum=@press AND LTRIM(RTRIM(soNum))=@currentJob ORDER BY productionOrder),ep.productionOrder))
), queue AS (
 SELECT *,ROW_NUMBER() OVER (PARTITION BY LTRIM(RTRIM(soNum)),die,pressNum ORDER BY productionOrder,tid) rn
 FROM source WHERE stackedQty<requiredQty OR (@currentJob<>'' AND LTRIM(RTRIM(soNum))=@currentJob)
)
SELECT TOP (@queueLimit) q.tid,q.productionOrder,q.soNum,q.die,q.temper,q.length,q.requiredQty,q.stackedQty,
 q.linearDencity,q.doubleLength,q.onNextBasket,q.onNextLayer,0,q.totalQuantity,q.quantityInBaskets,q.isVirtual,q.status,q.doubleLength,q.profileSpacing,q.inComb
FROM queue q
WHERE q.rn=1 ORDER BY CASE WHEN LTRIM(RTRIM(q.soNum))=@currentJob THEN 0 ELSE 1 END,q.productionOrder,q.tid;";

        internal const string RecordedSql = @"

WITH limitedRecent AS (
 SELECT TOP (@basketLimit) basket_id,MAX(id) lastId
 FROM dbo.LayerSummary WHERE pressnum=@press AND basket_id>0
 GROUP BY basket_id ORDER BY MAX(id) DESC
), activeBasket AS (
 SELECT TOP(1) basket_id FROM dbo.LayerSummary
 WHERE pressnum=@press AND basket_id=@currentBasketId AND basket_id>0
 ORDER BY id DESC
), recent AS (
 SELECT basket_id,lastId FROM limitedRecent
 UNION
 SELECT s.basket_id,MAX(s.id) FROM dbo.LayerSummary s INNER JOIN activeBasket a ON a.basket_id=s.basket_id
 WHERE s.pressnum=@press GROUP BY s.basket_id
), cycleStart AS (
 -- Ln_basket restarts for each saw job, including jobs sharing a load.
 -- A basket's latest run starts after the press last used another basket.
 SELECT r.basket_id,ISNULL(MAX(s.id),0) previousId
 FROM recent r LEFT JOIN dbo.LayerSummary s ON s.pressnum=@press
 AND s.basket_id>0 AND s.basket_id<>r.basket_id AND s.id<r.lastId
 GROUP BY r.basket_id
), latest AS (
 SELECT s.basket_id,s.[layer],s.Ln_basket,s.sonum,s.dienumber,s.total_pcs,s.sawjob,r.lastId,
 ROW_NUMBER() OVER (PARTITION BY s.basket_id,s.[layer],s.sonum,s.dienumber ORDER BY s.id DESC) rn
 FROM dbo.LayerSummary s INNER JOIN recent r ON s.basket_id=r.basket_id
 INNER JOIN cycleStart cycle ON s.basket_id=cycle.basket_id AND s.id>cycle.previousId
 WHERE s.pressnum=@press
)
SELECT s.basket_id,CONVERT(int,DENSE_RANK() OVER(PARTITION BY s.basket_id ORDER BY s.[layer])),s.sonum,s.dienumber,s.total_pcs,ISNULL(ep.doubleLength,0),ISNULL(ep.length,0),ISNULL(ep.linearDencity,0),ISNULL(s.sawjob,0) FROM latest s
OUTER APPLY (SELECT TOP(1) doubleLength,length,linearDencity FROM dbo.epicsProduction2 WHERE pressNum=@press AND die=s.dienumber AND LTRIM(RTRIM(soNum))=LTRIM(RTRIM(s.sonum)) ORDER BY tid DESC) ep
WHERE s.rn=1 AND s.total_pcs>0 AND s.Ln_basket>=0
ORDER BY s.lastId DESC,s.[layer],s.sonum,s.dienumber;

WITH keys AS (SELECT DISTINCT LTRIM(RTRIM(soNum)) soNum,die FROM dbo.epicsProduction2 WHERE pressNum=@press AND (status=0 OR (@currentJob<>'' AND LTRIM(RTRIM(soNum))=@currentJob))),
matched AS (
 SELECT k.soNum,k.die,s.basket_id,s.Ln_basket,s.total_pcs,
 ROW_NUMBER() OVER(PARTITION BY k.soNum,k.die,s.Ln_basket ORDER BY s.id DESC) rn
 FROM keys k OUTER APPLY (SELECT TOP(1) basket_id FROM dbo.LayerSummary
 WHERE pressnum=@press AND LTRIM(RTRIM(sonum))=k.soNum AND dienumber=k.die ORDER BY id DESC) b
 INNER JOIN dbo.LayerSummary s ON s.basket_id=b.basket_id AND s.pressnum=@press
 AND LTRIM(RTRIM(s.sonum))=k.soNum AND s.dienumber=k.die
)
SELECT basket_id,Ln_basket+1,soNum,die,total_pcs FROM matched WHERE rn=1 AND Ln_basket>=0;";

        public Task<LiveProductionData> LoadAsync(int press, CancellationToken token)
        {
            return LoadAsync(press, token, new PreviewEdits());
        }

        internal async Task<LiveProductionData> LoadAsync(int press, CancellationToken token, PreviewEdits edits)
        {
            if (press != 1 && press != 2)
            {
                throw new ArgumentOutOfRangeException(nameof(press));
            }

            var loadWatch = System.Diagnostics.Stopwatch.StartNew();
            var orders = new List<ProductionOrder>();
            var layers = new List<RecordedLayer>();
            var labelRows = new List<RecordedLayer>();
            var metadata = new Dictionary<int, ProfilePreviewSettings>();
            var missingProfiles = new HashSet<int>();
            var temperChoices = new List<string>();
            var destinations = new Dictionary<string, string>();
            var rules = settings.LayoutForPress(press);
            EffectivePlanningSettings effective;
            string currentJob = "";
            int currentSawJobId = 0, currentBasketId = 0;
            int? sawRequired = null;
            using (var connection = new SqlConnection(settings.ConnectionString))
            {
                await connection.OpenAsync(token).ConfigureAwait(false);
                var preferences = await PlanningSettingsStore.ReadAsync(connection, null, settings.OperatorId, token).ConfigureAwait(false);
                effective = PlanningSettingsStore.Effective(preferences, settings.QueueLimit, settings.ArcAngleForLine);
                rules.MinimumSupportPercent = effective.MinimumSupport;
                using (var command = connection.CreateCommand())
                {
                    command.CommandTimeout = 5;
                    command.CommandText = ActiveSawJobSql(press);
                    try
                    {
                        using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                        {
                            if (await reader.ReadAsync(token).ConfigureAwait(false))
                            {
                                currentJob = Text(reader, 0);
                                currentSawJobId = Int(reader, 1);
                                currentBasketId = Int(reader, 2);
                            }
                        }
                    }
                    catch (SqlException) { /* Same empty-job fallback used by the legacy queue. */ }
                }
                if (!string.IsNullOrWhiteSpace(currentJob))
                {
                    using (var command = connection.CreateCommand())
                    {
                        command.CommandTimeout = 5;
                        // Match the processing dashboard's saw target, independently of ERP/billet yield.
                        command.CommandText = "SELECT TOP(1) PCS_NUM FROM [SAE01PRESS0" + press + "].[APEX].[dbo].[V_WORKORDER] WHERE wo_item=@item AND wo_lot=@lot";
                        int split = currentJob.LastIndexOf('-'), lot;
                        if (split > 0 && int.TryParse(currentJob.Substring(split + 1), out lot))
                        {
                            command.Parameters.Add("@item", SqlDbType.VarChar, 60).Value = currentJob.Substring(0, split);
                            command.Parameters.Add("@lot", SqlDbType.Int).Value = lot;
                            try
                            {
                                object value = await command.ExecuteScalarAsync(token).ConfigureAwait(false);
                                if (value != null && value != DBNull.Value)
                                {
                                    int quantity = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                                    if (quantity >= 0) { sawRequired = quantity; }
                                }
                            }
                            catch (SqlException) { /* Retain the active job even if its saw target is unavailable. */ }
                        }
                    }
                }
                using (var command = connection.CreateCommand())
                {
                    command.CommandTimeout = 10;
                    command.CommandText = QueueSql + RecordedSql;
                    command.Parameters.Add("@press", SqlDbType.Int).Value = press;
                    command.Parameters.Add("@basketLimit", SqlDbType.Int).Value = settings.BasketLimit;
                    command.Parameters.Add("@queueLimit", SqlDbType.Int).Value = effective.SqlLimit;
                    command.Parameters.Add("@currentJob", SqlDbType.VarChar, 60).Value = currentJob;
                    command.Parameters.Add("@currentSawJobId", SqlDbType.Int).Value = currentSawJobId;
                    command.Parameters.Add("@currentBasketId", SqlDbType.Int).Value = currentBasketId;
                    using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            var order = new ProductionOrder
                            {
                                Id = Int(reader, 0),
                                Press = press,
                                IsCurrentJob = !string.IsNullOrWhiteSpace(currentJob) && string.Equals(Text(reader, 2).Trim(), currentJob.Trim(), StringComparison.OrdinalIgnoreCase),
                                Sequence = Int(reader, 1),
                                So = Text(reader, 2),
                                Die = Int(reader, 3),
                                Temper = Text(reader, 4),
                                LengthMm = Int(reader, 5),
                                Required = Int(reader, 6),
                                Stacked = Int(reader, 7),
                                LinearDensity = reader.IsDBNull(8) ? 0 : Convert.ToDouble(reader.GetValue(8), CultureInfo.InvariantCulture),
                                DoubleLength = LegacyProductionRules.IsDouble(Int(reader, 9), Int(reader, 5)),
                                OnNextBasket = Int(reader, 10) != 0,
                                OnNextLayer = Int(reader, 11) != 0,
                                TemperType = Int(reader, 12)
                            };
                            if (order.IsCurrentJob) { order.SawRequired = sawRequired; }
                            order.QueueSource = new QueueProductionRow
                            {
                                Id = order.Id,
                                So = order.So,
                                Die = order.Die,
                                Press = press,
                                Sequence = order.Sequence,
                                Status = Int(reader, 16),
                                Total = Int(reader, 13),
                                InBaskets = Int(reader, 14),
                                IsVirtual = Int(reader, 15) != 0,
                                Temper = order.Temper,
                                Length = order.LengthMm,
                                Density = order.LinearDensity,
                                DoubleLengthCode = Int(reader, 17),
                                NextBasket = order.OnNextBasket,
                                NextLayer = order.OnNextLayer
                            };
                            if (!metadata.ContainsKey(order.Die))
                            {
                                metadata[order.Die] = new ProfilePreviewSettings { Spacing = Math.Max(0, Int(reader, 18)), InComb = Int(reader, 19) != 0 };
                                missingProfiles.Add(order.Die);
                            }
                            orders.Add(order);
                        }
                        await reader.NextResultAsync(token).ConfigureAwait(false);
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            layers.Add(new RecordedLayer
                            {
                                Basket = Int(reader, 0),
                                SawJobId = Int(reader, 8),
                                Layer = Int(reader, 1),
                                So = Text(reader, 2),
                                Die = Int(reader, 3),
                                Quantity = Int(reader, 4),
                                DoubleLength = LegacyProductionRules.IsDouble(Int(reader, 5), Int(reader, 6)),
                                LengthMm = Int(reader, 6),
                                LinearDensity = reader.IsDBNull(7) ? 0 : Convert.ToDouble(reader.GetValue(7), CultureInfo.InvariantCulture)
                            });
                        }

                        await reader.NextResultAsync(token).ConfigureAwait(false);
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            labelRows.Add(new RecordedLayer { Basket = Int(reader, 0), Layer = Int(reader, 1), So = Text(reader, 2), Die = Int(reader, 3), Quantity = Int(reader, 4) });
                        }
                    }
                }
                var keys = orders.Select(order => DetackerRouting.ItemKey(order.So)).Concat(layers.Select(layer => DetackerRouting.ItemKey(layer.So))).Concat(new[] { DetackerRouting.ItemKey(currentJob) }).Where(key => key.Length > 0).Distinct().ToArray();
                for (int offset = 0; offset < keys.Length; offset += 500)
                {
                    using (var command = connection.CreateCommand())
                    {
                        command.CommandTimeout = 10;
                        var conditions = new List<string>();
                        var batch = keys.Skip(offset).Take(500).ToArray();
                        for (int i = 0; i < batch.Length; i++)
                        {
                            var parts = batch[i].Split('-');
                            conditions.Add("(s.SONum=@so" + i + " AND s.SOItemNum=@item" + i + ")");
                            command.Parameters.Add("@so" + i, SqlDbType.Int).Value = int.Parse(parts[0], CultureInfo.InvariantCulture);
                            command.Parameters.Add("@item" + i, SqlDbType.Int).Value = int.Parse(parts[1], CultureInfo.InvariantCulture);
                        }
                        command.CommandText = @"SELECT s.SONum,s.SOItemNum,s.StdPract,s.CustShip,
 CASE WHEN COUNT(r.CurrentFinCode)=COUNT(*) AND MIN(LTRIM(RTRIM(r.CurrentFinCode)))=MAX(LTRIM(RTRIM(r.CurrentFinCode))) THEN MIN(LTRIM(RTRIM(r.CurrentFinCode))) END
 FROM Epics.foy.SOItem s LEFT JOIN Epics.foy.RackDetail r ON r.SONum=s.SONum AND r.SOItemNum=s.SOItemNum AND r.Pc<>0
 WHERE " + string.Join(" OR ", conditions) + " GROUP BY s.SONum,s.SOItemNum,s.StdPract,s.CustShip";
                        using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                        {
                            while (await reader.ReadAsync(token).ConfigureAwait(false))
                            {
                                destinations[Int(reader, 0) + "-" + Int(reader, 1)] = DetackerRouting.Destination(reader.IsDBNull(2) ? null : Text(reader, 2), reader.IsDBNull(3) ? null : Text(reader, 3), reader.IsDBNull(4) ? null : Text(reader, 4));
                            }
                        }
                    }
                }
                var dies = orders.Select(order => order.Die).Concat(layers.Select(layer => layer.Die)).Distinct().ToArray();
                for (int offset = 0; offset < dies.Length; offset += 1000)
                {
                    using (var command = connection.CreateCommand())
                    {
                        command.CommandTimeout = 10;
                        var batch = dies.Skip(offset).Take(1000).ToArray();
                        var names = new List<string>();
                        for (int i = 0; i < batch.Length; i++)
                        {
                            string name = "@die" + i;
                            names.Add(name);
                            command.Parameters.Add(name, SqlDbType.Int).Value = batch[i];
                        }
                        command.CommandText = "SELECT die,angle,interProfileSpace,multiplicity,inComb,sp1,sp2,sp3,sp4,sp5,sp6,sp7,sp8 FROM dbo.profileCode WHERE die IN (" + string.Join(",", names) + ")";
                        using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                        {
                            while (await reader.ReadAsync(token).ConfigureAwait(false))
                            {
                                var profile = new ProfilePreviewSettings { Angle = reader.IsDBNull(1) ? 0 : Convert.ToDouble(reader.GetValue(1), CultureInfo.InvariantCulture), Spacing = Int(reader, 2), Multiplicity = Math.Max(1, Int(reader, 3)), InComb = Int(reader, 4) != 0 };
                                for (int slot = 0; slot < 8; slot++)
                                {
                                    profile.Spacers[slot] = Int(reader, 5 + slot) != 0;
                                }

                                metadata[Int(reader, 0)] = profile;
                                missingProfiles.Remove(Int(reader, 0));
                            }
                        }
                    }
                }
            }
            using (var temperConnection = new SqlConnection(settings.TemperConnectionString))
            {
                await temperConnection.OpenAsync(token).ConfigureAwait(false);
                using (var command = temperConnection.CreateCommand())
                {
                    command.CommandTimeout = 10;
                    command.CommandText = "SELECT temper,temperType FROM temperTypes";
                    var tempers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            tempers[Text(reader, 0)] = Int(reader, 1);
                        }
                    }

                    temperChoices.AddRange(tempers.Keys.OrderBy(value => value));
                    foreach (var order in orders)
                    {
                        int type;
                        if (tempers.TryGetValue(order.Temper ?? "", out type))
                        {
                            order.TemperType = type;
                        }
                    }
                }
            }
            double databaseSeconds = loadWatch.Elapsed.TotalSeconds;
            var context = new ProductionPreviewContext
            {
                Orders = orders,
                Layers = layers,
                Metadata = metadata,
                MissingProfileDies = missingProfiles,
                TemperChoices = temperChoices,
                Destinations = destinations,
                Rules = rules,
                CapturedAt = DateTime.Now,
                Press = press,
                CurrentJob = currentJob,
                CurrentSawJobId = currentSawJobId,
                CurrentBasketId = currentBasketId,
                LabelRows = labelRows,
                DrawingArcAngle = effective.ArcAngle,
                SettingsNotice = effective.Notice
            };
            try
            {
                context.SavedHardware = await new BasketOperationsStore(settings.ConnectionString, settings.TemperConnectionString, null)
                .LoadSavedHardwareAsync(layers.Select(row => row.Basket).Concat(labelRows.Select(row => row.Basket))).ConfigureAwait(false);
            }
            catch (Exception error) when (error is SqlException || error is InvalidDataException || error is EditConflictException) { context.HardwareNotice = "Saved basket spacer overlay unavailable"; }
            foreach (var order in orders)
            {
                order.Press = press;
            }

            var result = await RecalculateAsync(context, edits, token).ConfigureAwait(false);
            result.LoadTimings = "database " + databaseSeconds.ToString("F2", CultureInfo.InvariantCulture) + "s, " + result.LoadTimings;
            return result;
        }

        // Catch cooperative cancellation inside the worker where it is raised. Letting it
        // escape Task.Run makes Visual Studio report a user-unhandled worker exception.
        // Return a cancelled task so callers still discard the obsolete press's result.
        internal static Task<T> RunCalculationAsync<T>(Func<T> calculate, CancellationToken token)
        {
            return Task.Run(() =>
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    T result = calculate();
                    token.ThrowIfCancellationRequested();
                    return Task.FromResult(result);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return Task.FromCanceled<T>(token);
                }
            }, token);
        }

        internal Task<LiveProductionData> RecalculateAsync(ProductionPreviewContext context, PreviewEdits edits, CancellationToken token)
        {
            return RunCalculationAsync(() =>
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var orders = context.Orders.Select(order => order.Copy()).ToList();
                for (int i = 0; i < orders.Count; i++)
                {
                    orders[i].DrawingColor = LegacyDrawingColors.OrderColor(i);
                    string destination;
                    orders[i].Destination = context.Destinations != null
                        && context.Destinations.TryGetValue(DetackerRouting.ItemKey(orders[i].So), out destination)
                        && !string.IsNullOrWhiteSpace(destination) ? destination : "Unknown";
                }

                var layers = context.Layers;
                var rules = context.Rules;
                var baseline = new Dictionary<int, ProfileDrawing>();
                var outlines = new Dictionary<int, ProfileDrawing>();
                foreach (int die in orders.Select(order => order.Die).Concat(layers.Select(layer => layer.Die)).Distinct())
                {
                    token.ThrowIfCancellationRequested();
                    ProfilePreviewSettings profile;
                    if (!context.Metadata.TryGetValue(die, out profile))
                    {
                        profile = new ProfilePreviewSettings();
                    }

                    baseline[die] = LoadDrawing(die, profile, false, token, context.DrawingArcAngle);
                    ProfilePreviewSettings edited;
                    if (edits.Profiles.TryGetValue(die, out edited))
                    {
                        edited.Validate();
                        outlines[die] = LoadDrawing(die, edited, true, token, context.DrawingArcAngle);
                        if (outlines[die].Outline == null)
                        {
                            throw new InvalidDataException("The profile drawing is unavailable for die " + die + ".");
                        }
                    }
                    else
                    {
                        outlines[die] = baseline[die];
                    }
                }
                foreach (var order in orders)
                {
                    ProfilePreviewSettings edited;
                    order.PreviewSummary = edits.Profiles.TryGetValue(order.Die, out edited)
                        ? string.Format("Preview · {0}° · Gap {1} mm · ×{2}{3}", edited.Angle, edited.Spacing, edited.Multiplicity, edited.InComb ? " · Combs" : "") : "";
                    OrderPreviewSettings flags;
                    if (edits.Orders.TryGetValue(PreviewEdits.Key(order), out flags))
                    {
                        order.OnNextLayer = flags.NextLayer;
                        order.OnNextBasket = flags.NextBasket;
                    }
                    if (order.OnNextLayer || order.OnNextBasket)
                    {
                        order.PreviewSummary += (order.PreviewSummary.Length > 0 ? " · " : "Placement · ")
                        + (order.OnNextLayer ? "Next layer" : "") + (order.OnNextLayer && order.OnNextBasket ? " · " : "") + (order.OnNextBasket ? "Next basket" : "");
                    }

                    order.PreviewGeometry = outlines[order.Die].Preview;
                    order.DrawingStatus = outlines[order.Die].Status;
                    order.SpacerSummary = LegacySpacerSelection.Summary(outlines[order.Die], order.LengthMm, order.DoubleLength);
                }
                double drawingSeconds = watch.Elapsed.TotalSeconds;
                var plan = NestedRecordedLayout.Build(layers, context.CapturedAt, baseline, rules, token, fillToCapacity: false);
                foreach (var basket in plan.Baskets) { basket.UseRecordedPieceColors = true; }
                foreach (var order in orders)
                {
                    order.RecordedBasketNumber = plan.Baskets.FirstOrDefault(basket => basket.Profiles.Any(
                        profile => string.Equals(profile.So?.Trim(), order.So?.Trim(), StringComparison.OrdinalIgnoreCase) && profile.Die == order.Die))?.Number;
                }
                // Capacity previews are useful in recorded view, but only actual
                // placements may occupy space when continuing the active basket.
                var seed = NestedRecordedLayout.Build(layers.Where(row => row.Basket == context.CurrentBasketId),
                    context.CapturedAt, outlines, rules, token, fillToCapacity: false);
                // CurrentBasketId comes from the active saw job's latest LAYER.
                // Keep that basket's full load, including contents from earlier SOs/jobs.
                seed = new PlanSnapshot { Baskets = seed.Baskets.Where(basket => basket.Number == context.CurrentBasketId
                    && context.CurrentSawJobId > 0).ToList() };
                var future = new FutureBasketScheduler(rules).Build(orders, outlines, seed, context.Destinations, context.CapturedAt, token);
                foreach (var basket in future.Plan.Baskets) { basket.UseRecordedPieceColors = true; }
                BasketDisplayLabels.Attach(future.Plan, layers.Where(row => row.Basket == future.Plan.Baskets.FirstOrDefault()?.SourceBasketId));
                LegacyDrawingColors.Apply(plan, orders);
                LegacyDrawingColors.Apply(future.Plan, orders);
                if (context.SavedHardware != null)
                {
                    foreach (var basket in plan.Baskets.Concat(future.Plan.Baskets))
                    {
                        int number = basket.IsPlanned ? (basket.SourceBasketId > 0 ? basket.SourceBasketId : basket.ReportedBasketId) : basket.Number;
                        List<BasketLayerSettings> saved;
                        if (context.SavedHardware.TryGetValue(number, out saved))
                        {
                            basket.SavedHardware = saved.Select(row => row.Copy()).ToList();
                        }
                    }
                }

                token.ThrowIfCancellationRequested();
                LastDrawings = outlines;
                return new LiveProductionData
                {
                    Orders = orders,
                    RecordedBaskets = plan,
                    RefreshedAt = context.CapturedAt,
                    PreviewContext = context,
                    HasPreviewEdits = edits.Any,
                    Future = future,
                    DrawingSafetyLimits = outlines.Where(pair => pair.Value.CalculationSafetyLimit && orders.Any(order => order.Die == pair.Key)).Select(pair => pair.Key).ToList(),
                    LoadTimings = string.Format("drawings {0:F2}s, layout {1:F2}s", drawingSeconds, watch.Elapsed.TotalSeconds - drawingSeconds),
                    DrawingSummary = string.Format("DXF drawings: {0}/{1} dies loaded", outlines.Count(item => item.Value.Outline != null), outlines.Count) + (context.HardwareNotice == null ? "" : " · " + context.HardwareNotice) + (context.SettingsNotice == null ? "" : " · " + context.SettingsNotice)
                        + (outlines.Any(item => item.Value.Outline == null) ? " · Unavailable: " + string.Join(", ", outlines.Where(item => item.Value.Outline == null).Select(item => item.Key + " (" + item.Value.Status + ")")) : "")
                };
            }, token);
        }

        private ProfileDrawing LoadDrawing(int die, ProfilePreviewSettings profile, bool edited, CancellationToken token, double arcAngle)
        {
            var drawing = drawings.LoadAtArc(die, profile.Angle, profile.Spacing, profile.Multiplicity, token, arcAngle > 0 ? arcAngle : settings.ArcAngleForLine);
            drawing.InComb = profile.InComb;
            drawing.Spacers = profile.AutomaticSpacers ? new bool[8] : (bool[])profile.Spacers.Clone();
            drawing.ExplicitSpacers = edited && !profile.AutomaticSpacers;
            return drawing;
        }

        public static PlanSnapshot BuildRecordedPlan(IEnumerable<RecordedLayer> layers, DateTime capturedAt,
            IReadOnlyDictionary<int, ProfileDrawing> drawings = null, double spacerThickness = 19.2, double firstLayerHeight = 117.5, LayoutRules rules = null)
        {
            if (drawings != null)
            {
                return NestedRecordedLayout.Build(layers, capturedAt, drawings, rules ?? new LayoutRules { SpacerThickness = spacerThickness, FirstLayerHeight = firstLayerHeight });
            }

            var plan = new PlanSnapshot { SchemaVersion = 1, CapturedAt = capturedAt.ToString("yyyy-MM-dd HH:mm:ss"), Baskets = new List<BasketSnapshot>() };
            foreach (var basket in layers.GroupBy(row => row.Basket))
            {
                var item = new BasketSnapshot { Number = basket.Key, IsRecorded = true, Profiles = new List<ProfileSnapshot>(), LayerSeparators = new List<double>() };
                var groupedLayers = basket.GroupBy(row => row.Layer).OrderBy(row => row.Key).ToList();
                double largestLayer = groupedLayers.Max(layer => layer.Sum(row => (double)row.Quantity));
                double y = firstLayerHeight;
                foreach (var layer in groupedLayers)
                {
                    double x = 0;
                    double layerHeight = 0;
                    item.LayerSeparators.Add(y - spacerThickness / 2);
                    foreach (var row in layer)
                    {
                        if (row.Quantity <= 0)
                        {
                            continue;
                        }

                        ProfileDrawing drawing = null;
                        if (drawings != null)
                        {
                            drawings.TryGetValue(row.Die, out drawing);
                        }

                        double width;
                        System.Windows.Media.Geometry outline = null;
                        if (drawing != null && drawing.Outline != null)
                        {
                            var copies = new System.Windows.Media.GeometryGroup();
                            int count = (int)Math.Ceiling((double)row.Quantity / drawing.Multiplicity);
                            if (count > 5000)
                            {
                                throw new InvalidOperationException("Recorded layer contains too many profiles to render.");
                            }

                            double pitch = drawing.Outline.Bounds.Width + drawing.Spacing;
                            for (int copy = 0; copy < count; copy++)
                            {
                                var placement = new System.Windows.Media.GeometryGroup { Transform = new System.Windows.Media.TranslateTransform(x + copy * pitch, y) };
                                placement.Children.Add(drawing.Outline);
                                copies.Children.Add(placement);
                            }
                            copies.Freeze();
                            outline = copies;
                            width = count * pitch;
                            layerHeight = Math.Max(layerHeight, drawing.Outline.Bounds.Height);
                        }
                        else
                        {
                            item.IsSchematic = true;
                            width = row.Quantity / largestLayer * 1100;
                            layerHeight = Math.Max(layerHeight, 50);
                        }
                        item.Profiles.Add(new ProfileSnapshot
                        {
                            So = row.So,
                            Die = row.Die,
                            LengthMm = row.LengthMm,
                            Layer = row.Layer,
                            Quantity = row.Quantity,
                            IsRecorded = true,
                            Color = row.Die % 2 == 0 ? "#32A38C" : "#4C86C6",
                            Outline = outline,
                            IsProfileOutline = outline != null,
                            Geometry = outline != null ? null : string.Format(CultureInfo.InvariantCulture, "M{0},{1} h{2} v50 h-{2} Z", x, y, width)
                        });
                        x += width + 4;
                    }
                    y += layerHeight + spacerThickness;
                }
                if (item.Profiles.Count > 0)
                {
                    plan.Baskets.Add(item);
                }
            }
            plan.Validate();
            return plan;
        }

        private static int Int(SqlDataReader reader, int column)
        {
            return reader.IsDBNull(column) ? 0 : Convert.ToInt32(reader.GetValue(column), CultureInfo.InvariantCulture);
        }
        private static string Text(SqlDataReader reader, int column)
        {
            return reader.IsDBNull(column) ? "" : Convert.ToString(reader.GetValue(column), CultureInfo.InvariantCulture).Trim();
        }
    }
}
