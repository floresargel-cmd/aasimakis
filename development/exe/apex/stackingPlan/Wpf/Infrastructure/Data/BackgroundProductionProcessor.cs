using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ApexStackPlan.Wpf.Application;
using ApexStackPlan.Wpf.Infrastructure.Data;

namespace ApexStackPlan.Wpf
{
    internal sealed class BackgroundProductionProcessor : IBackgroundProductionProcessor
    {
        private readonly ISqlUnitOfWork _unitOfWork;
        private sealed class Row
        {
            internal int Id, Sequence, Status, Quantity;
        }
        private readonly string source;
        private readonly OperatorSession user;
        private readonly LegacyProductionSynchronizer synchronizer;
        internal BackgroundProductionProcessor(string source, OperatorSession user, bool synchronizeCounters = true, string erpTable = "Epics.foy.SOItemDept", ISqlUnitOfWork unitOfWork = null)
        {
            _unitOfWork = unitOfWork ?? SqlUnitOfWork.Default;
            synchronizer = synchronizeCounters ? new LegacyProductionSynchronizer(erpTable) : null;
            this.source = new SqlConnectionStringBuilder(source) { ApplicationIntent = ApplicationIntent.ReadWrite, ApplicationName = "ApexStackPlan.Wpf.Background" }.ConnectionString;
            this.user = user ?? throw new UnauthorizedAccessException("Sign in before processing production requests.");
        }
        private static SqlCommand Command(SqlConnection connection, SqlTransaction transaction, string sql, int press)
        {
            var command = new SqlCommand(sql, connection, transaction) { CommandTimeout = 5 };
            command.Parameters.Add("@press", SqlDbType.Int).Value = press;
            return command;
        }
        private static int Int(SqlDataReader reader, int column)
        {
            return reader.IsDBNull(column) ? 0 : Convert.ToInt32(reader.GetValue(column), CultureInfo.InvariantCulture);
        }
        private static async Task<List<Row>> Rows(SqlConnection connection, SqlTransaction transaction, int press, string predicate, CancellationToken token)
        {
            using (var command = Command(connection, transaction, "SELECT tid,ISNULL(productionOrder,0),status,ISNULL(quantityInBaskets,0) FROM dbo.epicsProduction2 WITH(UPDLOCK,HOLDLOCK) WHERE pressNum=@press AND " + predicate + " ORDER BY productionOrder,tid", press))
            {
                var rows = new List<Row>();
                using (var reader = await command.ExecuteReaderAsync(token))
                {
                    while (await reader.ReadAsync(token))
                    {
                        rows.Add(new Row { Id = Int(reader, 0), Sequence = Int(reader, 1), Status = Int(reader, 2), Quantity = Int(reader, 3) });
                    }
                }

                if (rows.Select(row => row.Id).Distinct().Count() != rows.Count)
                {
                    throw new InvalidDataException("Production row identities are duplicated. Background processing stopped.");
                }

                return rows;
            }
        }
        public async Task<BackgroundProductionResult> ProcessAsync(int press, CancellationToken token)
        {
            if (press != 1 && press != 2)
            {
                throw new InvalidDataException("Select Press 1 or Press 2.");
            }

            token.ThrowIfCancellationRequested();
            return await _unitOfWork.ExecuteAsync(source, async (connection, transaction, cancellationToken) =>
            {
                var result = new BackgroundProductionResult();
                // Database-wide processing ownership serializes notifications
                // as well as state transitions across WPF processor instances.
                using (var command = Command(connection, transaction, "DECLARE @result int; EXEC @result=sys.sp_getapplock @Resource='ApexStackPlan.Wpf.ProductionProcessor',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=0; SELECT @result", press))
                {
                    int locked = Convert.ToInt32(await command.ExecuteScalarAsync(token));
                    if (locked == -1)
                    {
                        result.Busy = true;
                        return result;
                    }
                    if (locked < 0)
                    {
                        throw new InvalidDataException("Could not acquire production processing ownership.");
                    }
                }
                // These are legacy unguarded scheduling actions, like WPF
                // Mark as next / virtual activation: any current app account.
                await user.RevalidateAsync(connection, transaction, token);
                var pending = await Rows(connection, transaction, press, "status IN(-2,-1)", token);
                var next = pending.Where(row => row.Status == -2).ToArray();
                if (next.Length > 1)
                {
                    result.Notice = "Multiple pending next-job requests on this press require review.";
                }
                else if (next.Length == 1 && next[0].Quantity != 0)
                {
                    result.Notice = "The pending next job already has basket quantities; review it before scheduling.";
                }
                else if (next.Length == 1)
                {
                    var scheduled = await Rows(connection, transaction, press, "status=0 AND ISNULL(quantityInBaskets,0)=0", token);
                    int sequence = Math.Min(next[0].Sequence, scheduled.Count == 0 ? next[0].Sequence : scheduled.Min(row => row.Sequence));
                    if ((long)sequence + scheduled.Count > int.MaxValue)
                    {
                        throw new InvalidDataException("Production sequence exceeds the supported range. Nothing was processed.");
                    }

                    var ordered = new[] { next[0] }.Concat(scheduled).ToArray();
                    foreach (var row in ordered)
                    {
                        int desired = sequence++;
                        if (row.Status == 0 && row.Sequence == desired)
                        {
                            continue;
                        }

                        using (var command = Command(connection, transaction, "UPDATE dbo.epicsProduction2 SET productionOrder=@sequence"
                            + (row.Status == -2 ? ",status=0,quantityInBaskets=0,doubleLength=0,onNextBasket=0,onNextLayer=0" : "")
                            + " WHERE tid=@id AND pressNum=@press AND status=@status AND ISNULL(quantityInBaskets,0)=0 AND ISNULL(productionOrder,0)=@before; SELECT @@ROWCOUNT", press))
                        {
                            command.Parameters.Add("@id", SqlDbType.Int).Value = row.Id;
                            command.Parameters.Add("@sequence", SqlDbType.Int).Value = desired;
                            command.Parameters.Add("@status", SqlDbType.Int).Value = row.Status;
                            command.Parameters.Add("@before", SqlDbType.Int).Value = row.Sequence;
                            if (Convert.ToInt32(await command.ExecuteScalarAsync(token)) != 1)
                            {
                                throw new EditConflictException("A production request changed while processing. The transaction was rolled back.");
                            }
                        }
                    }
                    result.Reordered = 1;
                }
                int initials = pending.Count(row => row.Status == -1);
                if (initials > 0)
                {
                    using (var command = Command(connection, transaction,
                    "UPDATE dbo.epicsProduction2 SET quantityInBaskets=0,doubleLength=0,onNextBasket=0,onNextLayer=0,status=0 WHERE pressNum=@press AND status=-1; SELECT @@ROWCOUNT", press))
                    {
                        result.Activated = Convert.ToInt32(await command.ExecuteScalarAsync(token));
                        if (result.Activated != initials)
                        {
                            throw new EditConflictException("Initial production changed while processing. Nothing was committed.");
                        }
                    }
                }

                if (synchronizer != null)
                {
                    result.Synchronized = await synchronizer.SynchronizeAsync(connection, transaction, press, token);
                }

                bool changed = result.Activated > 0 || result.Reordered > 0 || result.Synchronized > 0;
                if (changed)
                {
                    using (var command = Command(connection, transaction, "UPDATE dbo.users SET needsUpdate=1", press))
                    {
                        await command.ExecuteNonQueryAsync(token);
                    }
                }
                // Consume only this operator's flag, before the UI reload.
                // A later notifier waits for commit and sets it again. Failed
                // UI reloads are retained as an in-memory refresh revision.
                using (var command = Command(connection, transaction, "SELECT ISNULL(needsUpdate,0) FROM dbo.users WITH(UPDLOCK,HOLDLOCK) WHERE tid=@user", press))
                {
                    command.Parameters.Add("@user", SqlDbType.Int).Value = user.Id;
                    result.RefreshRequired = Convert.ToInt32(await command.ExecuteScalarAsync(token)) != 0 || changed;
                }
                if (result.RefreshRequired)
                {
                    using (var command = Command(connection, transaction, "UPDATE dbo.users SET needsUpdate=0 WHERE tid=@user", press))
                    {
                        command.Parameters.Add("@user", SqlDbType.Int).Value = user.Id;
                        await command.ExecuteNonQueryAsync(token);
                    }
                }

                token.ThrowIfCancellationRequested();
                return result;
            }, token);
        }
    }
}
