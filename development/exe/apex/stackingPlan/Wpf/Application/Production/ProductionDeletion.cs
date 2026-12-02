using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal static class ProductionDeletion
    {
        [DataContract]
        private sealed class Entry
        {
            [DataMember] public string TimestampUtc;
            [DataMember] public string User;
            [DataMember] public string Outcome;
            [DataMember] public int Press, Id, Die;
            [DataMember] public string So;
        }
        internal static string LogDirectory
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ApexStackPlan.Wpf", "Logs");
            }
        }
        private static readonly object logLock = new object();
        internal static bool Log(string user, QueueProductionRow row, string outcome, string directory = null)
        {
            try
            {
                string json;
                using (var stream = new MemoryStream())
                {
                    new DataContractJsonSerializer(typeof(Entry)).WriteObject(stream, new Entry
                    {
                        TimestampUtc = DateTime.UtcNow.ToString("o"),
                        User = user,
                        Outcome = outcome,
                        Press = row.Press,
                        Id = row.Id,
                        Die = row.Die,
                        So = row.So
                    });
                    json = Encoding.UTF8.GetString(stream.ToArray());
                }
                string folder = directory ?? LogDirectory;
                if (!Path.IsPathRooted(folder))
                {
                    return false;
                }

                lock (logLock)
                {
                    Directory.CreateDirectory(folder);
                    File.AppendAllText(Path.Combine(folder, "production-actions-" + DateTime.UtcNow.ToString("yyyy-MM-dd") + "-" + Process.GetCurrentProcess().Id + ".jsonl"), json + Environment.NewLine, new UTF8Encoding(false));
                }
                return true;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is System.Security.SecurityException) { return false; }
        }

        internal static async Task<string> DeleteAsync(ProductionQueueStore store, OperatorSession user, QueueProductionRow row)
        {
            bool audit = Log(user.Name, row, "Requested");
            try
            {
                bool removed = await store.DeleteAsync(row);
                audit &= Log(user.Name, row, removed ? "Deleted" : "Already absent");
                return (removed ? "Production order deleted." : "The production row is already absent; no other order was removed.") + (audit ? "" : " Local audit could not be written.");
            }
            catch (Exception error) { Log(user.Name, row, error is EditConflictException || error is UnauthorizedAccessException || error is InvalidDataException ? "Rejected" : "Unconfirmed"); throw; }
        }
    }
}
