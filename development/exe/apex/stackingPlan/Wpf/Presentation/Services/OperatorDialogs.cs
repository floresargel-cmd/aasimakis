using System.Windows;
namespace ApexStackPlan.Wpf
{
    internal static class OperatorDialogs
    {
        internal static bool ConfirmDeletion(Window owner, QueueProductionRow row)
        {
            return MessageBox.Show(owner, "Delete production order " + row.So + " (die " + row.Die + ") from Press " + row.Press + "?\n\n"
                + "This removes production row " + row.Id + ". Recorded basket history and profile defaults are retained. This action has no Undo.",
                "Delete production order", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        }
    }
}
