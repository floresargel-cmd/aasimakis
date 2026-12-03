using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data.SqlClient;
using System.IO;
using System.Text;

namespace ApexStackPlan.Wpf
{
    public sealed class ProductionConnectionSettings
    {
        public string ConnectionString
        {
            get; private set;
        }
        internal StackerPlcSettings Plc
        {
            get; private set;
        }
        public string TemperConnectionString
        {
            get; private set;
        }
        public string EnvironmentLabel
        {
            get; private set;
        }
        public int Press
        {
            get; private set;
        }
        internal bool AutoLoginEnabled
        {
            get; private set;
        }
        internal string StartupLoginName
        {
            get; private set;
        }
        public int RefreshSeconds
        {
            get; private set;
        }
        internal int HeaderRefreshSeconds
        {
            get; private set;
        }
        public int DbCheckSeconds
        {
            get; private set;
        }
        private string ovenPress1Positions, ovenPress2Positions;
        internal int[] OvenPositionsForPress(int press)
        {
            if (press != 1 && press != 2)
            {
                throw new InvalidDataException("Select Press 1 or Press 2.");
            }

            string configured = press == 1 ? ovenPress1Positions : ovenPress2Positions;
            var positions = new List<int>();
            foreach (string part in configured.Split(','))
            {
                int position;
                if (!int.TryParse(part.Trim(), out position) || position <= 0)
                {
                    throw new InvalidDataException("Oven position mappings must contain six distinct positive numbers.");
                }

                positions.Add(position);
            }
            if (positions.Count != 6 || new HashSet<int>(positions).Count != 6)
            {
                throw new InvalidDataException("Oven position mappings must contain six distinct positive numbers.");
            }

            return positions.ToArray();
        }
        public int BasketLimit
        {
            get; private set;
        }
        public string DrawingDirectory
        {
            get; private set;
        }
        public double SpacerThickness
        {
            get; private set;
        }
        public double FirstLayerHeight
        {
            get; private set;
        }
        private LayoutRules layoutRules;
        private int plannedBasketLimit;
        public double ArcAngleForLine
        {
            get; private set;
        }
        public LayoutRules LayoutForPress(int press)
        {
            return new LayoutRules
            {
                LayerWidth = press == 1 ? press1Width : press2Width,
                FirstLayerHeight = FirstLayerHeight,
                SpacerThickness = SpacerThickness,
                SpacerWidth = layoutRules.SpacerWidth,
                MaxHeight = layoutRules.MaxHeight,
                MaxCombs = layoutRules.MaxCombs,
                CombHeights = (double[])layoutRules.CombHeights.Clone(),
                MaxBasketWeight = press == 1 ? press1MaxWeight : press2MaxWeight,
                SpacerWeight = layoutRules.SpacerWeight,
                MaxBaskets = plannedBasketLimit
            };
        }
        private double press1Width, press2Width;
        private double press1MaxWeight, press2MaxWeight;
        public int QueueLimit
        {
            get; private set;
        }
        private int operatorId;
        internal int OperatorId
        {
            get
            {
                return System.Threading.Volatile.Read(ref operatorId);
            }
        }
        internal void BindOperator(int id)
        {
            System.Threading.Interlocked.Exchange(ref operatorId, id);
        }

        public static string FindSettingsFile()
        {
            string filename = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile;
            return File.Exists(filename) ? filename : null;
        }

        internal static Dictionary<string, string> ReadValues(string filename)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!filename.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
            {
                if (!File.Exists(filename))
                {
                    throw new FileNotFoundException("The application configuration file was not found.", filename);
                }
                var map = new ExeConfigurationFileMap { ExeConfigFilename = Path.GetFullPath(filename) };
                var configuration = ConfigurationManager.OpenMappedExeConfiguration(map, ConfigurationUserLevel.None);
                foreach (KeyValueConfigurationElement setting in configuration.AppSettings.Settings)
                {
                    string key = setting.Key;
                    // Root INI keys (email) have no section; keep the shared reader's key shape.
                    values[key.Contains("/") ? key : "/" + key] = setting.Value;
                }
                return values;
            }

