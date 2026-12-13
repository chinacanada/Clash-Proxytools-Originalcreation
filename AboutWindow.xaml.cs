using System.Diagnostics;
using System.Windows;
using System.Windows.Navigation;

namespace EdgeClash
{
    public partial class AboutWindow : Window
    {
        public AboutWindow()
        {
            InitializeComponent();
        }

        private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            // .NET 6 打开默认浏览器必须 UseShellExecute
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            e.Handled = true;
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
    }
}
