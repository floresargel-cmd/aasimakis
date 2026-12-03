namespace ApexStackPlan.Wpf.Presentation.ViewModels
{
    /// <summary>Bindable dashboard state; contains no controls, SQL or equipment operations.</summary>
    internal sealed class DashboardViewModel : ObservableObject
    {
        public string VersionText => "Version " + typeof(DashboardViewModel).Assembly.GetName().Version.ToString(3);

        private string _clockLabelText = "";
        public string ClockLabelText
        {
            get => _clockLabelText;
            set => SetProperty(ref _clockLabelText, value ?? string.Empty);
        }

        private string _operatorLabelText = "User · Not signed in";
        public string OperatorLabelText
        {
            get => _operatorLabelText;
            set => SetProperty(ref _operatorLabelText, value ?? string.Empty);
        }

        private string _activePressLabelText = "Active · Press 1";
        public string ActivePressLabelText
        {
            get => _activePressLabelText;
            set => SetProperty(ref _activePressLabelText, value ?? string.Empty);
        }

        private string _modeLabelText = "SAMPLE";
        public string ModeLabelText
        {
            get => _modeLabelText;
            set => SetProperty(ref _modeLabelText, value ?? string.Empty);
        }

        private string _sourceLabelText = "";
        public string SourceLabelText
        {
            get => _sourceLabelText;
            set => SetProperty(ref _sourceLabelText, value ?? string.Empty);
        }

        private string _connectionStatusText = "Open a snapshot or connect to production.";
        public string ConnectionStatusText
        {
            get => _connectionStatusText;
            set => SetProperty(ref _connectionStatusText, value ?? string.Empty);
        }

        private string _backgroundStatusText = "Background production · Sign in to process requests";
        public string BackgroundStatusText
        {
            get => _backgroundStatusText;
            set => SetProperty(ref _backgroundStatusText, value ?? string.Empty);
        }

        private string _viewHintText = "Scroll to zoom · Middle-drag to pan · Click a profile for details";
        public string ViewHintText
        {
            get => _viewHintText;
            set => SetProperty(ref _viewHintText, value ?? string.Empty);
        }

        private string _detailsText = "";
        public string DetailsText
        {
            get => _detailsText;
            set => SetProperty(ref _detailsText, value ?? string.Empty);
        }

        private string _basketTitleText = "";
        public string BasketTitleText
        {
            get => _basketTitleText;
            set => SetProperty(ref _basketTitleText, value ?? string.Empty);
        }

        private string _basketSummaryText = "";
        public string BasketSummaryText
        {
            get => _basketSummaryText;
            set => SetProperty(ref _basketSummaryText, value ?? string.Empty);
        }

        private string _basketWeightWarningTextText = "";
        public string BasketWeightWarningTextText
        {
            get => _basketWeightWarningTextText;
            set => SetProperty(ref _basketWeightWarningTextText, value ?? string.Empty);
        }

        private string _basketSubtitleText = "";
        public string BasketSubtitleText
        {
            get => _basketSubtitleText;
            set => SetProperty(ref _basketSubtitleText, value ?? string.Empty);
        }

        private string _queueCountText = "";
        public string QueueCountText
        {
            get => _queueCountText;
            set => SetProperty(ref _queueCountText, value ?? string.Empty);
        }

        private string _queueSubtitleText = "";
        public string QueueSubtitleText
        {
            get => _queueSubtitleText;
            set => SetProperty(ref _queueSubtitleText, value ?? string.Empty);
        }

        private string _alertBannerTextText = "";
        public string AlertBannerTextText
        {
            get => _alertBannerTextText;
            set => SetProperty(ref _alertBannerTextText, value ?? string.Empty);
        }

    }
}