            // Explicit legacy imports and verification inputs only; startup uses the exe.config.
            string section = "";
            foreach (string line in File.ReadAllLines(filename, Encoding.UTF8))
            {
                string text = line.Trim();
                if (text.Length == 0 || text.StartsWith(";") || text.StartsWith("#"))
                {
                    continue;
                }

                if (text.StartsWith("[") && text.EndsWith("]"))
                {
                    section = text.Substring(1, text.Length - 2);
                    continue;
                }
                int equals = text.IndexOf('=');
                if (equals <= 0)
                {
                    continue;
                }

                values[section + "/" + text.Substring(0, equals).Trim()] = DecodeValue(text.Substring(equals + 1).Trim());
            }
            return values;
        }

        public static ProductionConnectionSettings Load(string filename)
        {
            var values = ReadValues(filename);
            Func<string, string, string> get = (key, fallback) => values.ContainsKey(key) ? values[key] : fallback;
            bool local = IsTrue(get("Environment/UseLocalDb", "false"));
            string profile = local ? "Database.Main.Local/" : "Database.Main.Remote/";
            string server = get(profile + "Server", "");
            string database = get(profile + "Database", "");
            if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(database))
            {
                throw new InvalidDataException("The selected settings file needs a main database server and database name.");
            }

            var builder = new SqlConnectionStringBuilder
            {
                DataSource = server,
                InitialCatalog = database,
                ConnectTimeout = 8,
                ApplicationName = "ApexStackPlan.Wpf.ReadOnly",
                ApplicationIntent = ApplicationIntent.ReadOnly,
                PersistSecurityInfo = false,
                Enlist = false
            };
            string user = get(profile + "User", "");
            builder.IntegratedSecurity = IsTrue(get(profile + "IntegratedSecurity", string.IsNullOrEmpty(user) ? "true" : "false"));
            if (!builder.IntegratedSecurity)
            {
                builder.UserID = user;
                builder.Password = get(profile + "Password", "");
            }
            builder.Encrypt = IsTrue(get(profile + "Encrypt", "false"));
            builder.TrustServerCertificate = IsTrue(get(profile + "TrustServerCertificate", "false"));
            string temperProfile = local ? "Database.BasketCrane.Local/" : "Database.BasketCrane.Remote/";
            var temperBuilder = new SqlConnectionStringBuilder(builder.ConnectionString)
            {
                DataSource = get(temperProfile + "Server", server),
                InitialCatalog = get(temperProfile + "Database", "basketCraneData")
            };
            string temperUser = get(temperProfile + "User", "");
            temperBuilder.IntegratedSecurity = IsTrue(get(temperProfile + "IntegratedSecurity", string.IsNullOrEmpty(temperUser) ? "true" : "false"));
            if (!temperBuilder.IntegratedSecurity)
            {
                temperBuilder.UserID = temperUser;
                temperBuilder.Password = get(temperProfile + "Password", "");
            }
            temperBuilder.Encrypt = IsTrue(get(temperProfile + "Encrypt", builder.Encrypt ? "true" : "false"));
            temperBuilder.TrustServerCertificate = IsTrue(get(temperProfile + "TrustServerCertificate", builder.TrustServerCertificate ? "true" : "false"));
            var result = new ProductionConnectionSettings
            {
                ConnectionString = builder.ConnectionString,
                Plc = new StackerPlcSettings
                {
                    Enabled = IsTrue(get("Wpf.Plc/Enabled", "false")),
                    Host = get("Wpf.Plc/Host", local ? "192.168.0.111" : "192.168.105.235"),
                    Press = Number(get("Wpf.Plc/Press", get("Runtime/GlobalPressNumber", "1")), 1, 1, 2),
                    Port = Number(get("Wpf.Plc/Port", "44818"), 44818, 1, 65535),
                    Route = StackerPlcSettings.ParseRoute(get("Wpf.Plc/Route", ""))
                },
                TemperConnectionString = temperBuilder.ConnectionString,
                EnvironmentLabel = (local ? "Local" : "Production") + " · " + server + " / " + database,
                Press = Number(get("Runtime/GlobalPressNumber", "1"), 1, 1, 2),
                AutoLoginEnabled = IsTrue(get("Runtime/AutoLogin", "true")),
                StartupLoginName = string.IsNullOrWhiteSpace(get("Runtime/LoginName", "admin")) ? "admin" : get("Runtime/LoginName", "admin").Trim(),
                RefreshSeconds = TimerSeconds(get("StackPlan/DbCheckSeconds", "1"), 1),
                HeaderRefreshSeconds = TimerSeconds(get("StackPlan/MainTimerSeconds", "60"), 60),
                DbCheckSeconds = TimerSeconds(get("StackPlan/DbCheckSeconds", "1"), 1),
                ovenPress1Positions = get("OvenPlanning/Press1Positions", "100,110,120,130,140,150"),
                ovenPress2Positions = get("OvenPlanning/Press2Positions", "100,110,120,130,140,150"),
                BasketLimit = Number(get("StackPlan/MaxBasketCount", "20"), 20, 1, 100),
                plannedBasketLimit = Number(get("StackPlan/MaxBasketCount", "8"), 8, 1, 1000),
                DrawingDirectory = Environment.ExpandEnvironmentVariables(get("Drawings/RootDirectory", @"I:\ProductionPlanDxfs")),
                SpacerThickness = PositiveNumber(get("StackPlan/SpacerThickness", "19.2"), 19.2),
                FirstLayerHeight = PositiveNumber(get("StackPlan/FirstLayerHeight", "117.48"), 117.48),
                ArcAngleForLine = PositiveNumber(get("Runtime/ArcAngleForLine", "20"), 20),
                press1Width = PositiveNumber(get("StackPlan/MaxLayerWidthP1", "1175"), 1175),
                press2Width = PositiveNumber(get("StackPlan/MaxLayerWidthP2", "1175"), 1175),
                press1MaxWeight = PositiveNumber(get("StackPlan/MaxWeightOfBasketCrane1", get("StackPlan/MAX_WEIGHT_OF_BASKET_CRANE1", "1750")), 1750),
                press2MaxWeight = PositiveNumber(get("StackPlan/MaxWeightOfBasketCrane2", get("StackPlan/MAX_WEIGHT_OF_BASKET_CRANE2", "1750")), 1750),
                QueueLimit = Number(get("Runtime/MaxNoOfProfilesToLoad", "20"), 20, 0, int.MaxValue),
                layoutRules = new LayoutRules
                {
                    SpacerWidth = PositiveNumber(get("StackPlan/SpacerWidth", "1350"), 1350),
                    SpacerWeight = PositiveNumber(get("StackPlan/SpacerWeight", "2.6"), 2.6),
                    MaxHeight = PositiveNumber(get("StackPlan/MaxHeightOfLayersInBasket", "750"), 750),
                    MaxCombs = Number(get("StackPlan/MaxCombs", "13"), 13, 1, 13)
                }
            };
            for (int i = 0; i < 12; i++)
            {
                result.layoutRules.CombHeights[i] = PositiveNumber(get("StackPlan/CombLayerHeight" + (i + 1).ToString("00"), (117.5 + i * 50).ToString(System.Globalization.CultureInfo.InvariantCulture)), 117.5 + i * 50);
            }

