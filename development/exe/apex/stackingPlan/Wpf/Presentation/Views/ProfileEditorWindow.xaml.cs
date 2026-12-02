using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ApexStackPlan.Wpf
{
    public partial class ProfileEditorWindow : Window
    {
        private readonly ProductionOrder order;
        private readonly double originalAngle;
        private readonly string initialAngleText;
        private bool initializing = true;
        internal ProfilePreviewSettings Profile
        {
            get; private set;
        }
        internal OrderPreviewSettings Flags
        {
            get; private set;
        }
        internal ProfileEditorWindow(ProductionOrder order, ProfilePreviewSettings profile)
        {
            this.order = order;
            InitializeComponent();
            OperatorHelpWindow.AttachTo(this);
            OrderTitle.Text = "SO " + order.So + " · Die " + order.Die + " · " + order.LengthMm.ToString("N0") + " mm";
            RotationInput.Text = profile.Angle.ToString(CultureInfo.CurrentCulture);
            originalAngle = profile.Angle;
            initialAngleText = RotationInput.Text;
            SpacingInput.Text = profile.Spacing.ToString(CultureInfo.CurrentCulture);
            MultiplicityInput.Text = profile.Multiplicity.ToString(CultureInfo.CurrentCulture);
            InCombInput.IsChecked = profile.InComb;
            var boxes = SpacerInputs.Children.Cast<CheckBox>().ToArray();
            for (int i = 0; i < 8; i++)
            {
                boxes[i].IsChecked = profile.Spacers[i];
            }

            AutomaticInput.IsChecked = profile.AutomaticSpacers;
            ChangeSpacerMode(null, null);
            NextLayerInput.IsChecked = order.OnNextLayer;
            NextBasketInput.IsChecked = order.OnNextBasket;
            initializing = false;
        }
        private void ChangeSpacerMode(object sender, RoutedEventArgs e)
        {
            if (SpacerInputs == null || order == null)
            {
                return;
            }

            bool automatic = AutomaticInput.IsChecked == true;
            SpacerInputs.IsEnabled = !automatic;
            if (automatic)
            {
                var slots = LegacySpacerSelection.Calculate(order.LengthMm, order.DoubleLength);
                for (int i = 0; i < 8; i++)
                {
                    ((CheckBox)SpacerInputs.Children[i]).IsChecked = slots[i];
                }
            }
            SpacerHint.Text = automatic ? "Showing the calculated positions for this order. Other lengths are calculated separately."
                : "Choose positions 1–8. All positions can be cleared for a manual preview.";
        }
        internal bool TryReadSettings()
        {
            double angle, spacing;
            int multiplicity;
            if (!double.TryParse(RotationInput.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out angle)
                || !double.TryParse(SpacingInput.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out spacing)
                || !int.TryParse(MultiplicityInput.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out multiplicity))
            {
                ValidationMessage.Text = "Enter a numeric rotation and whole numbers for spacing and multiplicity.";
                return false;
            }
            var profile = new ProfilePreviewSettings
            {
                Angle = RotationInput.Text == initialAngleText ? originalAngle : Math.Round(angle, 2, MidpointRounding.AwayFromZero),
                Spacing = spacing,
                Multiplicity = multiplicity,
                InComb = InCombInput.IsChecked == true,
                AutomaticSpacers = AutomaticInput.IsChecked == true,
                Spacers = SpacerInputs.Children.Cast<CheckBox>().Select(box => box.IsChecked == true).ToArray()
            };
            try
            {
                profile.Validate();
            }
            catch (InvalidDataException error) { ValidationMessage.Text = error.Message; return false; }
            Profile = profile;
            Flags = new OrderPreviewSettings { NextLayer = NextLayerInput.IsChecked == true, NextBasket = NextBasketInput.IsChecked == true };
            ValidationMessage.Text = "";
            return true;
        }
        private void ApplyPreview(object sender, RoutedEventArgs e)
        {
            if (TryReadSettings())
            {
                DialogResult = true;
            }
        }
        private void CalculateSpacers(object sender, RoutedEventArgs e)
        {
            if (order.LengthMm <= 0)
            {
                ValidationMessage.Text = "A positive profile length is required to calculate spacers.";
                return;
            }
            var slots = LegacySpacerSelection.Calculate(order.LengthMm, order.DoubleLength);
            AutomaticInput.IsChecked = false;
            for (int i = 0; i < 8; i++)
            {
                ((CheckBox)SpacerInputs.Children[i]).IsChecked = slots[i];
            }

            ValidationMessage.Text = "";
        }
        private void StartNextBasket(object sender, RoutedEventArgs e)
        {
            if (!initializing && NextLayerInput != null)
            {
                NextLayerInput.IsChecked = true;
            }
        }
    }
}
