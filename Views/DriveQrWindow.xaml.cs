using LensDrop.Services;
using System.Diagnostics;
using System.Windows;

namespace LensDrop.Views
{
    public partial class DriveQrWindow : Window
    {
        private readonly string _shareUrl;

        public DriveQrWindow(string shareUrl)
        {
            InitializeComponent();
            _shareUrl = shareUrl;
            TxtShareUrl.Text = shareUrl;
            ImgQrCode.Source = QrCodeGeneratorService.GenerateQrBitmap(shareUrl, 10);
        }

        private void BtnCopyLink_Click(object sender, RoutedEventArgs e)
        {
            Clipboard.SetText(_shareUrl);
            MessageBox.Show(
                LanguageManager.Get("ToastDriveLinkCopied"),
                LanguageManager.Get("DlgDriveQrTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void BtnOpenBrowser_Click(object sender, RoutedEventArgs e)
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _shareUrl,
                UseShellExecute = true
            });
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
