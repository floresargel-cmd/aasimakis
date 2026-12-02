using System;
using System.Data;
using System.Data.SqlClient;
using System.IO;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    // Session-owned advisory lock prevents two WPF command writers using the
    // same database and endpoint. It does not coordinate with the Qt client.
    internal sealed class EquipmentCommandLease : IDisposable
    {
        private readonly string source, resource;
        private SqlConnection connection;
        internal EquipmentCommandLease(string source, string endpoint)
        {
            this.source = new SqlConnectionStringBuilder(source) { Pooling = false, ApplicationIntent = ApplicationIntent.ReadWrite }.ConnectionString;
            resource = "ApexStackPlan.Wpf.Plc:" + endpoint.ToLowerInvariant();
        }
        internal async Task AcquireAsync()
        {
            if (connection != null)
            {
                await CheckAsync();
                return;
            }
            connection = new SqlConnection(source);
            try
            {
                await connection.OpenAsync();
                using (var command = Command("DECLARE @result int; EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Session',@LockTimeout=0; SELECT @result"))
                {
                    if (Convert.ToInt32(await command.ExecuteScalarAsync()) < 0)
                    {
                        throw new InvalidDataException("Another WPF operator owns this equipment command connection. Close that session before sending.");
                    }
                }
            }
            catch { Dispose(); throw; }
        }
        private SqlCommand Command(string sql)
        {
            var command = new SqlCommand(sql, connection) { CommandTimeout = 5 };
            command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = resource;
            return command;
        }
        internal async Task CheckAsync()
        {
            if (connection == null)
            {
                return;
            }

            using (var command = Command("SELECT APPLOCK_MODE('public',@resource,'Session')"))
            {
                if (!string.Equals(Convert.ToString(await command.ExecuteScalarAsync()), "Exclusive", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("Equipment command ownership was lost. Disconnect and reconcile equipment before another send.");
                }
            }
        }
        public void Dispose()
        {
            connection?.Dispose();
            connection = null;
        }
        internal static async Task VerifyAsync(string source)
        {
            // The caller supplies only its isolated fixture database.
            using (var a = new EquipmentCommandLease(source, "fixture-controller"))
            using (var b = new EquipmentCommandLease(source, "fixture-controller"))
            using (var other = new EquipmentCommandLease(source, "other-fixture-controller"))
            {
                await a.AcquireAsync();
                await a.CheckAsync();
                await other.AcquireAsync();
                bool denied = false;
                try
                {
                    await b.AcquireAsync();
                }
                catch (InvalidDataException) { denied = true; }
                if (!denied)
                {
                    throw new InvalidDataException("Two WPF sessions acquired the same equipment.");
                }

                a.Dispose();
                await b.AcquireAsync();
                await b.CheckAsync();
            }
        }
    }
}
