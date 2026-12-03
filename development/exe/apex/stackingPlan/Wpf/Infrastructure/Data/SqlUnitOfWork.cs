using System;
using System.Data;
using System.Data.SqlClient;
using System.Threading;
using System.Threading.Tasks;
using System.Transactions;

namespace ApexStackPlan.Wpf.Infrastructure.Data
{
    internal enum TransactionPhase
    {
        Opening,
        Executing,
        Committing,
        Committed
    }

    internal sealed class TransactionOutcomeUnknownException : Exception
    {
        internal TransactionOutcomeUnknownException(Exception innerException)
            : base("The database transaction outcome could not be confirmed. Reload saved data before retrying.", innerException)
        {
        }
    }

    internal interface ISqlTransactionSession : IDisposable
    {
        SqlConnection Connection
        {
            get;
        }
        SqlTransaction Transaction
        {
            get;
        }
        Task OpenAsync(CancellationToken cancellationToken);
        void Commit();
        bool TryRollback(out Exception rollbackError);
    }

    /// <summary>Owns one local SQL transaction; ambient scopes cannot enlist its connection.</summary>
    internal sealed class SqlTransactionSession : ISqlTransactionSession
    {
        private readonly SqlConnection _connection;
        private SqlTransaction _transaction;

        internal SqlTransactionSession(string connectionString)
        {
            var builder = new SqlConnectionStringBuilder(connectionString)
            {
                Enlist = false,
                ApplicationIntent = ApplicationIntent.ReadWrite
            };
            _connection = new SqlConnection(builder.ConnectionString);
        }

        public SqlConnection Connection => _connection;
        public SqlTransaction Transaction => _transaction;

