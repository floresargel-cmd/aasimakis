using System;
using System.Threading;
using System.Windows;

namespace ApexStackPlan.Wpf
{
    public partial class LoginWindow : Window
    {
        private readonly string connectionString;
        private bool busy;
        internal OperatorSession Session
        {
            get; private set;
        }
        internal LoginWindow(string connectionString)
        {
            this.connectionString = connectionString;
            InitializeComponent();
            OperatorHelpWindow.AttachTo(this);
            Closing += (sender, args) => { if (busy) { args.Cancel = true; } };
        }
        private async void SignIn(object sender, RoutedEventArgs e)
        {
            busy = true;
            IsEnabled = false;
            LoginError.Text = "Signing in…";
            try
            {
                Session = await OperatorSession.LoginAsync(connectionString, UserInput.Text, PasswordInput.Password, CancellationToken.None);
                ApplicationLog.Info("Operator signed in; account ID " + Session.Id + ".");
                busy = false;
                DialogResult = true;
            }
            catch (UnauthorizedAccessException error) { ApplicationLog.Warning("Operator sign-in rejected.", error); LoginError.Text = error.Message; }
            catch (Exception error) { ApplicationLog.Error("Operator sign-in verification failed.", error); LoginError.Text = "Could not verify the application account. Check the database connection."; }
            finally { PasswordInput.Clear(); busy = false; IsEnabled = true; }
        }
    }
}
