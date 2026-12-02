using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ApexStackPlan.Wpf.Infrastructure.Data;

namespace ApexStackPlan.Wpf
{
    internal sealed class PlanningSettingsStore
    {
        private readonly ISqlUnitOfWork _unitOfWork;
        internal const string SupportKey = "namelayerMinSuportLength", ArcKey = "arcAngleForLine";
        private readonly string source;
        private readonly OperatorSession user;
        private readonly int fallbackLimit;
        private readonly double fallbackArc;
        internal PlanningSettingsStore(string source, OperatorSession user, int fallbackLimit = 20, double fallbackArc = 20, ISqlUnitOfWork unitOfWork = null)
        {
            _unitOfWork = unitOfWork ?? SqlUnitOfWork.Default;
            this.source = new SqlConnectionStringBuilder(source) { ApplicationIntent = ApplicationIntent.ReadWrite, ApplicationName = "ApexStackPlan.Wpf.Settings" }.ConnectionString;
            this.user = user;
            this.fallbackLimit = fallbackLimit == int.MaxValue ? 0 : fallbackLimit;
            this.fallbackArc = fallbackArc;
        }
        private static string Identity(string source)
        {
            var b = new SqlConnectionStringBuilder(source);
            return b.DataSource + "\n" + b.InitialCatalog;
        }
        internal static bool Number(string value, out double result)
        {
            return PlanningSettingNumbers.TryParse(value, out result);
        }
        private static SqlCommand Command(SqlConnection connection, SqlTransaction transaction, string sql)
        {
            return new SqlCommand(sql, connection, transaction) { CommandTimeout = 8 };
        }
        internal static async Task<PlanningSettingsSnapshot> ReadAsync(SqlConnection connection, SqlTransaction transaction, int userId, CancellationToken token)
        {
            var result = new PlanningSettingsSnapshot { Source = Identity(connection.ConnectionString), UserId = userId };
            string hint = transaction == null ? "" : " WITH(UPDLOCK,HOLDLOCK)";
            using (var command = Command(connection, transaction, "SELECT LTRIM(RTRIM(name)),value FROM dbo.settings" + hint + " WHERE LTRIM(RTRIM(name)) IN(@support,@arc)"))
            {
                command.Parameters.Add("@support", SqlDbType.VarChar, 50).Value = SupportKey;
                command.Parameters.Add("@arc", SqlDbType.VarChar, 50).Value = ArcKey;
                using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        string key = Convert.ToString(reader.GetValue(0));
                        var row = key.Equals(SupportKey, StringComparison.OrdinalIgnoreCase) ? result.Support : result.Arc;
                        if (row.Exists)
                        {
                            throw new InvalidDataException("Planning settings contain duplicate entries for " + key + ". Resolve the duplicate before planning or saving.");
                        }

                        row.Exists = true;
                        row.Raw = reader.IsDBNull(1) ? null : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture).Trim();
                    }
                }
            }
            if (userId > 0)
            {
                using (var command = Command(connection, transaction, "SELECT CASE WHEN COL_LENGTH('dbo.users','maxNoOfProfilesToLoad') IS NULL THEN 0 ELSE 1 END"))
                {
                    result.HasLimitColumn = Convert.ToInt32(await command.ExecuteScalarAsync(token).ConfigureAwait(false)) == 1;
                }

                if (result.HasLimitColumn)
                {
                    using (var command = Command(connection, transaction, "SELECT maxNoOfProfilesToLoad FROM dbo.users" + hint + " WHERE tid=@user"))
                    {
                        command.Parameters.Add("@user", SqlDbType.Int).Value = userId;
                        using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                        {
                            if (await reader.ReadAsync(token).ConfigureAwait(false))
                            {
                                result.Limit.Exists = true;
                                result.Limit.Raw = reader.IsDBNull(0) ? null : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture).Trim();
                            }
                            if (await reader.ReadAsync(token).ConfigureAwait(false))
                            {
                                throw new InvalidDataException("The application account is duplicated.");
                            }
                        }
                    }
                }
            }
            return result;
        }
        internal async Task<PlanningSettingsSnapshot> LoadAsync(CancellationToken token)
        {
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync(token);
                if (user != null)
                {
                    await user.RevalidateAsync(connection, null, token);
                }

                var loaded = await ReadAsync(connection, null, user?.Id ?? 0, token);
                loaded.FallbackLimit = fallbackLimit;
                loaded.FallbackArc = fallbackArc;
                return loaded;
            }
        }
        internal static EffectivePlanningSettings Effective(PlanningSettingsSnapshot snapshot, int fallbackLimit, double fallbackArc)
        {
            double support, arc;
            int limit;
            bool supportValid = Number(snapshot.Support.Raw, out support) && support >= 0 && support <= 100 && support == Math.Truncate(support);
            bool arcValid = Number(snapshot.Arc.Raw, out arc) && arc >= 10 && arc <= 45;
            bool limitValid = int.TryParse(snapshot.Limit.Raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out limit) && limit >= 0;
            return new EffectivePlanningSettings
            {
                MinimumSupport = supportValid ? support : 0,
                ArcAngle = arcValid ? arc : fallbackArc,
                ProfileLimit = limitValid ? (limit == int.MaxValue ? 0 : limit) : (fallbackLimit == int.MaxValue ? 0 : fallbackLimit),
                Notice = supportValid && support >= 66 && support <= 90 && arcValid ? null : "Missing/invalid planning settings · Review Settings"
            };
        }
        private static bool Equal(PlanningSettingRow a, PlanningSettingRow b)
        {
            if (a.Exists != b.Exists)
            {
                return false;
            }

            double left, right;
            if (Number(a.Raw, out left) && Number(b.Raw, out right))
            {
                return left == right;
            }

            return string.Equals(a.Raw, b.Raw, StringComparison.Ordinal);
        }
        private static PlanningSettingRow Desired(double value)
        {
            return new PlanningSettingRow { Exists = true, Raw = value.ToString("0.##", CultureInfo.InvariantCulture) };
        }
        internal async Task<bool> SaveAsync(PlanningSettingsSnapshot original, PlanningSettingsValues values, CancellationToken token)
        {
            values.Validate();
            if (user == null)
            {
                throw new UnauthorizedAccessException("Sign in to save planning settings.");
            }

            if (original == null || original.UserId != user.Id || !string.Equals(original.Source, Identity(source), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Reload settings for the current application account and database.");
            }

            var support = Desired(values.MinimumSupport);
            var arc = Desired(values.ArcAngle);
            var limit = Desired(values.ProfileLimit == int.MaxValue ? 0 : values.ProfileLimit);
            // int.MaxValue is the legacy representation of the UI's zero/all.
            var oldLimit = original.Limit.Copy();
            if (oldLimit.Raw == int.MaxValue.ToString(CultureInfo.InvariantCulture))
            {
                oldLimit.Raw = "0";
            }

            var loadedValues = original.Values(original.FallbackLimit, original.FallbackArc);
            double supportBefore, arcBefore;
            bool validSupport = Number(original.Support.Raw, out supportBefore) && supportBefore >= 66 && supportBefore <= 90 && supportBefore == Math.Truncate(supportBefore);
            bool validArc = Number(original.Arc.Raw, out arcBefore) && arcBefore >= 10 && arcBefore <= 45;
            bool changeSupport = !validSupport || values.MinimumSupport != loadedValues.MinimumSupport, changeArc = !validArc || values.ArcAngle != loadedValues.ArcAngle,
                changeLimit = original.HasLimitColumn && !Equal(oldLimit, limit);
            if (!original.HasLimitColumn && values.ProfileLimit != original.FallbackLimit)
            {
                throw new InvalidDataException("The account profile-limit column is unavailable.");
            }

            return await _unitOfWork.ExecuteAsync(source, async (connection, transaction, cancellationToken) =>
            {
                await user.RevalidateAsync(connection, transaction, token);
                var current = await ReadAsync(connection, transaction, user.Id, token);
                bool written = false;
                var shared = new[] { new { Key = SupportKey, Changed = changeSupport, Original = original.Support, Current = current.Support, Desired = support },
                            new { Key = ArcKey, Changed = changeArc, Original = original.Arc, Current = current.Arc, Desired = arc } };
                foreach (var field in shared.Where(field => field.Changed))
                {
                    if (Equal(field.Current, field.Desired))
                    {
                        continue;
                    }

                    if (!Equal(field.Current, field.Original))
                    {
                        throw new EditConflictException("The changed setting '" + field.Key + "' was updated by another operator. Nothing was saved; reload and review.");
                    }

                    using (var command = Command(connection, transaction, field.Current.Exists ? "UPDATE dbo.settings SET value=@value WHERE LTRIM(RTRIM(name))=@key; SELECT @@ROWCOUNT"
                        : "INSERT dbo.settings(name,value) VALUES(@key,@value); SELECT @@ROWCOUNT"))
                    {
                        command.Parameters.Add("@key", SqlDbType.VarChar, 50).Value = field.Key;
                        command.Parameters.Add("@value", SqlDbType.VarChar, 50).Value = field.Desired.Raw;
                        if (Convert.ToInt32(await command.ExecuteScalarAsync(token)) != 1)
                        {
                            throw new EditConflictException("The planning setting was not saved exactly once.");
                        }

                        written = true;
                    }
                }
                if (changeLimit)
                {
                    var actualLimit = current.Limit.Copy();
                    if (actualLimit.Raw == int.MaxValue.ToString(CultureInfo.InvariantCulture))
                    {
                        actualLimit.Raw = "0";
                    }

                    if (!current.HasLimitColumn || !current.Limit.Exists)
                    {
                        throw new EditConflictException("The account settings are unavailable. Reload before saving.");
                    }

                    if (!Equal(actualLimit, limit))
                    {
                        if (!Equal(actualLimit, oldLimit))
                        {
                            throw new EditConflictException("Your profile limit changed in another session. Nothing was saved; reload and review.");
                        }

                        using (var command = Command(connection, transaction, "UPDATE dbo.users SET maxNoOfProfilesToLoad=@limit WHERE tid=@user; SELECT @@ROWCOUNT"))
                        {
                            command.Parameters.Add("@limit", SqlDbType.Int).Value = values.ProfileLimit;
                            command.Parameters.Add("@user", SqlDbType.Int).Value = user.Id;
                            if (Convert.ToInt32(await command.ExecuteScalarAsync(token)) != 1)
                            {
                                throw new EditConflictException("The account limit was not saved exactly once.");
                            }

                            written = true;
                        }
                    }
                }
                if (written)
                {
                    using (var command = Command(connection, transaction, "UPDATE dbo.users SET needsUpdate=1"))
                    {
                        await command.ExecuteNonQueryAsync(token);
                    }
                }

                token.ThrowIfCancellationRequested();
                return written;
            }, token);
        }
    }
}
