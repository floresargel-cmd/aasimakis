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
    internal sealed class ProductionQueueStore : IProductionWriteRepository
    {
        private readonly ISqlUnitOfWork _unitOfWork;
        private readonly string connectionString;
        private readonly OperatorSession user;
        private readonly string temperSource;
        private const string Columns = "tid,soNum,die,pressNum,productionOrder,status,totalQuantity,quantityInBaskets,temper,length,linearDencity,doubleLength,isVirtual,onNextLayer,onNextBasket";
        public ProductionQueueStore(string connectionString, OperatorSession user, string temperSource = null, ISqlUnitOfWork unitOfWork = null)
        {
            _unitOfWork = unitOfWork ?? SqlUnitOfWork.Default;
            this.connectionString = new SqlConnectionStringBuilder(connectionString) { ApplicationIntent = ApplicationIntent.ReadWrite, ApplicationName = "ApexStackPlan.Wpf.Queue" }.ConnectionString;
            this.temperSource = temperSource ?? connectionString;
            this.user = user ?? throw new UnauthorizedAccessException("Sign in before managing production.");
        }
        private static int Int(SqlDataReader reader, int column)
        {
            return reader.IsDBNull(column) ? 0 : Convert.ToInt32(reader.GetValue(column), CultureInfo.InvariantCulture);
        }
        private static QueueProductionRow Read(SqlDataReader reader)
        {
            return new QueueProductionRow
            {
                Id = Int(reader, 0),
                So = Convert.ToString(reader.GetValue(1)).Trim(),
                Die = Int(reader, 2),
                Press = Int(reader, 3),
                Sequence = Int(reader, 4),
                Status = Int(reader, 5),
                Total = Int(reader, 6),
                InBaskets = Int(reader, 7),
                Temper = Convert.ToString(reader.GetValue(8)).Trim(),
                Length = Int(reader, 9),
                Density = reader.IsDBNull(10) ? 0 : Convert.ToDouble(reader.GetValue(10), CultureInfo.InvariantCulture),
                DoubleLengthCode = Int(reader, 11),
                IsVirtual = Int(reader, 12) != 0,
                NextLayer = Int(reader, 13) != 0,
                NextBasket = Int(reader, 14) != 0
            };
        }
        private static SqlCommand Command(SqlConnection connection, SqlTransaction transaction, string text)
        {
            return new SqlCommand(text, connection, transaction) { CommandTimeout = 10 };
        }
        private static void Parameter(SqlCommand command, string key, object value)
        {
            if (value is string)
            {
                command.Parameters.Add(key, SqlDbType.VarChar, 80).Value = value;
            }
            else if (value is double)
            {
                command.Parameters.Add(key, SqlDbType.Real).Value = (float)(double)value;
            }
            else
            {
                command.Parameters.Add(key, SqlDbType.Int).Value = value;
            }
        }
        private static bool Same(string field, object left, object right)
        {
            if (left is string || right is string)
            {
                return string.Equals(Convert.ToString(left).Trim(), Convert.ToString(right).Trim(), StringComparison.Ordinal);
            }

            if (field == "linearDencity")
            {
                return Convert.ToSingle(left) == Convert.ToSingle(right);
            }

            return Convert.ToInt64(left) == Convert.ToInt64(right);
        }
        public async Task<List<QueueProductionRow>> LoadAsync(int press, int status)
        {
            CheckPress(press);
            using (var connection = new SqlConnection(connectionString))
            {
                await connection.OpenAsync();
                await user.RevalidateAsync(connection, null, CancellationToken.None);
                using (var command = Command(connection, null, "SELECT TOP(500) " + Columns + " FROM dbo.epicsProduction2 WHERE pressNum=@press AND (@status=-99 OR status=@status) ORDER BY CASE WHEN @status=2 THEN -CONVERT(bigint,tid) ELSE productionOrder END,tid"))
                {
                    Parameter(command, "@press", press);
                    Parameter(command, "@status", status);
                    var rows = new List<QueueProductionRow>();
                    using (var reader = await command.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            rows.Add(Read(reader));
                        }
                    }

                    return rows;
                }
            }
        }
        private static void CheckPress(int press)
        {
            if (press != 1 && press != 2)
            {
                throw new InvalidDataException("Select Press 1 or Press 2.");
            }
        }
        private async Task Mutate(Func<SqlConnection, SqlTransaction, OperatorRole, Task> action, CancellationToken cancellationToken = default(CancellationToken))
        {
            await _unitOfWork.ExecuteAsync(connectionString, async (connection, transaction, token) =>
            {
                var roles = await user.RevalidateAsync(connection, transaction, token);
                await action(connection, transaction, roles);
                using (var command = Command(connection, transaction, "UPDATE dbo.users SET needsUpdate=1"))
                {
                    await command.ExecuteNonQueryAsync(token);
                }

                return true;
            }, cancellationToken);
        }
        private static async Task<QueueProductionRow> LockedRow(SqlConnection connection, SqlTransaction transaction, QueueProductionRow expected, bool allowMissing = false)
        {
            using (var command = Command(connection, transaction, "SELECT " + Columns + " FROM dbo.epicsProduction2 WITH(UPDLOCK,HOLDLOCK) WHERE tid=@id"))
            {
                Parameter(command, "@id", expected.Id);
                using (var reader = await command.ExecuteReaderAsync())
                {
                    if (!await reader.ReadAsync())
                    {
                        if (allowMissing)
                        {
                            return null;
                        }

                        throw new EditConflictException("The production row was removed. Refresh before editing.");
                    }
                    var current = Read(reader);
                    if (await reader.ReadAsync() || current.Die != expected.Die || current.Press != expected.Press || current.So != expected.So
                        || current.Status != expected.Status || current.IsVirtual != expected.IsVirtual)
                    {
                        throw new EditConflictException("The production row changed. Refresh before editing.");
                    }

                    return current;
                }
            }
        }
        internal static void ValidateChanges(QueueProductionRow original, QueueProductionRow desired, OperatorRole roles)
        {
            ApexStackPlan.Wpf.Domain.ProductionEditValidator.Default.Validate(original, desired, roles);
        }
        internal Task<List<string>> LoadTempersAsync()
        {
            return TemperCatalog.LoadAsync(temperSource);
        }
        public Task SaveAsync(QueueProductionRow original, QueueProductionRow desired, DatabaseEditBatch additionalEdits = null)
        {
            return SaveAsync(original, desired, additionalEdits, CancellationToken.None);
        }

        public async Task SaveAsync(QueueProductionRow original, QueueProductionRow desired, DatabaseEditBatch additionalEdits, CancellationToken cancellationToken)
        {
            if (desired.Temper != original.Temper)
            {
                await TemperCatalog.ValidateAsync(temperSource, desired.Temper);
            }

            await Mutate(async (connection, transaction, roles) =>
            {
                ValidateChanges(original, desired, roles);
                var current = await LockedRow(connection, transaction, original);
                if (desired.Status == 1 && original.Status != 1)
                {
                    await DestinationChangeStore.DemandNoHoldAsync(connection, transaction, original.Press, cancellationToken, desired.So);
                }
                var before = original.Values();
                var actual = current.Values();
                var changes = desired.Values().Where(value => !Same(value.Key, before[value.Key], value.Value)).ToArray();
                foreach (var value in changes)
                {
                    if (!Same(value.Key, actual[value.Key], before[value.Key]) && !Same(value.Key, actual[value.Key], value.Value))
                    {
                        throw new EditConflictException("A changed field was updated by another operator. Refresh before saving.");
                    }
                }

                if (additionalEdits?.Any == true)
                {
                    OperatorSession.Require(roles, OperatorRole.Office);
                    if (additionalEdits.Profiles.Any(edit => edit.Die != original.Die) || additionalEdits.Orders.Any(edit => edit.Original.Id != original.Id || edit.Original.Press != original.Press))
                    {
                        throw new InvalidDataException("Inline edits must belong to the selected production order and die.");
                    }

                    foreach (var edit in additionalEdits.Profiles)
                    {
                        await ProductionEditStore.SaveProfile(connection, transaction, edit, cancellationToken);
                    }

                    foreach (var edit in additionalEdits.Orders)
                    {
                        await ProductionEditStore.SaveOrder(connection, transaction, edit, cancellationToken);
                    }
                }
                if (changes.Length == 0)
                {
                    return;
                }

                using (var command = Command(connection, transaction, "UPDATE dbo.epicsProduction2 SET " + string.Join(",", changes.Select((value, i) => value.Key + "=@v" + i)) + " WHERE tid=@id"))
                {
                    Parameter(command, "@id", original.Id);
                    for (int i = 0; i < changes.Length; i++)
                    {
                        Parameter(command, "@v" + i, changes[i].Value);
                    }

                    if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
                    {
                        throw new EditConflictException("The production row was not updated exactly once.");
                    }
                }
                if (changes.Any(value => value.Key == "doubleLength") && !(additionalEdits?.Profiles.Any(edit => edit.Die == original.Die && edit.Desired.Any(field => field.Key.StartsWith("sp", StringComparison.Ordinal) && (edit.Original == null || !DatabaseEditBatch.Equal(edit.Original[field.Key], field.Value)))) ?? false))
                {
                    bool[] slots = LegacySpacerSelection.Calculate(desired.Length, LegacyProductionRules.IsDouble(desired.DoubleLengthCode, desired.Length));
                    using (var command = Command(connection, transaction, @"IF NOT EXISTS(SELECT die FROM dbo.profileCode WITH(UPDLOCK,HOLDLOCK) WHERE die=@die)
INSERT dbo.profileCode(die,angle,interProfileSpace,multiplicity,inComb,sp1,sp2,sp3,sp4,sp5,sp6,sp7,sp8) VALUES(@die,0,0,1,0,0,0,0,0,0,0,0,0);
UPDATE dbo.profileCode SET sp1=@s0,sp2=@s1,sp3=@s2,sp4=@s3,sp5=@s4,sp6=@s5,sp7=@s6,sp8=@s7 WHERE die=@die"))
                    {
                        Parameter(command, "@die", original.Die);
                        for (int i = 0; i < 8; i++)
                        {
                            Parameter(command, "@s" + i, slots[i] ? 1 : 0);
                        }

                        await command.ExecuteNonQueryAsync(cancellationToken);
                    }
                }
            }, cancellationToken);
        }
        public Task MoveBeforeAsync(QueueProductionRow expected, QueueProductionRow before, bool makeNext)
        {
            CheckPress(expected.Press);
            return Mutate(async (connection, transaction, roles) =>
            {
                var current = await LockedRow(connection, transaction, expected);
                if (current.Status != 0 || current.Sequence != expected.Sequence || (makeNext && current.InBaskets != 0))
                {
                    throw new EditConflictException("Only scheduled rows can move; a next job must have no quantity already in baskets. Refresh before retrying.");
                }

                var rows = new List<QueueProductionRow>();
                using (var command = Command(connection, transaction, "SELECT " + Columns + " FROM dbo.epicsProduction2 WITH(UPDLOCK,HOLDLOCK) WHERE pressNum=@press AND status=0 AND (@unstarted=0 OR ISNULL(quantityInBaskets,0)=0) ORDER BY productionOrder,tid"))
                {
                    Parameter(command, "@press", expected.Press);
                    Parameter(command, "@unstarted", makeNext ? 1 : 0);
                    using (var reader = await command.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            rows.Add(Read(reader));
                        }
                    }
                }
                var moving = rows.Single(row => row.Id == expected.Id);
                rows.Remove(moving);
                int position = 0;
                if (!makeNext)
                {
                    position = rows.FindIndex(row => before != null && row.Id == before.Id && row.Sequence == before.Sequence && row.Press == before.Press && row.So == before.So);
                    if (position < 0)
                    {
                        throw new EditConflictException("The destination row changed. Refresh before moving the job.");
                    }
                }
                rows.Insert(position, moving);
                int sequence = rows.Min(row => row.Sequence);
                foreach (var row in rows)
                {
                    using (var command = Command(connection, transaction, "UPDATE dbo.epicsProduction2 SET productionOrder=@sequence" + (makeNext && row.Id == moving.Id ? ",quantityInBaskets=0,doubleLength=0,onNextBasket=0,onNextLayer=0" : "") + " WHERE tid=@id"))
                    {
                        Parameter(command, "@sequence", sequence);
                        Parameter(command, "@id", row.Id);
                        if (await command.ExecuteNonQueryAsync() != 1)
                        {
                            throw new EditConflictException("A queue row changed while reordering.");
                        }
                    }
                    sequence = checked(sequence + 1);
                }
            });
        }
        public Task CreateVirtualAsync(int press, int die)
        {
            CheckPress(press);
            if (die < 1001)
            {
                throw new InvalidDataException("Enter a die number of at least 1001.");
            }

            return Mutate(async (connection, transaction, roles) =>
            {
                using (var command = Command(connection, transaction, @"INSERT dbo.epicsProduction2
(pressNum,die,productionOrder,status,totalQuantity,quantityInBaskets,temper,length,linearDencity,doubleLength,onNextBasket,onNextLayer,scheduleDate,scheduleShift,soNum,profileSpacing,inComb,isVirtual)
SELECT @press,@die,ISNULL(MAX(productionOrder),0)+1,0,1,0,'T1',6000,0.1,0,0,0,'virtual','.','null',0,0,1 FROM dbo.epicsProduction2 WITH(UPDLOCK,HOLDLOCK) WHERE pressNum=@press"))
                {
                    Parameter(command, "@press", press);
                    Parameter(command, "@die", die);
                    if (await command.ExecuteNonQueryAsync() != 1)
                    {
                        throw new EditConflictException("The virtual production row was not created.");
                    }
                }
            });
        }
        internal static bool CanDelete(QueueProductionRow row)
        {
            return row != null && row.Id > 0 && (row.Press == 1 || row.Press == 2) && (row.Status == 0 || row.Status == -1) && row.InBaskets == 0;
        }
        internal async Task<bool> DeleteAsync(QueueProductionRow expected)
        {
            if (!CanDelete(expected))
            {
                throw new InvalidDataException("Only an initial or scheduled order with no basket quantity can be deleted. Finish/review started production instead.");
            }

            bool deleted = false;
            await Mutate(async (connection, transaction, roles) =>
            {
                deleted = false;
                var current = await LockedRow(connection, transaction, expected, true);
                if (current == null)
                {
                    return; // A confirmed read/retry can resolve an already removed row.
                }

                if (!CanDelete(current) || current.Sequence != expected.Sequence || current.NextLayer != expected.NextLayer || current.NextBasket != expected.NextBasket
                    || current.Values().Any(value => !Same(value.Key, value.Value, expected.Values()[value.Key])))
                {
                    throw new EditConflictException("The production order changed after selection. Refresh and confirm the current order before deleting.");
                }

                using (var command = Command(connection, transaction, "DELETE dbo.epicsProduction2 WHERE tid=@id AND pressNum=@press AND status=@status AND ISNULL(quantityInBaskets,0)=0; SELECT @@ROWCOUNT"))
                {
                    Parameter(command, "@id", expected.Id);
                    Parameter(command, "@press", expected.Press);
                    Parameter(command, "@status", expected.Status);
                    if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 1)
                    {
                        throw new EditConflictException("The production row was not deleted exactly once.");
                    }
                }
                using (var command = Command(connection, transaction, "SELECT COUNT(*) FROM dbo.epicsProduction2 WHERE tid=@id"))
                {
                    Parameter(command, "@id", expected.Id);
                    if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 0)
                    {
                        throw new EditConflictException("The database retained/recreated the production row. Deletion was rolled back.");
                    }
                }
                deleted = true;
            });
            return deleted;
        }
    }
}
