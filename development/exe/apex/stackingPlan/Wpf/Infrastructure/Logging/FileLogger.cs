using System;
using System.Data.SqlClient;
using System.IO;
using System.Globalization;
using System.Security;
using System.Text;

namespace ApexStackPlan.Wpf
{
    /// <summary>Daily, serialized file writes. Logging failures never stop production work.</summary>
    internal sealed class FileLogger
    {
        private readonly object gate = new object();
        private readonly Func<DateTime> now;
        private readonly string fallbackDirectory;
        private string directory;

        internal static string DefaultDirectory => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
        internal static string FallbackDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ApexStackPlan.Wpf", "Logs");

        internal static string ResolveDirectory(string configured)
        {
            string path = string.IsNullOrWhiteSpace(configured) ? DefaultDirectory : Environment.ExpandEnvironmentVariables(configured.Trim());
            // Relative configuration paths are relative to the executable, never the working directory.
            return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, path));
        }

        internal FileLogger(string directory, Func<DateTime> now = null, string fallbackDirectory = null)
        {
            this.directory = ResolveDirectory(directory);
            this.now = now ?? (() => DateTime.Now);
            this.fallbackDirectory = ResolveDirectory(fallbackDirectory ?? FallbackDirectory);
        }

        internal bool Write(string level, string message)
        {
            lock (gate)
            {
                DateTime time = now();
                if (TryAppend(directory, time, level, message))
                {
                    return true;
                }
                if (string.Equals(directory, fallbackDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                if (!TryAppend(fallbackDirectory, time, "WARN", "Logging directory unavailable; using the LocalAppData log directory."))
                {
                    return false;
                }
                directory = fallbackDirectory;
                return TryAppend(directory, time, level, message);
            }
        }

        private static bool TryAppend(string folder, DateTime time, string level, string message)
        {
            try
            {
                Directory.CreateDirectory(folder);
                string line = time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " [" + level + "] "
                    + (message ?? "").Replace("\r", " ").Replace("\n", " | ") + Environment.NewLine;
                File.AppendAllText(Path.Combine(folder, time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log"), line, new UTF8Encoding(false));
                return true;
            }
            catch (Exception error) when (IsFileFailure(error)) { return false; }
        }

        internal static bool IsFileFailure(Exception error)
        {
            return error is IOException || error is UnauthorizedAccessException || error is SecurityException
                || error is ArgumentException || error is NotSupportedException;
        }
    }

    /// <summary>Runtime logging is independent of alert emails and deletion audit records.</summary>
    internal static class ApplicationLog
    {
        private static FileLogger current = new FileLogger(null);

        internal static void Configure(string filename)
        {
            try
            {
                string configured = null;
                if (filename != null)
                {
                    ProductionConnectionSettings.ReadValues(filename).TryGetValue("Logging/LogDirectory", out configured);
                }
                System.Threading.Volatile.Write(ref current, new FileLogger(configured));
            }
            catch (Exception error) when (FileLogger.IsFileFailure(error) || error is System.Configuration.ConfigurationErrorsException)
            {
                System.Threading.Volatile.Write(ref current, new FileLogger(FileLogger.FallbackDirectory));
                Warning("Logging configuration could not be read; using the LocalAppData log directory.", error);
            }
        }

        internal static void Info(string message) => Write("INFO", message);
        internal static void Warning(string message, Exception error = null) => Write("WARN", message + Describe(error));
        internal static void Error(string message, Exception error = null) => Write("ERROR", message + Describe(error));
        internal static void Write(string level, string message) => System.Threading.Volatile.Read(ref current).Write(level, message);

        // Provider messages, exception.Data and connection strings may contain credentials.
        // Record exception types, SQL numbers and call sites without those values.
        internal static string Describe(Exception error)
        {
            var result = new StringBuilder();
            for (int depth = 0; error != null && depth < 8; depth++, error = error.InnerException)
            {
                result.Append(" | ").Append(error.GetType().Name);
                var sql = error as SqlException;
                if (sql != null) { result.Append(" SQL error ").Append(sql.Number); }
                if (!string.IsNullOrEmpty(error.StackTrace)) { result.Append(" | ").Append(error.StackTrace); }
            }
            return result.ToString();
        }
    }
}
