using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    public partial class ProductionDetailsPanel : UserControl
    {
        public ProductionDetailsPanel()
        {
            InitializeComponent();
            GotKeyboardFocus += (sender, args) => Host?.DetailsFocusChanged();
            LostKeyboardFocus += (sender, args) =>
            {
                Host?.DetailsFocusChanged();
                QueueCommit();
            };
            AddHandler(ComboBox.SelectionChangedEvent, new SelectionChangedEventHandler((sender, args) => { if (IsKeyboardFocusWithin && args.OriginalSource is ComboBox) { QueueCommit(); } }));
            AddHandler(CheckBox.ClickEvent, new RoutedEventHandler((sender, args) => { if (args.OriginalSource is CheckBox) { QueueCommit(); } }));
            PreviewKeyDown += (sender, args) => { if (args.Key == Key.Enter && args.OriginalSource is TextBox) { args.Handled = true; QueueCommit(true); } };
        }
        internal static bool FieldHasFocus()
        {
            var field = Keyboard.FocusedElement as DependencyObject;
            if (field is ComboBoxItem item)
            {
                field = ItemsControl.ItemsControlFromItemContainer(item);
            }

            var text = field as TextBox;
            if (!(field is CheckBox) && !(field is ComboBox) && (text == null || text.IsReadOnly))
            {
                return false;
            }

            while (field != null)
            {
                if (field is ProductionDetailsPanel)
                {
                    return true;
                }

                field = field is Visual ? VisualTreeHelper.GetParent(field) : LogicalTreeHelper.GetParent(field);
            }
            return false;
        }
        private ProductionDetailsDraft Draft
        {
            get
            {
                return DataContext as ProductionDetailsDraft;
            }
        }
        private MainWindow Host
        {
            get
            {
                return Window.GetWindow(this) as MainWindow;
            }
        }
        private bool commitQueued;
        private void QueueCommit(bool enter = false)
        {
            if (commitQueued)
            {
                return;
            }

            commitQueued = true;
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                commitQueued = false;
                if (!enter && Keyboard.FocusedElement is TextBox)
                {
                    return;
                }

                var draft = Draft;
                var host = Host;
                if (draft != null && host != null)
                {
                    await host.CommitDetailsOnEditAsync(draft);
                }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }
        private void CalculateSpacers(object sender, RoutedEventArgs e)
        {
            if (Draft?.CalculateSpacers() == true)
            {
                QueueCommit();
            }
        }
        private async void ApplyProfile(object sender, RoutedEventArgs e)
        {
            if (Draft != null && Host != null)
            {
                await Host.ApplyDetailsProfileAsync(Draft);
            }
        }
        private async void SaveProduction(object sender, RoutedEventArgs e)
        {
            if (Draft != null && Host != null)
            {
                Draft.AutomaticSaveBlocked = false;
                await Host.CommitDetailsOnEditAsync(Draft);
            }
        }
        private void Discard(object sender, RoutedEventArgs e)
        {
            if (Draft != null && Host != null)
            {
                Host.DiscardDetailsTyping(Draft);
            }
        }
        private void LengthChanged(object sender, RoutedEventArgs e)
        {
            QueueCommit();
        }
    }
}
