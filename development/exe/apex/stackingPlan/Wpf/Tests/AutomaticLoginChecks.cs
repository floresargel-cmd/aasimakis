using System;
using System.Data.SqlClient;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal static class AutomaticLoginChecks
    {
        private static void Check(bool value, string message)
        {
            if (!value)
            {
                throw new InvalidDataException(message);
            }
        }
        private static async Task Execute(string source, string sql)
        {
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand(sql, connection))
                {
                    await command.ExecuteNonQueryAsync();
                }
            }
        }
        internal static async Task VerifyAsync(string source)
        {
            var builder = new SqlConnectionStringBuilder(source);
            if (builder.DataSource != @"(localdb)\MSSQLLocalDB" || !builder.InitialCatalog.StartsWith("ApexStackPlanSaveChecks_", StringComparison.Ordinal))
            {
                throw new InvalidDataException("Automatic login tests require an isolated fixture.");
            }

            var admin = await OperatorSession.LoginAutomaticallyAsync(source, " save-check ", CancellationToken.None);
            Check(admin.Id == 1 && admin.Name == "save-check" && admin.Has(OperatorRole.Office | OperatorRole.Press | OperatorRole.Stacker), "Automatic login did not load the database account/roles.");
            var viewer = await OperatorSession.LoginAutomaticallyAsync(source, "viewer", CancellationToken.None);
            Check(viewer.Roles == OperatorRole.None, "Automatic login invented permissions.");
            foreach (string invalid in new[] { "missing-account", "' OR 1=1--", "", new string('x', 31) })
            {
                bool denied = false;
                try
                {
                    await OperatorSession.LoginAutomaticallyAsync(source, invalid, CancellationToken.None);
                }
                catch (UnauthorizedAccessException) { denied = true; }
                Check(denied, "An invalid automatic account was accepted.");
            }
            await Execute(source, "INSERT dbo.users(tid,login,password,office,press,stacker) VALUES(6,'save-check','fixture-only',0,0,0)");
            try
            {
                bool denied = false;
                try
                {
                    await OperatorSession.LoginAutomaticallyAsync(source, "save-check", CancellationToken.None);
                }
                catch (UnauthorizedAccessException) { denied = true; }
                Check(denied, "A duplicate startup account was accepted.");
            }
            finally { await Execute(source, "DELETE dbo.users WHERE tid=6"); }
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                bool stopped = false;
                try
                {
                    await OperatorSession.LoginAutomaticallyAsync(source, "save-check", cancelled.Token);
                }
                catch (OperationCanceledException) { stopped = true; }
                Check(stopped, "Cancelled automatic login continued.");
            }
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand("SELECT COUNT(*) FROM dbo.users WHERE needsUpdate<>0", connection))
                {
                    Check(Convert.ToInt32(await command.ExecuteScalarAsync()) == 0, "Automatic login changed notifications.");
                }

                using (var transaction = connection.BeginTransaction())
                {
                    Check(await admin.RevalidateAsync(connection, transaction, CancellationToken.None) == admin.Roles, "Automatic session could not be revalidated.");
                    transaction.Rollback();
                }
            }
        }
    }
}
