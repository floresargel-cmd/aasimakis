using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    internal sealed class OperatorAlertsWindow : Window
    {
        private readonly OperatorAlertService service;
        private readonly ListBox list = new ListBox { DisplayMemberPath = "Details", HorizontalContentAlignment = HorizontalAlignment.Stretch };
        internal OperatorAlertsWindow(OperatorAlertService service)
        {
            this.service = service;
            Title = "Operator alerts";
            Width = 1000;
            Height = 600;
            MinWidth = 650;
            MinHeight = 350;
            Background = new SolidColorBrush(Color.FromRgb(240, 244, 247));
            var panel = new DockPanel { Margin = new Thickness(16), Background = Background };
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Details"));
            text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            text.SetValue(FrameworkElement.MarginProperty, new Thickness(8));
            list.DisplayMemberPath = "";
            list.ItemTemplate = new DataTemplate { VisualTree = text };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            var selected = new Button { Content = "Acknowledge selected", Padding = new Thickness(12, 8, 12, 8) };
            selected.Click += (s, e) => { var item = list.SelectedItem as OperatorAlert; if (item != null) { service.Acknowledge(item); } };
            var all = new Button { Content = "Acknowledge all", Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(8, 0, 0, 0) };
            all.Click += (s, e) => service.Acknowledge();
            bar.Children.Add(selected);
            bar.Children.Add(all);
            DockPanel.SetDock(bar, Dock.Top);
            panel.Children.Add(bar);
            panel.Children.Add(list);
            Content = panel;
            service.Changed += Refresh;
            Closed += (s, e) => service.Changed -= Refresh;
            Refresh();
        }
        private void Refresh()
        {
            var selected = list.SelectedItem;
            list.ItemsSource = service.History.ToArray();
            list.SelectedItem = selected;
        }
    }
}
