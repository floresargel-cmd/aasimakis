using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    internal enum OperatorAction
    {
        None, Refresh, Settings, Earlier, Later, Delete, Virtual, Next, Ovens, Equipment, Help, About
    }
    internal sealed class ShortcutDescription
    {
        public string Keys
        {
            get; set;
        }
        public string Action
        {
            get; set;
        }
    }
    internal static class OperatorShortcuts
    {
        internal static readonly IReadOnlyList<ShortcutDescription> Descriptions = new[] {
            new ShortcutDescription { Keys="F1", Action="Open offline operator help" },
            new ShortcutDescription { Keys="F5 / Ctrl+F5", Action="Refresh production and recalculate the plan" },
            new ShortcutDescription { Keys="Ctrl+O", Action="Open planning settings" },
            new ShortcutDescription { Keys="Ctrl+Left / Ctrl+Right", Action="Move selected queued order earlier / later" },
            new ShortcutDescription { Keys="Ctrl+Delete", Action="Confirm deletion of selected unstarted order" },
            new ShortcutDescription { Keys="Ctrl++ / Ctrl+Num +", Action="Create virtual production (Ctrl+= is also accepted)" },
            new ShortcutDescription { Keys="Ctrl+N", Action="Confirm selected order as the next unstarted job" },
            new ShortcutDescription { Keys="Ctrl+P", Action="Open oven planning" },
            new ShortcutDescription { Keys="Ctrl+C", Action="Open stacker equipment outside text/grid editing" },
            new ShortcutDescription { Keys="Ctrl+Q", Action="Show About this WPF application (does not quit)" }
        };
        internal static OperatorAction Resolve(Key key, ModifierKeys modifiers, bool textEntry, bool grid)
        {
            if (key == Key.F1 && modifiers == ModifierKeys.None)
            {
                return OperatorAction.Help;
            }

            if (key == Key.F5 && (modifiers == ModifierKeys.None || modifiers == ModifierKeys.Control))
            {
                return OperatorAction.Refresh;
            }

            if ((key == Key.OemPlus || key == Key.Add) && (modifiers == ModifierKeys.Control || modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
            {
                return textEntry ? OperatorAction.None : OperatorAction.Virtual;
            }

            if (modifiers != ModifierKeys.Control)
            {
                return OperatorAction.None;
            }

            if (key == Key.O)
            {
                return OperatorAction.Settings;
            }

            if (key == Key.P)
            {
                return OperatorAction.Ovens;
            }

            if (key == Key.Q)
            {
                return OperatorAction.About;
            }

            if (textEntry)
            {
                return OperatorAction.None;
            }

            switch (key)
            {
                case Key.Left:
                    return OperatorAction.Earlier;
                case Key.Right:
                    return OperatorAction.Later;
                case Key.Delete:
                    return OperatorAction.Delete;
                case Key.N:
                    return OperatorAction.Next;
                case Key.C:
                    return grid ? OperatorAction.None : OperatorAction.Equipment;
                default:
                    return OperatorAction.None;
            }
        }
        internal static OperatorAction Resolve(KeyEventArgs args)
        {
            bool text = false, grid = false;
            var current = Keyboard.FocusedElement as DependencyObject;
            while (current != null)
            {
                text |= current is TextBoxBase || current is PasswordBox || current is ComboBox;
                grid |= current is DataGrid;
                current = current is Visual || current is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current)
                    : current is FrameworkContentElement content ? content.Parent : LogicalTreeHelper.GetParent(current);
            }
            return Resolve(args.Key == Key.System ? args.SystemKey : args.Key, Keyboard.Modifiers, text, grid);
        }
    }
}
