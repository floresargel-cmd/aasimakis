using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Transactions;
using ApexStackPlan.Wpf.Infrastructure.Data;

namespace ApexStackPlan.Wpf.Tests
{
    internal static class TransactionResilienceChecks
    {
        private sealed class DatabaseFailure : Exception
        {
            internal DatabaseFailure(int number)
            {
                Number = number;
            }
            internal int Number
            {
                get;
            }
        }

        private sealed class FakeSession : ISqlTransactionSession
        {
            internal int Commits, Rollbacks;
            internal bool Disposed, RollbackSucceeds = true;
            internal Action OpenAction, CommitAction;
            public SqlConnection Connection => null;
            public SqlTransaction Transaction => null;
            public Task OpenAsync(CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                OpenAction?.Invoke();
                return Task.CompletedTask;
            }
            public void Commit()
            {
                Commits++;
                CommitAction?.Invoke();
            }
            public bool TryRollback(out Exception rollbackError)
            {
                Rollbacks++;
                rollbackError = RollbackSucceeds ? null : new InvalidOperationException("Fixture rollback failure");
                return RollbackSucceeds;
            }
            public void Dispose()
            {
                Disposed = true;
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidDataException(message);
            }
        }

        private static SqlUnitOfWork Executor(List<FakeSession> sessions, Action<int, FakeSession> configure = null, Action delay = null)
        {
            return new SqlUnitOfWork(source =>
            {
                var session = new FakeSession();
                sessions.Add(session);
                configure?.Invoke(sessions.Count, session);
                return session;
            }, (duration, token) =>
            {
                token.ThrowIfCancellationRequested();
                Check(duration.TotalMilliseconds >= 200 && duration.TotalMilliseconds <= 500, "Retry backoff outside bounds.");
                delay?.Invoke();
                return Task.CompletedTask;
            }, error => (error as DatabaseFailure)?.Number);
        }

        internal static async Task VerifyAsync()
        {
            var sessions = new List<FakeSession>();
            int attempts = 0, delays = 0;
            var executor = Executor(sessions, delay: () => delays++);
            int answer = await executor.ExecuteAsync("fixture", (connection, transaction, token) =>
            {
                if (++attempts == 1)
                {
                    throw new DatabaseFailure(1205);
                }

                return Task.FromResult(42);
            }, CancellationToken.None);
            Check(answer == 42 && sessions.Count == 2 && delays == 1 && sessions[0].Rollbacks == 1 && sessions[0].Disposed && sessions[1].Commits == 1, "Deadlock must roll back and retry the complete operation on a fresh session.");

            sessions.Clear();
            attempts = 0;
            delays = 0;
            bool exhausted = false;
            try
            {
                await Executor(sessions, delay: () => delays++).ExecuteAsync<int>("fixture", (c, t, token) => { attempts++; throw new DatabaseFailure(1205); }, CancellationToken.None);
            }
            catch (DatabaseFailure) { exhausted = true; }
            Check(exhausted && attempts == 3 && delays == 2 && sessions.TrueForAll(session => session.Disposed && session.Commits == 0), "Deadlock retries must be bounded and dispose every attempt.");

            sessions.Clear();
            attempts = 0;
            await Executor(sessions, (attempt, session) => { if (attempt == 1) { session.OpenAction = () => { throw new DatabaseFailure(10054); }; } })
                .ExecuteAsync("fixture", (c, t, token) => { attempts++; return Task.FromResult(true); }, CancellationToken.None);
            Check(sessions.Count == 2 && attempts == 1, "Opening failures must not replay work that never started.");

            foreach (int number in new[] { 1222, -2, 3960 })
            {
                sessions.Clear();
                attempts = 0;
                await Executor(sessions).ExecuteAsync("fixture", (c, t, token) => { if (++attempts == 1) { throw new DatabaseFailure(number); } return Task.FromResult(true); }, CancellationToken.None);
                Check(attempts == 2, "Confirmed rollback must allow a transient whole-transaction retry.");
            }

            sessions.Clear();
            bool unknown = false;
            try
            {
                await Executor(sessions, (attempt, session) => session.CommitAction = () => { throw new DatabaseFailure(10054); })
                    .ExecuteAsync("fixture", (c, t, token) => Task.FromResult(true), CancellationToken.None);
            }
            catch (TransactionOutcomeUnknownException) { unknown = true; }
            Check(unknown && sessions.Count == 1, "An uncertain COMMIT must never be automatically replayed.");

            sessions.Clear();
            unknown = false;
            try
            {
                await Executor(sessions, (attempt, session) => session.RollbackSucceeds = false)
                    .ExecuteAsync<bool>("fixture", (c, t, token) => { throw new DatabaseFailure(1222); }, CancellationToken.None);
            }
            catch (TransactionOutcomeUnknownException error)
            {
                unknown = error.InnerException.Data.Contains("RollbackErrorType");
            }
            Check(unknown && sessions.Count == 1, "Failed rollback must retain diagnostics and prevent replay.");

            foreach (Exception failure in new Exception[] { new InvalidDataException("validation"), new UnauthorizedAccessException("permission"), new EditConflictException("conflict"), new DatabaseFailure(2627), new DatabaseFailure(18456) })
            {
                sessions.Clear();
                bool sameError = false;
                try
                {
                    await Executor(sessions).ExecuteAsync<bool>("fixture", (c, t, token) => { throw failure; }, CancellationToken.None);
                }
                catch (Exception error) { sameError = ReferenceEquals(error, failure); }
                Check(sameError && sessions.Count == 1, "Permanent/validation errors must retain their type and never retry.");
            }

            sessions.Clear();
            using (var cancellation = new CancellationTokenSource())
            {
                bool stopped = false;
                try
                {
                    await Executor(sessions).ExecuteAsync("fixture", (c, t, token) => { cancellation.Cancel(); return Task.FromResult(true); }, cancellation.Token);
                }
                catch (OperationCanceledException) { stopped = true; }
                Check(stopped && sessions.Count == 1 && sessions[0].Commits == 0 && sessions[0].Rollbacks == 1, "Cancellation before commit must roll back without retry.");
            }
            sessions.Clear();
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                bool stopped = false;
                try
                {
                    await Executor(sessions).ExecuteAsync("fixture", (c, t, token) => Task.FromResult(true), cancellation.Token);
                }
                catch (OperationCanceledException) { stopped = true; }
                Check(stopped && sessions.Count == 0, "Already cancelled operations must not open a connection.");
            }
            sessions.Clear();
            using (var cancellation = new CancellationTokenSource())
            {
                bool committed = await Executor(sessions, (attempt, session) => session.CommitAction = cancellation.Cancel)
                    .ExecuteAsync("fixture", (c, t, token) => Task.FromResult(true), cancellation.Token);
                Check(committed && sessions.Count == 1 && sessions[0].Commits == 1, "Late cancellation must not hide an acknowledged successful commit.");
            }

