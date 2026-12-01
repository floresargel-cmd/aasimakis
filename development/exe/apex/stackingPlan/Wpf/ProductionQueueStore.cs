using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal sealed class QueueProductionRow
    {
        public int Id { get; set; }
        public string So { get; set; }
        public int Die { get; set; }
        public int Press { get; set; }
        public int Sequence { get; set; }
        public int Status { get; set; }
        public int Total { get; set; }
        public int InBaskets { get; set; }
        public string Temper { get; set; }
        public int Length { get; set; }
        public double Density { get; set; }
        public int DoubleLengthCode { get; set; }
        public bool IsVirtual { get; set; }
        public bool NextLayer { get; set; }
        public bool NextBasket { get; set; }
        public string StatusText { get { return Status == 0 ? "Scheduled" : Status == 1 ? "On press" : Status == 2 ? "Finished" : Status == -1 ? "Initial" : "Pending"; } }
        public QueueProductionRow Copy() { return (QueueProductionRow)MemberwiseClone(); }
        internal Dictionary<string, object> Values()
        { return new Dictionary<string, object> { { "status", Status }, { "totalQuantity", Total }, { "quantityInBaskets", InBaskets },
            { "temper", Temper ?? "" }, { "length", Length }, { "linearDencity", Density }, { "doubleLength", DoubleLengthCode } }; }
    }

    internal sealed class ProductionQueueStore
    {
        private readonly string connectionString;
        private readonly OperatorSession user;
        private const string Columns = "tid,soNum,die,pressNum,productionOrder,status,totalQuantity,quantityInBaskets,temper,length,linearDencity,doubleLength,isVirtual,onNextLayer,onNextBasket";
        public ProductionQueueStore(string connectionString, OperatorSession user)
        {
            this.connectionString = new SqlConnectionStringBuilder(connectionString) { ApplicationIntent = ApplicationIntent.ReadWrite, ApplicationName = "ApexStackPlan.Wpf.Queue" }.ConnectionString;
            this.user = user ?? throw new UnauthorizedAccessException("Sign in before managing production.");
        }
        private static int Int(SqlDataReader reader, int column) { return reader.IsDBNull(column) ? 0 : Convert.ToInt32(reader.GetValue(column), CultureInfo.InvariantCulture); }
        private static QueueProductionRow Read(SqlDataReader reader)
        {
            return new QueueProductionRow { Id = Int(reader, 0), So = Convert.ToString(reader.GetValue(1)).Trim(), Die = Int(reader, 2), Press = Int(reader, 3), Sequence = Int(reader, 4),
                Status = Int(reader, 5), Total = Int(reader, 6), InBaskets = Int(reader, 7), Temper = Convert.ToString(reader.GetValue(8)).Trim(), Length = Int(reader, 9),
                Density = reader.IsDBNull(10) ? 0 : Convert.ToDouble(reader.GetValue(10), CultureInfo.InvariantCulture), DoubleLengthCode = Int(reader, 11), IsVirtual = Int(reader, 12) != 0,
                NextLayer = Int(reader, 13) != 0, NextBasket = Int(reader, 14) != 0 };
        }
        private static SqlCommand Command(SqlConnection connection, SqlTransaction transaction, string text)
        { return new SqlCommand(text, connection, transaction) { CommandTimeout = 10 }; }
        private static void Parameter(SqlCommand command, string key, object value)
        {
            if (value is string) command.Parameters.Add(key, SqlDbType.VarChar, 80).Value = value;
            else if (value is double) command.Parameters.Add(key, SqlDbType.Real).Value = (float)(double)value;
            else command.Parameters.Add(key, SqlDbType.Int).Value = value;
        }
        private static bool Same(string field, object left, object right)
        {
            if (left is string || right is string) return string.Equals(Convert.ToString(left).Trim(), Convert.ToString(right).Trim(), StringComparison.Ordinal);
            if (field == "linearDencity") return Convert.ToSingle(left) == Convert.ToSingle(right);
            return Convert.ToInt64(left) == Convert.ToInt64(right);
        }
        public async Task<List<QueueProductionRow>> LoadAsync(int press, int status)
        {
            CheckPress(press);
            using (var connection = new SqlConnection(connectionString))
            {
                await connection.OpenAsync(); await user.RevalidateAsync(connection, null, CancellationToken.None);
                using (var command = Command(connection, null, "SELECT TOP(500) " + Columns + " FROM dbo.epicsProduction2 WHERE pressNum=@press AND (@status=-99 OR status=@status) ORDER BY CASE WHEN @status=2 THEN -CONVERT(bigint,tid) ELSE productionOrder END,tid"))
                {
                    Parameter(command, "@press", press); Parameter(command, "@status", status);
                    var rows = new List<QueueProductionRow>();
                    using (var reader = await command.ExecuteReaderAsync()) while (await reader.ReadAsync()) rows.Add(Read(reader));
                    return rows;
                }
            }
        }
        private static void CheckPress(int press) { if (press != 1 && press != 2) throw new InvalidDataException("Select Press 1 or Press 2."); }
        private async Task Mutate(Func<SqlConnection, SqlTransaction, OperatorRole, Task> action)
        {
            using (var connection = new SqlConnection(connectionString))
            {
                await connection.OpenAsync();
                using (var transaction = connection.BeginTransaction(IsolationLevel.Serializable))
                {
                    try {
                        var roles = await user.RevalidateAsync(connection, transaction, CancellationToken.None);
                        await action(connection, transaction, roles);
                        using (var command = Command(connection, transaction, "UPDATE dbo.users SET needsUpdate=1")) await command.ExecuteNonQueryAsync();
                        transaction.Commit();
                    }
                    catch { try { transaction.Rollback(); } catch (SqlException) { } catch (InvalidOperationException) { } throw; }
                }
            }
        }
        private static async Task<QueueProductionRow> LockedRow(SqlConnection connection, SqlTransaction transaction, QueueProductionRow expected)
        {
            using (var command = Command(connection, transaction, "SELECT " + Columns + " FROM dbo.epicsProduction2 WITH(UPDLOCK,HOLDLOCK) WHERE tid=@id"))
            {
                Parameter(command, "@id", expected.Id);
                using (var reader = await command.ExecuteReaderAsync())
                {
                    if (!await reader.ReadAsync()) throw new EditConflictException("The production row was removed. Refresh before editing.");
                    var current = Read(reader);
                    if (await reader.ReadAsync() || current.Die != expected.Die || current.Press != expected.Press || current.So != expected.So
                        || current.Status != expected.Status || current.IsVirtual != expected.IsVirtual)
                        throw new EditConflictException("The production row changed. Refresh before editing.");
                    return current;
                }
            }
        }
        internal static void ValidateChanges(QueueProductionRow original, QueueProductionRow desired, OperatorRole roles)
        {
            CheckPress(original.Press);
            if (desired.Status < -1 || desired.Status > 2 || (desired.Total < 0 && desired.Total != original.Total) || (desired.InBaskets < 0 && desired.InBaskets != original.InBaskets)
                || (desired.Length < 1 && desired.Length != original.Length)
                || (desired.Density != original.Density && (double.IsNaN(desired.Density) || double.IsInfinity(desired.Density) || desired.Density < 0.1 || desired.Density > float.MaxValue))
                || (desired.Temper != original.Temper && (string.IsNullOrWhiteSpace(desired.Temper) || desired.Temper.Length > 16))
                || (desired.DoubleLengthCode != original.DoubleLengthCode && (desired.DoubleLengthCode < 1 || desired.DoubleLengthCode > 2)))
                throw new InvalidDataException("Enter valid status, nonnegative quantities, a positive length, density of at least 0.1, and a temper of up to 16 characters.");
            var before = original.Values();
            foreach (var value in desired.Values().Where(value => !Same(value.Key, before[value.Key], value.Value)))
            {
                switch (value.Key)
                {
                    case "status":
                        if (desired.Status == 1) OperatorSession.Require(roles, OperatorRole.Press);
                        if (desired.Status == 2) OperatorSession.Require(roles, OperatorRole.Stacker);
                        if (desired.Status == -1) throw new InvalidDataException("Use Scheduled to activate an initial production row.");
                        break;
                    case "totalQuantity": OperatorSession.Require(roles, OperatorRole.Office | OperatorRole.Stacker); break;
                    case "quantityInBaskets": OperatorSession.Require(roles, OperatorRole.Stacker); break;
                    case "temper": case "length": case "linearDencity":
                        OperatorSession.Require(roles, OperatorRole.Office);
                        if (!original.IsVirtual) throw new UnauthorizedAccessException("Temper, length and density are imported for this order. Only virtual production can edit them.");
                        break;
                    default: OperatorSession.Require(roles, OperatorRole.Office); break;
                }
            }
        }
        public Task SaveAsync(QueueProductionRow original, QueueProductionRow desired)
        {
            return Mutate(async (connection, transaction, roles) => {
                ValidateChanges(original, desired, roles);
                var current = await LockedRow(connection, transaction, original);
                var before = original.Values(); var actual = current.Values();
                var changes = desired.Values().Where(value => !Same(value.Key, before[value.Key], value.Value)).ToArray();
                foreach (var value in changes) if (!Same(value.Key, actual[value.Key], before[value.Key]) && !Same(value.Key, actual[value.Key], value.Value))
                    throw new EditConflictException("A changed field was updated by another operator. Refresh before saving.");
                if (changes.Length == 0) return;
                using (var command = Command(connection, transaction, "UPDATE dbo.epicsProduction2 SET " + string.Join(",", changes.Select((value, i) => value.Key + "=@v" + i)) + " WHERE tid=@id"))
                {
                    Parameter(command, "@id", original.Id);
                    for (int i = 0; i < changes.Length; i++) Parameter(command, "@v" + i, changes[i].Value);
                    if (await command.ExecuteNonQueryAsync() != 1) throw new EditConflictException("The production row was not updated exactly once.");
                }
                if (changes.Any(value => value.Key == "doubleLength"))
                {
                    bool[] slots = LegacySpacerSelection.Calculate(desired.Length, desired.DoubleLengthCode == 2);
                    using (var command = Command(connection, transaction, @"IF NOT EXISTS(SELECT die FROM dbo.profileCode WITH(UPDLOCK,HOLDLOCK) WHERE die=@die)
INSERT dbo.profileCode(die,angle,interProfileSpace,multiplicity,inComb,sp1,sp2,sp3,sp4,sp5,sp6,sp7,sp8) VALUES(@die,0,0,1,0,0,0,0,0,0,0,0,0);
UPDATE dbo.profileCode SET sp1=@s0,sp2=@s1,sp3=@s2,sp4=@s3,sp5=@s4,sp6=@s5,sp7=@s6,sp8=@s7 WHERE die=@die"))
                    {
                        Parameter(command, "@die", original.Die);
                        for (int i = 0; i < 8; i++) Parameter(command, "@s" + i, slots[i] ? 1 : 0);
                        await command.ExecuteNonQueryAsync();
                    }
                }
            });
        }
        public Task MoveBeforeAsync(QueueProductionRow expected, QueueProductionRow before, bool makeNext)
        {
            CheckPress(expected.Press);
            return Mutate(async (connection, transaction, roles) => {
                var current = await LockedRow(connection, transaction, expected);
                if (current.Status != 0 || current.Sequence != expected.Sequence || (makeNext && current.InBaskets != 0))
                    throw new EditConflictException("Only scheduled rows can move; a next job must have no quantity already in baskets. Refresh before retrying.");
                var rows = new List<QueueProductionRow>();
                using (var command = Command(connection, transaction, "SELECT " + Columns + " FROM dbo.epicsProduction2 WITH(UPDLOCK,HOLDLOCK) WHERE pressNum=@press AND status=0 AND (@unstarted=0 OR ISNULL(quantityInBaskets,0)=0) ORDER BY productionOrder,tid"))
                {
                    Parameter(command, "@press", expected.Press);
                    Parameter(command, "@unstarted", makeNext ? 1 : 0);
                    using (var reader = await command.ExecuteReaderAsync()) while (await reader.ReadAsync()) rows.Add(Read(reader));
                }
                var moving = rows.Single(row => row.Id == expected.Id); rows.Remove(moving);
                int position = 0;
                if (!makeNext)
                {
                    position = rows.FindIndex(row => before != null && row.Id == before.Id && row.Sequence == before.Sequence && row.Press == before.Press && row.So == before.So);
                    if (position < 0) throw new EditConflictException("The destination row changed. Refresh before moving the job.");
                }
                rows.Insert(position, moving);
                int sequence = rows.Min(row => row.Sequence);
                foreach (var row in rows)
                {
                    using (var command = Command(connection, transaction, "UPDATE dbo.epicsProduction2 SET productionOrder=@sequence" + (makeNext && row.Id == moving.Id ? ",quantityInBaskets=0,doubleLength=0,onNextBasket=0,onNextLayer=0" : "") + " WHERE tid=@id"))
                    {
                        Parameter(command, "@sequence", sequence); Parameter(command, "@id", row.Id);
                        if (await command.ExecuteNonQueryAsync() != 1) throw new EditConflictException("A queue row changed while reordering.");
                    }
                    sequence = checked(sequence + 1);
                }
            });
        }
        public Task CreateVirtualAsync(int press, int die)
        {
            CheckPress(press); if (die < 1001) throw new InvalidDataException("Enter a die number of at least 1001.");
            return Mutate(async (connection, transaction, roles) => {
                using (var command = Command(connection, transaction, @"INSERT dbo.epicsProduction2
(pressNum,die,productionOrder,status,totalQuantity,quantityInBaskets,temper,length,linearDencity,doubleLength,onNextBasket,onNextLayer,scheduleDate,scheduleShift,soNum,profileSpacing,inComb,isVirtual)
SELECT @press,@die,ISNULL(MAX(productionOrder),0)+1,0,1,0,'T1',6000,0.1,0,0,0,'virtual','.','null',0,0,1 FROM dbo.epicsProduction2 WITH(UPDLOCK,HOLDLOCK) WHERE pressNum=@press"))
                { Parameter(command, "@press", press); Parameter(command, "@die", die); if (await command.ExecuteNonQueryAsync() != 1) throw new EditConflictException("The virtual production row was not created."); }
            });
        }
    }
}
