using System.Windows;
using ClassicWpf.Helpers;

namespace ClassicWpf
{
    /// <summary>The main window: shows a greeting built by <see cref="Greeting"/>.</summary>
    public partial class MainWindow : Window
    {
        /// <summary>Creates the window and fills in the greeting.</summary>
        public MainWindow()
        {
            InitializeComponent();
            GreetingText.Text = Greeting.AsJson("hello");
        }
    }
}
