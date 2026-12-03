using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    public partial class OperatorHelpWindow : Window
    {
        private static readonly Dictionary<Window, OperatorHelpWindow> open = new Dictionary<Window, OperatorHelpWindow>();
        private readonly List<TextBox> pages = new List<TextBox>();
        private string lastSearch;
        private int nextCharacter;
        internal OperatorHelpWindow()
        {
            InitializeComponent();
            Add("Start", "GETTING STARTED\n\nThe dashboard connects on startup using App.config and its configured press. A destination-change prompt appears when a new active order has a different known destination from the previous worked order; simply loading a queued order does not trigger it. If settings cannot be found, use Connect live. Choose Press 1 or Press 2. Sample and imported snapshot views are inspection-only.\n\nWPF signs in on connection as the configured startup account (admin by default), matching the old workstation app. The header shows the account. Sign out to switch accounts; signing out lasts until the next connection. Set Runtime/AutoLogin=false in App.config for manual sign-in. If automatic sign-in is unavailable, use Sign in with your existing application account. Office permission controls profile settings; Press controls marking jobs On press; Stacker controls Finished status, basket quantities and basket Ready. Editing total quantity requires Office and Stacker together. Queue ordering, virtual creation, planning settings and confirmed unstarted-order deletion use the legacy authenticated scheduling access.\n\nThe large canvas shows the stacking plan or recorded baskets. Select a production card or drawn profile for details. Fill panel is the default: the complete basket fits the available drawing area without scrolling or stretching its proportions. The compact header and queue leave more room for the basket; saved dimensions and placements are unchanged. The production-card profile preview remains proportional. Layer quantity and weight labels sit beside the frame, with guide lines to identify each level; labels stay readable when close layers need separation. Fill panel is applied automatically without view controls in the toolbar. Wheel zooms and middle-drag pans. Manage queue, Edit selected profile, Save edits and Reset edits are available under Options. The queue contains the selected press's loaded orders; your account's profile limit can restrict how many appear.\n\nF5 or Ctrl+F5 refreshes saved data and recalculates. Typing is preserved until it is valid and committed. Connected inline edits save when you leave the text fields or press Enter; checkbox changes save automatically. Offline/staged previews use apply, save or discard. LOCAL PREVIEW is not saved production. Opening a sample/snapshot disconnects live data.");
            Add("Production totals", "PRODUCTION QUANTITY RULES\n\nConnected, signed-in refresh synchronizes the selected press's scheduled order totals from ERP RunPc and basket quantities from recorded LayerSummary. When billet inputs are present, total production uses the legacy billet/run-out/scrap/die-multiplicity calculation. Missing ERP matches retain their existing total. New dies inherit imported Profile spacing and In comb defaults. Read-only/offline views never write these values.\n\nA Double value that has not been initialized is displayed as checked, as in the old app. Opening it alone does not rewrite the stored code. Ready weight validation uses the same die-weight precision as the drawing. Temper must be selected from the configured list. Angle and edited die weight use two decimals. Multiplicity supports the legacy positive whole-number range; an impossible quantity overflow is reported rather than wrapped.");
            Add("Refresh timing", "AUTOMATIC REFRESH\n\nThe header shows Now and Next, as in the old app. Next is the actual scheduled production refresh time. The existing workstation settings use a 120-second database/production interval (StackPlan/DbCheckSeconds) and a 2-second header interval (StackPlan/MainTimerSeconds). MainTimerSeconds does not control database reloads.\n\nThe application loads immediately on connection and refreshes on manual Refresh/F5, saved edits and production changes. Periodic loads do not overlap. After a load completes, the next automatic run is scheduled using the configured database interval, including after a failed load.\n\nNext shows Paused while editing, saving or using a workflow that suspends refresh; Refreshing during a load; Connecting during startup sign-in; and a dash when disconnected or viewing a sample/snapshot. Finishing valid edits or closing the workflow resumes scheduling. An unresolved edit remains paused until saved or discarded. A delayed dispatcher may briefly show Due. Settings changes to these intervals take effect on reconnect.");
            Add("Inline edits", "INLINE ORDER VALUES\n\nIn a connected, signed-in session, order-detail checkboxes save automatically. Finish typing and leave the text fields, or press Enter, to save numeric/text values. The saved data is reloaded and the drawing recalculates. The separate Edit selected profile dialog continues to use Apply preview and Save edits. Offline editing remains a local preview.\n\nDouble immediately recalculates spacer slots. A virtual length below 3352.8 mm selects Double; a longer length selects single length. Calculate spacers and automatic mode use the values currently displayed. On next basket also checks On next layer. Profile settings apply to the die; next-basket/layer flags apply to the selected production order. Existing account permissions and imported-field restrictions still apply.\n\nInvalid text stays in the field for correction. A conflict or uncertain database result retains your entries and stops automatic retries. Inspect saved values, then Discard typing and refresh, or explicitly use Save production values to retry the same desired changes. Unsaved profile previews must be saved or reset before automatic inline saving resumes.");
            Add("Alerts", "OPERATOR ALERTS AND ERROR EMAIL\n\nThe workspace banner shows active alerts for the selected press. Open Alerts for history, status and email results. Acknowledge marks an alert as reviewed; it remains active until a successful refresh or operation confirms recovery. Repeated refreshes update the existing fault instead of adding duplicate history entries.\n\nReal current-basket placement failures and profile spacing safety-limit errors reproduce the legacy alerts. Previous profile contents are informational. Overweight red text and the MAX WEIGHT background remain visual warnings; they do not independently send an email. Database refresh/processing failures, unconfirmed saves and equipment connection/acknowledgement failures also appear here. An unknown equipment result must be inspected before another command.\n\nError emails use the App.config appSettings: EnableErrorEmailNotification, ErrorEmailIntervalMinutes (60 on this workstation), SmtpHost, SmtpPort, SmtpEnableSsl, SmtpFrom, SmtpTo and SmtpSubjectPrefix. SMTP credentials are not inferred from database credentials. Only errors request email. All errors and presses share one interval; errors continuing beyond that interval may produce a reminder. Failed or uncertain sends consume the interval too. The interval persists across restarts for this Windows account.\n\nEmail delivery runs in the background with a 15-second cancellation timeout. Attachments show only the main application's content; if capture fails, the message is sent without an image. Submitted means accepted by the SMTP server, not confirmed recipient delivery. Email failure status is shown in Alerts without creating another error email. General INFO/WARN/ERROR logs use Logging/LogDirectory in App.config. A blank folder uses logs beside the executable; unavailable folders fall back to %LOCALAPPDATA%\\ApexStackPlan.Wpf\\Logs. Daily local alert logs and the shared email interval file are stored in %LOCALAPPDATA%\\ApexStackPlan.Wpf\\Alerts.\n\nNormal live connection enables notifications. Sample, snapshot and verification modes do not send to configured recipients. Disconnect stops notifications. Email does not stop the PLC or create an equipment interlock.");
            Add("Orders", "PRODUCTION ORDERS\n\nUse Manage queue for status, quantities, reordering and virtual jobs. Imported temper, length and density are read-only; virtual jobs can edit them with Office permission. Basket counters and recorded drawing quantities come from different saved sources; editing a counter does not rewrite LayerSummary history.\n\nSelect a card, then use Options → Selected production order, or a keyboard shortcut. Ctrl+Left/Right moves it one visible place earlier/later. Ctrl+N confirms it as the next unstarted job, resetting its double-length and next-layer/next-basket flags as in the legacy app. Ctrl++ asks for a die number and creates a virtual job on the selected press.\n\nCtrl+Delete or Delete selected order in Manage queue asks for confirmation naming the SO, die, press and production row. Only initial or scheduled orders with zero basket quantity can be deleted. On-press, finished and already-counted orders require review/finishing instead. Deletion has no Undo. It removes only the production row; recorded basket history, profile defaults and other orders remain. An external production importer may recreate an imported job.\n\nActions validate current identity, press, status and edited values. If an order changed after selection, refresh and review before retrying. An unconfirmed result requires reloading the actual saved queue; do not assume the action failed or submit another deletion blindly. Local deletion audit records contain operator, order identity, time and outcome, with no passwords or connection strings.\n\nTyping in an editable field keeps normal Ctrl+C, Ctrl+Left/Right and Ctrl+Delete behavior. Those keystrokes do not move or delete production while you edit text. Apply/save or discard unsaved typing and previews before changing the queue.");
            Add("Destination change", "DESTINATION CHANGE HOLD\n\nA destination change blocks the next order and WPF equipment publishing. Replace the physical basket. WPF detects a different stationary basket at this press automatically; no Ready confirmation is required. Closing the warning does not release the hold. The optional Ready action and read-only equipment feedback remain available. If automatic production was already active, it continues with a fresh plan after verification; no reconnect, manual Refresh or restart is required. An operator Stop cancels this continuation. The crane database supplies physical basket identity; selecting another drawing does not change it.");
            Add("Profiles", "PROFILE SETTINGS AND DRAWINGS\n\nExpand Order details & edits on a production card. Angle rotates the profile; profile spacing changes horizontal separation; multiplicity is the number of physical sections represented by the drawing. Double length uses the legacy single/double rules. On next layer / On next basket influence scheduling. In comb forces comb placement.\n\nCalculate spacers fills numbered slots 1–8 using the legacy cut-length rules; you can adjust them manually. Apply profile preview recalculates locally. Save edits persists staged profile settings and placement flags with Office permission. Save production values persists supported production-row fields using the displayed role checks. Shared die settings affect other orders with that die.\n\nOriginal queue colors distinguish orders. First-basket/recorded comparisons use gold for exact counts, dark red when drawn quantity is below recorded, and dark green for the recorded portion when planned quantity is higher. Parentheses show recorded quantities/weights. Missing drawings and unscheduled demand are reported.\n\nOptions → Planning settings edits shared minimum stable layer width (66–90%) and arc precision (10–45 degrees), plus your account's profile limit. Zero loads all queued orders. Shared changes affect both presses and refreshed automatic plans. Settings updates are transactional and notify existing clients; valid untouched fields changed by another operator are preserved.");
            Add("Baskets", "BASKETS AND EQUIPMENT\n\nWhen a known calculated basket weight exceeds its configured limit, the weight header and basket tab turn red and the drawing shows a tiled MAX WEIGHT background. The OVERWEIGHT message shows calculated weight, limit and excess. It clears when refreshed data is within the limit. This uses calculated basket data, not a live scale reading; existing Ready and PLC publish checks still apply.\n\nOptions → Basket operations requires Stacker permission. Choose the physical basket from equipment inventory; a basket number reported on a plan is not an equipment assignment. Save spacer layout updates its per-basket hardware settings without crediting quantities. Confirm basket ready saves layout and reviewed quantities together, with a per-load receipt preventing duplicate quantity credits. It does not move the basket or finish an order.\n\nStacker equipment → Connect reads XIN/XOUT only. Send reviewed stacking plan is an explicit manual publish. Start automatic publishing loads fresh saved production and publishes changed command banks while the equipment window stays open or minimized. The dashboard remains usable. Local previews and unapplied typing are excluded.\n\nThe existing PLC mapping supports 15 layers per command bank. WPF rejects larger/incomplete plans. An empty saved queue clears both banks. Stale data, lost permissions/ownership, a changed source/press or uncertain writes stop publishing and heartbeat. Reconnect, inspect and explicitly restart after resolving a fault. Failed commands are not replayed automatically.\n\nA write acknowledgement confirms tag acceptance; matching XIN readback confirms stored command values. XOUT is observed equipment feedback. None proves machine-cycle completion or crane motion. Verify the site's controller route and program before commissioning, and use one equipment writer. Settings and profile edits can change later published layouts.");
            Add("Ovens", "OVEN PLANNING\n\nOpen Options → Oven planning or Ctrl+P. Brown frames show observed entrance baskets; colored profiles show projected loads. Future frames use plan numbers, not physical basket reservations. The modeless view refreshes saved production and occupancy; select an order to highlight its profiles across baskets.\n\nEach stack holds up to four baskets. Profiles longer than 7365 mm require a center stack. The legacy insertion/clearance rules choose rear side stacks, front side stacks and then available centers. A basket that cannot fit opens a future batch. Missing/contradictory entrance data is shown for review; future batches assume an empty entrance. Missing cut lengths leave baskets explicitly unassigned.\n\nDrag a planned order's actual profiles onto another order to insert it before that order in the production queue, then confirm. This changes saved queue sequence, not a crane/oven mission. Sign in and save/reset pending main-screen edits first. Ctrl+F5/F5 refreshes the oven view; wheel zooms and middle-drag pans.");
            Add("Keys", "KEYBOARD SHORTCUTS\n\n" + string.Join("\n\n", OperatorShortcuts.Descriptions.Select(row => row.Keys + "\n" + row.Action))
                + "\n\nQueue mutations require live data, application sign-in, an eligible selected row and no pending typing/preview. Text entry keeps editing/copy keys. Data grids retain Ctrl+C for copying cells. Ctrl+Q opens About, matching the old About shortcut; it does not quit the application.");
            Add("Support", "TROUBLESHOOTING\n\nNot connected / STALE: check the source label and connection status. Refresh retries data loading. Connect live can locate App.config when missing. No raw provider messages or credentials are shown. A missing/invalid shared planning setting is flagged in the status; duplicate setting names must be resolved before planning can continue.\n\nDXF unavailable: check the configured drawing share and the die's file. The default is I:\\ProductionPlanDxfs, with a hundred-number folder (for example 6500\\6591.dxf). Unsupported geometry is flagged rather than partially drawn.\n\nBackground production processes initial (-1) and pending-next (-2) jobs only while connected and signed in, scoped to the selected press. Multiple next-job requests or an already-started pending request need operator review. Status appears below the main connection line.\n\nIf a save conflicts, retain or discard your typing, reload the current data and review before retrying. Lost equipment acknowledgements may leave partial banks applied; inspect actual equipment state before another send.\n\nDeletion audit folder:\n" + ProductionDeletion.LogDirectory + "\n\nAudit files are local to this Windows account; an interrupted database commit can leave an Unconfirmed outcome. Reload saved data to establish the result.");
            Add("About", "APEX PRODUCTION STACKING PLAN · WPF\n\nManaged Windows desktop application targeting .NET Framework 4.8, x86.\n\nAssembly version: " + Assembly.GetExecutingAssembly().GetName().Version
                + "\n\nApplication folder:\n" + AppDomain.CurrentDomain.BaseDirectory + "\n\nThis help is bundled into the application and works offline. It uses native WPF controls and contains no external web scripts. Qt is not required by this executable.\n\nProduction deployment and machine commissioning are separate from simulator verification.\n\nCtrl+Q displays this page; use the window Close button to exit the application.");
            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Escape)
                {
                    args.Handled = true;
                    Close();
                }
                else if (args.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    args.Handled = true;
                    SearchInput.Focus();
                    SearchInput.SelectAll();
                }
                else if (args.Key == Key.Enter && SearchInput.IsKeyboardFocusWithin)
                {
                    args.Handled = true;
                    Find();
                }
            };
        }
        private void Add(string title, string text)
        {
            var page = new TextBox
            {
                Text = text,
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                BorderThickness = new Thickness(0),
                Background = Brushes.White,
                Padding = new Thickness(18),
                FontSize = 13
            };
            pages.Add(page);
            Topics.Items.Add(new TabItem { Header = title, Content = page });
        }
        internal static OperatorHelpWindow ShowFor(Window owner, bool about = false)
        {
            OperatorHelpWindow window;
            if (!open.TryGetValue(owner, out window))
            {
                window = new OperatorHelpWindow { Owner = owner };
                open[owner] = window;
                window.Closed += (sender, args) => open.Remove(owner);
                window.Show();
            }
            if (about)
            {
                window.Topics.SelectedIndex = window.Topics.Items.Count - 1;
            }

            if (window.WindowState == WindowState.Minimized)
            {
                window.WindowState = WindowState.Normal;
            }

            window.Activate();
            return window;
        }
        internal static void AttachTo(Window owner)
        {
            owner.PreviewKeyDown += (sender, args) =>
            {
                var action = OperatorShortcuts.Resolve(args);
                if (action == OperatorAction.Help || action == OperatorAction.About)
                {
                    args.Handled = true;
                    if (!args.IsRepeat)
                    {
                        ShowFor(owner, action == OperatorAction.About);
                    }
                }
            };
        }
        internal bool Find()
        {
            string query = SearchInput.Text.Trim();
            if (query.Length == 0)
            {
                SearchStatus.Text = "Enter a word or shortcut to find.";
                return false;
            }
            int start = Math.Max(0, Topics.SelectedIndex);
            if (!string.Equals(lastSearch, query, StringComparison.OrdinalIgnoreCase))
            {
                nextCharacter = 0;
            }

            lastSearch = query;
            for (int offset = 0; offset <= pages.Count; offset++)
            {
                int index = (start + offset) % pages.Count;
                int from = offset == 0 ? Math.Min(nextCharacter, pages[index].Text.Length) : 0;
                int found = pages[index].Text.IndexOf(query, from, StringComparison.OrdinalIgnoreCase);
                if (found < 0)
                {
                    continue;
                }

                Topics.SelectedIndex = index;
                pages[index].UpdateLayout();
                pages[index].Focus();
                pages[index].Select(found, query.Length);
                int line = pages[index].GetLineIndexFromCharacterIndex(found);
                if (line >= 0)
                {
                    pages[index].ScrollToLine(line);
                }

                nextCharacter = found + query.Length;
                SearchStatus.Text = "Found in " + ((TabItem)Topics.Items[index]).Header;
                return true;
            }
            SearchStatus.Text = "No match found.";
            nextCharacter = 0;
            return false;
        }
        private void FindNext(object sender, RoutedEventArgs args)
        {
            Find();
        }
        private void CloseHelp(object sender, RoutedEventArgs args)
        {
            Close();
        }
    }
}