            using (var outer = new TransactionScope(TransactionScopeOption.RequiresNew, TransactionScopeAsyncFlowOption.Enabled))
            {
                var ambient = Transaction.Current;
                await Executor(new List<FakeSession>()).ExecuteAsync("fixture", async (c, t, token) =>
                {
                    Check(Transaction.Current == null, "Ambient transaction was not suppressed.");
                    await Task.Yield();
                    Check(Transaction.Current == null, "Ambient suppression did not flow across await.");
                    return true;
                }, CancellationToken.None);
                Check(Transaction.Current == ambient, "Caller transaction scope was not restored.");
                outer.Complete();
            }
        }

        internal static async Task VerifyDatabaseAsync(string source)
        {
            var builder = new SqlConnectionStringBuilder(source);
            if (builder.DataSource != @"(localdb)\MSSQLLocalDB" || !builder.InitialCatalog.StartsWith("ApexStackPlanSaveChecks_", StringComparison.Ordinal))
            {
                throw new InvalidDataException("Transaction resilience checks require isolated LocalDB.");
            }

            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand("CREATE TABLE dbo.TransactionResilienceRows(Id int PRIMARY KEY,Value int NOT NULL); INSERT dbo.TransactionResilienceRows VALUES(1,0),(2,0);", connection))
                {
                    await command.ExecuteNonQueryAsync();
                }
            }

            int arrivals = 0, firstAttempts = 0, secondAttempts = 0;
            var barrier = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
            {
                Func<bool, Task<int>> operation = first => SqlUnitOfWork.Default.ExecuteAsync(source, async (connection, transaction, token) =>
                {
                    int attempt = first ? Interlocked.Increment(ref firstAttempts) : Interlocked.Increment(ref secondAttempts);
                    int id = first ? 1 : 2;
                    using (var command = new SqlCommand(first ? "SET DEADLOCK_PRIORITY LOW;" : "SET DEADLOCK_PRIORITY NORMAL;", connection, transaction))
                    {
                        await command.ExecuteNonQueryAsync(token);
                    }

                    using (var command = new SqlCommand("UPDATE dbo.TransactionResilienceRows SET Value=Value+1 WHERE Id=@id", connection, transaction))
                    {
                        command.Parameters.AddWithValue("@id", id);
                        await command.ExecuteNonQueryAsync(token);
                    }
                    if (attempt == 1)
                    {
                        if (Interlocked.Increment(ref arrivals) == 2)
                        {
                            barrier.TrySetResult(true);
                        }

                        using (token.Register(() => barrier.TrySetCanceled()))
                        {
                            await barrier.Task;
                        }
                    }
                    using (var command = new SqlCommand("UPDATE dbo.TransactionResilienceRows SET Value=Value+1 WHERE Id=@id", connection, transaction))
                    {
                        command.Parameters.AddWithValue("@id", first ? 2 : 1);
                        await command.ExecuteNonQueryAsync(token);
                    }
                    return attempt;
                }, deadline.Token);

                await Task.WhenAll(operation(true), operation(false));
            }
            Check(firstAttempts >= 2 && secondAttempts >= 1 && firstAttempts <= 3 && secondAttempts <= 3, "Actual SQL deadlock did not produce a bounded retry.");
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand("SELECT COUNT(*) FROM dbo.TransactionResilienceRows WHERE Value=2", connection))
                {
                    Check(Convert.ToInt32(await command.ExecuteScalarAsync()) == 2, "Deadlock retry duplicated or lost transaction effects.");
                }
            }

            bool rolledBack = false;
            try
            {
                await SqlUnitOfWork.Default.ExecuteAsync<bool>(source, async (connection, transaction, token) =>
                {
                    using (var command = new SqlCommand("UPDATE dbo.TransactionResilienceRows SET Value=99; THROW 51000,'Fixture failure',1;", connection, transaction))
                    {
                        await command.ExecuteNonQueryAsync(token);
                    }

                    return true;
                }, CancellationToken.None);
            }
            catch (SqlException) { rolledBack = true; }
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand("SELECT COUNT(*) FROM dbo.TransactionResilienceRows WHERE Value=2", connection))
                {
                    Check(rolledBack && Convert.ToInt32(await command.ExecuteScalarAsync()) == 2, "XACT_ABORT rollback lost the original exception or leaked writes.");
                }
            }

            using (var blocker = new SqlConnection(source))
            {
                await blocker.OpenAsync();
                using (var lockTransaction = blocker.BeginTransaction())
                {
                    using (var command = new SqlCommand("UPDATE dbo.TransactionResilienceRows SET Value=Value WHERE Id=1", blocker, lockTransaction))
                    {
                        await command.ExecuteNonQueryAsync();
                    }

                    int attempts = 0, retries = 0;
                    var executor = new SqlUnitOfWork(delay: (duration, token) =>
                    {
                        retries++;
                        lockTransaction.Rollback();
                        return Task.CompletedTask;
                    });
                    await executor.ExecuteAsync(source, async (connection, transaction, token) =>
                    {
                        attempts++;
                        using (var command = new SqlCommand("SET LOCK_TIMEOUT 50; UPDATE dbo.TransactionResilienceRows SET Value=Value+1 WHERE Id=1;", connection, transaction))
                        {
                            await command.ExecuteNonQueryAsync(token);
                        }

                        return true;
                    }, CancellationToken.None);
                    Check(attempts == 2 && retries == 1, "Actual SQL lock timeout must retry only after rollback.");
                }
            }

            using (var cancellation = new CancellationTokenSource())
            {
                bool cancelled = false;
                try
                {
                    await SqlUnitOfWork.Default.ExecuteAsync(source, async (connection, transaction, token) =>
                    {
                        using (var command = new SqlCommand("UPDATE dbo.TransactionResilienceRows SET Value=Value+10 WHERE Id=2", connection, transaction))
                        {
                            await command.ExecuteNonQueryAsync(token);
                        }

                        cancellation.CancelAfter(100);
                        using (var command = new SqlCommand("WAITFOR DELAY '00:00:05';", connection, transaction))
                        {
                            await command.ExecuteNonQueryAsync(token);
                        }

                        return true;
                    }, cancellation.Token);
                }
                catch (Exception error) when (error is OperationCanceledException || (error is SqlException && cancellation.IsCancellationRequested))
                {
                    cancelled = true;
                }
                using (var connection = new SqlConnection(source))
                {
                    await connection.OpenAsync();
                    using (var command = new SqlCommand("SELECT Value FROM dbo.TransactionResilienceRows WHERE Id=2", connection))
                    {
                        Check(cancelled && Convert.ToInt32(await command.ExecuteScalarAsync()) == 2, "SQL command cancellation did not roll back preceding changes.");
                    }
                }
            }
        }
    }
}
