using System;
using System.Data;
using System.Data.SqlClient;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    [Flags]
    internal enum OperatorRole
    {
        None = 0, Office = 1, Press = 2, Stacker = 4
    }
    internal sealed class OperatorSession
    {
        public int Id
        {
            get; private set;
        }
        public string Name
        {
            get; private set;
        }
        public OperatorRole Roles
        {
            get; private set;
        }
        private string source;
        private OperatorSession()
        {
        }
        public bool Has(OperatorRole role)
        {
            return (Roles & role) == role;
        }
        private static string Source(string connectionString)
        {
            var builder = new SqlConnectionStringBuilder(connectionString);
            return builder.DataSource + "\n" + builder.InitialCatalog;
        }
        public static async Task<OperatorSession> LoginAsync(string connectionString, string name, string password, CancellationToken token)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0 || name.Length > 30)
            {
                throw new UnauthorizedAccessException("Enter a valid application user name and password.");
            }

            using (var connection = new SqlConnection(connectionString))
            {
                await connection.OpenAsync(token).ConfigureAwait(false);
                using (var command = new SqlCommand("SELECT tid,login,password,office,press,stacker FROM dbo.users WHERE LTRIM(RTRIM(login))=@login", connection) { CommandTimeout = 10 })
                {
                    command.Parameters.Add("@login", SqlDbType.VarChar, 30).Value = name;
                    using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (!await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            throw new UnauthorizedAccessException("User name or password is incorrect.");
                        }

                        bool matches = string.Equals(password, Convert.ToString(reader.GetValue(2)).Trim(), StringComparison.Ordinal);
                        var session = new OperatorSession
                        {
                            Id = Convert.ToInt32(reader.GetValue(0)),
                            Name = Convert.ToString(reader.GetValue(1)).Trim(),
                            Roles = RolesFrom(reader, 3),
                            source = Source(connectionString)
                        };
                        if (await reader.ReadAsync(token).ConfigureAwait(false) || !matches)
                        {
                            throw new UnauthorizedAccessException("User name or password is incorrect.");
                        }

                        return session;
                    }
                }
            }
        }
        private static OperatorRole RolesFrom(SqlDataReader reader, int start)
        {
            OperatorRole roles = OperatorRole.None;
            for (int i = 0; i < 3; i++)
            {
                if (!reader.IsDBNull(start + i) && Convert.ToInt32(reader.GetValue(start + i)) == 1)
                {
                    roles |= (OperatorRole)(1 << i);
                }
            }

            return roles;
        }
        internal static async Task<OperatorSession> LoginAutomaticallyAsync(string connectionString, string name, CancellationToken token)
        {
            // The legacy workstation trusts Runtime/LoginName at startup; no stored/default password is needed.
            name = (name ?? "").Trim();
            if (name.Length == 0 || name.Length > 30)
            {
                throw new UnauthorizedAccessException("The automatic sign-in account is invalid. Sign in manually.");
            }

            using (var connection = new SqlConnection(connectionString))
            {
                await connection.OpenAsync(token).ConfigureAwait(false);
                using (var command = new SqlCommand("SELECT tid,login,office,press,stacker FROM dbo.users WHERE LTRIM(RTRIM(login))=@login", connection) { CommandTimeout = 10 })
                {
                    command.Parameters.Add("@login", SqlDbType.VarChar, 30).Value = name;
                    using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (!await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            throw new UnauthorizedAccessException("The automatic sign-in account was not found. Sign in manually.");
                        }

                        var session = new OperatorSession
                        {
                            Id = Convert.ToInt32(reader.GetValue(0)),
                            Name = Convert.ToString(reader.GetValue(1)).Trim(),
                            Roles = RolesFrom(reader, 2),
                            source = Source(connectionString)
                        };
                        if (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            throw new UnauthorizedAccessException("The automatic sign-in account is not unique. Sign in manually.");
                        }

                        return session;
                    }
                }
            }
        }
        internal async Task<OperatorRole> RevalidateAsync(SqlConnection connection, SqlTransaction transaction, CancellationToken token)
        {
            if (!string.Equals(source, Source(connection.ConnectionString), StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException("Sign in again for this database.");
            }

            using (var command = new SqlCommand("SELECT office,press,stacker FROM dbo.users WITH (HOLDLOCK) WHERE tid=@id AND LTRIM(RTRIM(login))=@login", connection, transaction) { CommandTimeout = 10 })
            {
                command.Parameters.Add("@id", SqlDbType.Int).Value = Id;
                command.Parameters.Add("@login", SqlDbType.VarChar, 30).Value = Name;
                using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        throw new UnauthorizedAccessException("This application user no longer exists. Sign in again.");
                    }

                    var roles = RolesFrom(reader, 0);
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        throw new UnauthorizedAccessException("Application user is not unique.");
                    }

                    return roles;
                }
            }
        }
        internal static void Require(OperatorRole actual, OperatorRole required)
        {
            if ((actual & required) != required)
            {
                throw new UnauthorizedAccessException("Your application permissions do not allow this change.");
            }
        }
    }
}
