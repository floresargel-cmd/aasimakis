using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace ApexStackPlan.Wpf
{
    public partial class PlanningSettingsWindow : Window, IOperatorDatabaseAlerts
    {
        public event Action<Exception> DatabaseFailed;
        public event Action DatabaseRecovered;
        private readonly PlanningSettingsStore store;
        private readonly bool writable;
        private readonly int fallbackLimit;
        private readonly double fallbackArc;
        private PlanningSettingsSnapshot original;
        private bool busy;
        internal bool Changed
        {
            get; private set;
        }
        internal PlanningSettingsWindow(PlanningSettingsStore store, bool writable, int fallbackLimit, double fallbackArc)
        {
            InitializeComponent();
            OperatorHelpWindow.AttachTo(this);
            this.store = store;
            this.writable = writable;
            this.fallbackLimit = fallbackLimit;
            this.fallbackArc = fallbackArc;
            Loaded += async (sender, args) => await LoadAsync();
            Closing += (sender, args) => { if (busy) { args.Cancel = true; Status.Text = "Finishing the settings request…"; } };
        }
        internal async Task LoadAsync()
        {
            if (busy)
            {
                return;
            }

            busy = true;
            SaveButton.IsEnabled = false;
            ReloadButton.IsEnabled = false;
            try
            {
                original = await store.LoadAsync(CancellationToken.None);
                DatabaseRecovered?.Invoke();
                var values = original.Values(fallbackLimit, fallbackArc);
                Support.Text = values.MinimumSupport.ToString(CultureInfo.CurrentCulture);
                Arc.Text = values.ArcAngle.ToString("0.##", CultureInfo.CurrentCulture);
                Limit.Text = values.ProfileLimit.ToString(CultureInfo.CurrentCulture);
                Status.Text = writable ? "Review shared settings and your profile limit, then save." : "Read-only · Sign in from the main dashboard to edit settings. Profile limit shows the App.config default.";
                Status.Foreground = System.Windows.Media.Brushes.SlateGray;
                if (!original.Support.Exists || !original.Arc.Exists || PlanningSettingsStore.Effective(original, fallbackLimit, fallbackArc).Notice != null)
                {
                    Status.Text += " Missing or invalid shared entries use displayed defaults; review them before saving.";
                }

                if (writable && !original.HasLimitColumn)
                {
                    Status.Text += " The account profile-limit column is unavailable; only shared settings can be saved.";
                }

                Support.IsReadOnly = Arc.IsReadOnly = !writable;
                Limit.IsReadOnly = !writable || !original.HasLimitColumn;
                SaveButton.IsEnabled = writable;
            }
            catch (Exception error) { DatabaseFailed?.Invoke(error); original = null; Status.Foreground = System.Windows.Media.Brushes.DarkRed; Status.Text = SafeError(error); }
            finally { busy = false; ReloadButton.IsEnabled = true; }
        }
        private static string SafeError(Exception error)
        {
            return error is InvalidDataException || error is EditConflictException || error is UnauthorizedAccessException ? error.Message : "The settings request could not be confirmed. Your entries are retained; reload or retry.";
        }
        private async void Save(object sender, RoutedEventArgs args)
        {
            if (busy || !writable || original == null)
            {
                return;
            }

            Status.Foreground = System.Windows.Media.Brushes.DarkRed;
            int support, limit;
            double arc;
            if (!int.TryParse(Support.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out support) || !int.TryParse(Limit.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out limit)
                || !double.TryParse(Arc.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out arc))
            {
                Status.Text = "Enter whole numbers for stable width and profile limit, and a valid arc angle.";
                return;
            }
            var values = new PlanningSettingsValues { MinimumSupport = support, ArcAngle = arc, ProfileLimit = limit };
            try
            {
                values.Validate();
            }
            catch (InvalidDataException error) { Status.Text = error.Message; return; }
            busy = true;
            IsEnabled = false;
            try
            {
                await store.SaveAsync(original, values, CancellationToken.None);
                DatabaseRecovered?.Invoke();
                Changed = true;
                busy = false;
                DialogResult = true;
            }
            catch (Exception error) { DatabaseFailed?.Invoke(error); Changed = true; Status.Text = SafeError(error); }
            finally { busy = false; IsEnabled = true; }
        }
        private async void Reload(object sender, RoutedEventArgs args)
        {
            await LoadAsync();
        }
    }
}
