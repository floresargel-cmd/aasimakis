using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal static class TemperCatalog
    {
        internal static async Task<List<string>> LoadAsync(string source)
        {
            var values = new List<string>();
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand("SELECT RTRIM(temper) FROM dbo.temperTypes ORDER BY temper", connection) { CommandTimeout = 8 })
                using (var reader = await command.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        string value = Convert.ToString(reader.GetValue(0)).Trim();
                        if (value.Length > 0 && !values.Contains(value))
                        {
                            values.Add(value);
                        }
                    }
                }
            }
            return values;
        }
        internal static async Task ValidateAsync(string source, string value)
        {
            if (!(await LoadAsync(source)).Any(item => string.Equals(item, value, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidDataException("Select a temper from the configured temper list.");
            }
        }
    }
}