            return result;
        }

        internal static int TimerSeconds(string text, int fallback)
        {
            int seconds;
            return int.TryParse(text, out seconds) && seconds > 0 && seconds <= int.MaxValue / 1000 ? seconds : fallback;
        }
        private static bool IsTrue(string value)
        {
            return value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1";
        }
        private static double PositiveNumber(string text, double fallback)
        {
            double value;
            return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value) && value > 0 && value < 100000 ? value : fallback;
        }
        private static int Number(string text, int fallback, int min, int max)
        {
            int value;
            return int.TryParse(text, out value) ? Math.Max(min, Math.Min(max, value)) : fallback;
        }
        private static string DecodeValue(string text)
        {
            if (text.Length >= 2 && text[0] == '"' && text[text.Length - 1] == '"')
            {
                text = text.Substring(1, text.Length - 2);
            }

            var value = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\\' && i + 1 < text.Length)
                {
                    char next = text[i + 1];
                    if (next == '\\' || next == '"')
                    {
                        value.Append(next);
                        i++;
                        continue;
                    }
                    if (next == 'n' || next == 'r' || next == 't')
                    {
                        value.Append(next == 'n' ? '\n' : next == 'r' ? '\r' : '\t');
                        i++;
                        continue;
                    }
                }
                value.Append(text[i]);
            }
            return value.ToString();
        }
    }
}