        public async Task OpenAsync(CancellationToken cancellationToken)
        {
            await _connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            _transaction = _connection.BeginTransaction(System.Data.IsolationLevel.Serializable);
            using (var command = new SqlCommand("SET XACT_ABORT ON; SET LOCK_TIMEOUT 10000;", _connection, _transaction))
            {
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        public void Commit()
        {
            _transaction.Commit();
        }

        public bool TryRollback(out Exception rollbackError)
        {
            rollbackError = null;
            if (_transaction == null)
            {
                return true;
            }

            try
            {
                _transaction.Rollback();
                return true;
            }
            catch (Exception error) when (error is SqlException || error is InvalidOperationException)
            {
                if (_connection.State == ConnectionState.Open)
                {
                    try
                    {
                        using (var command = new SqlCommand("SELECT XACT_STATE()", _connection) { CommandTimeout = 3 })
                        {
                            if (Convert.ToInt32(command.ExecuteScalar()) == 0)
                            {
                                return true;
                            }
                        }
                    }
                    catch (Exception stateError) when (stateError is SqlException || stateError is InvalidOperationException)
                    {
                        error.Data["TransactionStateErrorType"] = stateError.GetType().Name;
                    }
                }
                rollbackError = error;
                return false;
            }
        }

        public void Dispose()
        {
            _transaction?.Dispose();
            _connection.Dispose();
        }
    }

    /// <summary>Retries complete units of work only when their preceding attempt cannot have committed.</summary>
    internal sealed class SqlRetryPolicy
    {
        internal const int MaximumAttempts = 3;
        private static readonly Random _random = new Random();

        internal static bool IsTransientNumber(int number)
        {
            switch (number)
            {
                case 1205: // Server rolled back the deadlock victim.
                case 1222: // Lock timeout; requires a confirmed rollback.
                case 3960: // Snapshot update conflict.
                case -2:   // Command timeout; requires a confirmed rollback.
                case 64:
                case 233:
                case 10053:
                case 10054:
                case 10060:
                case 40197:
                case 40501:
                case 40613:
                case 10928:
                case 10929:
                    return true;
                default:
                    return false;
            }
        }

        internal static bool CanRetry(int number, TransactionPhase phase, bool rollbackConfirmed)
        {
            if (number == 1205)
            {
                return true;
            }

            return phase != TransactionPhase.Committing && rollbackConfirmed && IsTransientNumber(number);
        }

        internal static TimeSpan DelayForAttempt(int failedAttempt)
        {
            int jitter;
            lock (_random)
            {
                jitter = _random.Next(0, 101);
            }

            return TimeSpan.FromMilliseconds(200 * (1 << (failedAttempt - 1)) + jitter);
        }
    }

    internal interface ISqlUnitOfWork
    {
        Task<T> ExecuteAsync<T>(string connectionString, Func<SqlConnection, SqlTransaction, CancellationToken, Task<T>> operation, CancellationToken cancellationToken);
    }

    /// <summary>Defines the transaction boundary shared by every SQL write repository.</summary>
    internal sealed class SqlUnitOfWork : ISqlUnitOfWork
    {
        private readonly Func<string, ISqlTransactionSession> _createSession;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;
        private readonly Func<Exception, int?> _sqlErrorNumber;
        internal static readonly ISqlUnitOfWork Default = new SqlUnitOfWork();

        internal SqlUnitOfWork(
            Func<string, ISqlTransactionSession> createSession = null,
            Func<TimeSpan, CancellationToken, Task> delay = null,
            Func<Exception, int?> sqlErrorNumber = null)
        {
            _createSession = createSession ?? (source => new SqlTransactionSession(source));
            _delay = delay ?? Task.Delay;
            _sqlErrorNumber = sqlErrorNumber ?? (error => (error as SqlException)?.Number);
        }

        public async Task<T> ExecuteAsync<T>(string connectionString, Func<SqlConnection, SqlTransaction, CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
        {
            if (operation == null)
            {
                throw new ArgumentNullException(nameof(operation));
            }

            // Each repository owns its transaction. Compose multi-step writes inside
            // this callback, never by nesting independently committing repositories.
            using (var scope = new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled))
            {
                for (int attempt = 1; ; attempt++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    bool retry;
                    using (var session = _createSession(connectionString))
                    {
                        var phase = TransactionPhase.Opening;
                        try
                        {
                            await session.OpenAsync(cancellationToken).ConfigureAwait(false);
                            phase = TransactionPhase.Executing;
                            T result = await operation(session.Connection, session.Transaction, cancellationToken).ConfigureAwait(false);
                            cancellationToken.ThrowIfCancellationRequested();
                            phase = TransactionPhase.Committing;
                            // Do not cancel or retry an in-flight COMMIT with an unknown outcome.
                            session.Commit();
                            phase = TransactionPhase.Committed;
                            scope.Complete();
                            ApplicationLog.Info("Database transaction committed.");
                            return result;
                        }
                        catch (Exception error)
                        {
                            Exception rollbackError;
                            bool rolledBack = session.TryRollback(out rollbackError) || phase == TransactionPhase.Opening;
                            int? number = _sqlErrorNumber(error);
                            bool deadlock = number == 1205;
                            if (rollbackError != null)
                            {
                                error.Data["RollbackErrorType"] = rollbackError.GetType().Name;
                            }

                            if (!deadlock && (phase == TransactionPhase.Committing || !rolledBack))
                            {
                                ApplicationLog.Error("Database transaction outcome unknown; automatic retry blocked.", error);
                                throw new TransactionOutcomeUnknownException(error);
                            }

                            retry = !(error is OperationCanceledException) && !cancellationToken.IsCancellationRequested
                                && number.HasValue && attempt < SqlRetryPolicy.MaximumAttempts
                                && SqlRetryPolicy.CanRetry(number.Value, phase, rolledBack);
                            if (!retry)
                            {
                                if (!(error is OperationCanceledException))
                                {
                                    if (error is UnauthorizedAccessException || error is System.IO.InvalidDataException || error is EditConflictException)
                                        ApplicationLog.Warning("Database operation rejected; transaction rolled back.", error);
                                    else
                                        ApplicationLog.Error("Database operation failed; attempt " + attempt + "; transaction rolled back.", error);
                                }
                                throw;
                            }
                            ApplicationLog.Warning("Transient database error; attempt " + attempt + "; transaction rolled back; retrying.", error);
                        }
                    }

                    await _delay(SqlRetryPolicy.DelayForAttempt(attempt), cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }
}
