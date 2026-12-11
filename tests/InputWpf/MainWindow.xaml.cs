using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace InputWpf
{
    /// <summary>One button: the first press throws, the click after it awaits and reports.</summary>
    public partial class MainWindow : Window
    {
        /// <summary>Delay awaited in the click handler, in milliseconds.</summary>
        private const int AwaitDelayMs = 50;

        /// <summary>Number of mouse presses on the button.</summary>
        private int presses;

        /// <summary>Creates the window.</summary>
        public MainWindow()
        {
            InitializeComponent();
        }

        /// <summary>Throws on the first press, while the press is being handled.</summary>
        private void OnProbePreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            presses++;
            if (presses == 1)
            {
                throw new InvalidOperationException(App.SyncProbeMessage);
            }
        }

        /// <summary>Records the synchronization context, awaits, and reports where the code resumed.</summary>
        private async void OnProbeClick(object sender, RoutedEventArgs e)
        {
            SynchronizationContext context = SynchronizationContext.Current;
            string contextName = context == null ? "null" : context.GetType().Name;
            ScreenProbe.Result screen = ScreenProbe.Check();
            await Task.Delay(AwaitDelayMs);
            App.Report(contextName, Dispatcher.CheckAccess(), screen);
        }
    }
}
