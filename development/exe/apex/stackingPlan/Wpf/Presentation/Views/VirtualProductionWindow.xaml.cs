using System.IO;
using System.Windows;

namespace ApexStackPlan.Wpf
{
    public partial class VirtualProductionWindow : Window
    {
        internal int Die
        {
            get; private set;
        }
        internal VirtualProductionWindow(int press)
        {
            InitializeComponent();
            OperatorHelpWindow.AttachTo(this);
            Heading.Text = "New virtual production · Press " + press;
            Loaded += (sender, args) => { DieInput.Focus(); DieInput.SelectAll(); };
        }
        internal static int ParseDie(string text)
        {
            int die;
            if (!int.TryParse(text, out die) || die < 1001)
            {
                throw new InvalidDataException("Enter a whole die number from 1001 to 2147483647.");
            }

            return die;
        }
        private void Accept(object sender, RoutedEventArgs args)
        {
            try
            {
                Die = ParseDie(DieInput.Text);
                DialogResult = true;
            }
            catch (InvalidDataException error) { Status.Text = error.Message; }
        }
    }
}
