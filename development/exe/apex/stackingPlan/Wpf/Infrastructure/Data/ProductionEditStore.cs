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
    internal sealed class ProductionEditStore : IProfileEditRepository
    {
        private readonly ISqlUnitOfWork _unitOfWork;
        private readonly string connectionString;
        private readonly OperatorSession user;
        public ProductionEditStore(string readConnectionString, OperatorSession user = null, ISqlUnitOfWork unitOfWork = null)
        {
            _unitOfWork = unitOfWork ?? SqlUnitOfWork.Default;
            this.user = user;
            var builder = new SqlConnectionStringBuilder(readConnectionString)
            {
                ApplicationIntent = ApplicationIntent.ReadWrite,
                ApplicationName = "ApexStackPlan.Wpf.EditSave",
                Enlist = false
            };
            connectionString = builder.ConnectionString;
        }
        internal static SqlCommand Command(SqlConnection connection, SqlTransaction transaction, string text)
        {
            return new SqlCommand(text, connection, transaction) { CommandTimeout = 10 };
        }
        private static void Number(SqlCommand command, string name, object value)
        {
            command.Parameters.Add(name, value is double ? SqlDbType.Float : SqlDbType.Int).Value = value;
        }

        public async Task SaveAsync(DatabaseEditBatch batch, CancellationToken token)
        {
            if (!batch.Any)
            {
                return;
            }

            if (user == null)
            {
                throw new UnauthorizedAccessException("Sign in before saving production edits.");
            }

            await _unitOfWork.ExecuteAsync(connectionString, async (connection, transaction, cancellationToken) =>
            {
                var roles = await user.RevalidateAsync(connection, transaction, token).ConfigureAwait(false);
                OperatorSession.Require(roles, OperatorRole.Office);
                foreach (var edit in batch.Profiles)
                {
                    await SaveProfile(connection, transaction, edit, token).ConfigureAwait(false);
                }

                foreach (var edit in batch.Orders)
                {
                    await SaveOrder(connection, transaction, edit, token).ConfigureAwait(false);
                }

                using (var command = Command(connection, transaction, "UPDATE dbo.users SET needsUpdate=1"))
                {
                    await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }

                token.ThrowIfCancellationRequested();
                // The UI cannot cancel during commit; a provider failure here
                // may have an unknown outcome. Desired-value checks make retry safe.


                return true;
            }, token);
        }

        internal static async Task SaveProfile(SqlConnection connection, SqlTransaction transaction, ProfileDatabaseEdit edit, CancellationToken token)
        {
            if (edit.AutomaticSource != null)
            {
                await ReadOrder(connection, transaction, edit.AutomaticSource, true, token).ConfigureAwait(false);
            }

            Dictionary<string, object> current = null;
            using (var command = Command(connection, transaction, "SELECT angle,interProfileSpace,multiplicity,inComb,sp1,sp2,sp3,sp4,sp5,sp6,sp7,sp8 FROM dbo.profileCode WITH (UPDLOCK,HOLDLOCK) WHERE die=@die"))
            {
                Number(command, "@die", edit.Die);
                using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        current = new Dictionary<string, object>();
                        for (int i = 0; i < 12; i++)
                        {
                            current[reader.GetName(i)] = reader.IsDBNull(i) ? (i == 2 ? 1 : 0) : reader.GetValue(i);
                        }

                        current["multiplicity"] = Math.Max(1, Convert.ToInt32(current["multiplicity"], CultureInfo.InvariantCulture));
                        for (int i = 3; i < 12; i++)
                        {
                            current[reader.GetName(i)] = Convert.ToInt32(current[reader.GetName(i)], CultureInfo.InvariantCulture) == 0 ? 0 : 1;
                        }

                        if (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            throw new EditConflictException("More than one profile settings row exists for die " + edit.Die + ". Nothing was saved.");
                        }
                    }
                }
            }
            if (current == null)
            {
                if (edit.Original != null)
                {
                    throw new EditConflictException("Profile settings for die " + edit.Die + " were removed. Nothing was saved.");
                }

                var fields = edit.Desired.Keys.ToArray();
                using (var command = Command(connection, transaction, "INSERT INTO dbo.profileCode (die," + string.Join(",", fields) + ") VALUES (@die," + string.Join(",", fields.Select((value, i) => "@v" + i)) + ")"))
                {
                    Number(command, "@die", edit.Die);
                    for (int i = 0; i < fields.Length; i++)
                    {
                        Number(command, "@v" + i, edit.Desired[fields[i]]);
                    }

                    if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1)
                    {
                        throw new EditConflictException("The profile row could not be created. Nothing was saved.");
                    }
                }
                return;
            }
            var changes = new Dictionary<string, object>();
            foreach (var value in edit.Desired)
            {
                if (edit.Original != null && DatabaseEditBatch.Equal(edit.Original[value.Key], value.Value))
                {
                    continue;
                }

                if (DatabaseEditBatch.Equal(current[value.Key], value.Value))
                {
                    continue;
                }

                if (edit.Original == null || !DatabaseEditBatch.Equal(current[value.Key], edit.Original[value.Key]))
                {
                    throw new EditConflictException("Profile settings for die " + edit.Die + " changed in another session. Nothing was saved. Reset edits and reopen the editor after refreshing.");
                }

                changes[value.Key] = value.Value;
            }
            await Update(connection, transaction, "profileCode", "die", edit.Die, changes, token).ConfigureAwait(false);
        }

        private static async Task<Dictionary<string, object>> ReadOrder(SqlConnection connection, SqlTransaction transaction, ProductionOrder expected, bool checkLength, CancellationToken token)
        {
            using (var command = Command(connection, transaction, "SELECT soNum,die,pressNum,status,onNextLayer,onNextBasket,length,doubleLength FROM dbo.epicsProduction2 WITH (UPDLOCK,HOLDLOCK) WHERE tid=@id"))
            {
                Number(command, "@id", expected.Id);
                using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        throw new EditConflictException("The selected production row no longer exists. Nothing was saved.");
                    }

                    Func<int, int> integer = i => reader.IsDBNull(i) ? 0 : Convert.ToInt32(reader.GetValue(i), CultureInfo.InvariantCulture);
                    if (!string.Equals(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture).Trim(), (expected.So ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
                        || integer(1) != expected.Die || integer(2) != expected.Press || integer(3) != 0
                        || (checkLength && (integer(6) != expected.LengthMm || LegacyProductionRules.IsDouble(integer(7), integer(6)) != expected.DoubleLength)))
                    {
                        throw new EditConflictException("The selected production row changed or is no longer scheduled. Nothing was saved. Refresh before editing again.");
                    }

                    var values = new Dictionary<string, object> { { "onNextLayer", integer(4) == 0 ? 0 : 1 }, { "onNextBasket", integer(5) == 0 ? 0 : 1 } };
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        throw new EditConflictException("The production row ID is not unique. Nothing was saved.");
                    }

                    return values;
                }
            }
        }
        internal static async Task SaveOrder(SqlConnection connection, SqlTransaction transaction, OrderDatabaseEdit edit, CancellationToken token)
        {
            var current = await ReadOrder(connection, transaction, edit.Original, false, token).ConfigureAwait(false);
            var changes = new Dictionary<string, object>();
            foreach (var value in edit.Desired)
            {
                if (DatabaseEditBatch.Equal(current[value.Key], value.Value))
                {
                    continue;
                }

                int original = (value.Key == "onNextLayer" ? edit.Original.OnNextLayer : edit.Original.OnNextBasket) ? 1 : 0;
                if (!DatabaseEditBatch.Equal(current[value.Key], original))
                {
                    throw new EditConflictException("Placement flags changed in another session. Nothing was saved.");
                }

                changes[value.Key] = value.Value;
            }
            await Update(connection, transaction, "epicsProduction2", "tid", edit.Original.Id, changes, token).ConfigureAwait(false);
        }
        private static async Task Update(SqlConnection connection, SqlTransaction transaction, string table, string key, int id, Dictionary<string, object> values, CancellationToken token)
        {
            if (values.Count == 0)
            {
                return;
            }

            var fields = values.Keys.ToArray();
            using (var command = Command(connection, transaction, "UPDATE dbo." + table + " SET " + string.Join(",", fields.Select((value, i) => value + "=@v" + i)) + " WHERE " + key + "=@id"))
            {
                Number(command, "@id", id);
                for (int i = 0; i < fields.Length; i++)
                {
                    Number(command, "@v" + i, values[fields[i]]);
                }

                if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1)
                {
                    throw new EditConflictException("A saved row did not match exactly once. Nothing was saved.");
                }
            }
        }
    }
}
