using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    public partial class ProductionDetailsPanel : UserControl
    {
        public ProductionDetailsPanel() {
            InitializeComponent();
            GotKeyboardFocus += (sender, args) => Host?.DetailsFocusChanged();
            LostKeyboardFocus += (sender, args) => Dispatcher.BeginInvoke(new Action(() => Host?.DetailsFocusChanged()));
        }
        internal static bool FieldHasFocus()
        {
            var field = Keyboard.FocusedElement as DependencyObject;
            var text = field as TextBox;
            if (!(field is CheckBox) && (text == null || text.IsReadOnly)) return false;
            while (field != null) {
                if (field is ProductionDetailsPanel) return true;
                field = field is Visual ? VisualTreeHelper.GetParent(field) : LogicalTreeHelper.GetParent(field);
            }
            return false;
        }
        private ProductionDetailsDraft Draft { get { return DataContext as ProductionDetailsDraft; } }
        private MainWindow Host { get { return Window.GetWindow(this) as MainWindow; } }
        private void CalculateSpacers(object sender, RoutedEventArgs e) { Draft?.CalculateSpacers(); }
        private async void ApplyProfile(object sender, RoutedEventArgs e) { if (Draft != null && Host != null) await Host.ApplyDetailsProfileAsync(Draft); }
        private async void SaveProduction(object sender, RoutedEventArgs e) { if (Draft != null && Host != null) await Host.SaveDetailsProductionAsync(Draft); }
        private void Discard(object sender, RoutedEventArgs e) { if (Draft != null && Host != null) Host.DiscardDetailsTyping(Draft); }
        private void LengthChanged(object sender, RoutedEventArgs e)
        { int length; if (Draft?.CanEditVirtual == true && int.TryParse(Draft.LengthText, out length) && length != Draft.OriginalProduction.Length) Draft.DoubleLength = length < 3352.8; }
    }
}
