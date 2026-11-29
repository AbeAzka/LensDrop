using LensDrop.Models;
using LensDrop.Services;
using LensDrop.Views;
using MediaDevices;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LensDrop
{
    public class AppUserPreferences
    {

        public bool AutoLoginGoogle { get; set; } = true;
        public string OutputDirectory { get; set; } = string.Empty;
        public string DriveRootFolder { get; set; } = "LensDrop_Backup";
        public bool SeparateType { get; set; } = true;
        public bool GroupDate { get; set; } = true;
        public bool GroupModel { get; set; } = false;
        public bool RenameTimestamp { get; set; } = false;
        public bool IsProUnlocked { get; set; } = false;

        // Pengaturan Aplikasi v0.3
        public bool DefaultUploadToDrive { get; set; } = true;
        public bool IncludeSubfoldersOnFolderImport { get; set; } = true;
        public bool CopyLocalFolderFiles { get; set; } = true;
        public bool AutoScanUsbOnConnect { get; set; } = true;
        public int DefaultJpegQuality { get; set; } = 95;
        public string LastImportedLocalFolder { get; set; } = string.Empty;
    }

    public partial class MainWindow : Window
    {
        private readonly List<ICameraSource> _availableSources = new();
        private readonly WifiCameraDiscoveryService _wifiDiscovery = new();
        private readonly MediaSorterService _sorterService = new();
        private readonly GoogleDriveSyncService _driveService = new();
        private readonly PhotoEditorService _photoEditorService = new();
        public string AppVersionBadge { get; }

        private readonly ObservableCollection<CameraMediaItem> _mediaItems = new();
        private ICollectionView? _mediaView;
        private AppUserPreferences _prefs = new();
        private bool _isUiReady = false;
        private string? _lastDriveSortedFolderId;
        private CancellationTokenSource? _transferCts;

        private const int WM_DEVICECHANGE = 0x0219;
        private const int DBT_DEVICEARRIVAL = 0x8000;

        private static string PrefsFilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LensDrop",
            "preferences.json"
        );

        public MainWindow()
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            // Format menjadi "STUDIO v0.3.1" (Major.Minor.Build)
            AppVersionBadge = version != null
                ? $"STUDIO v{version.Major}.{version.Minor}.{version.Build}"
                : "STUDIO v0.3";

            InitializeComponent();
            DataContext = this; // Pastikan DataContext mengarah ke class ini (atau masukkan properti ke ViewModel)
            LoadPreferences();

            _mediaView = CollectionViewSource.GetDefaultView(_mediaItems);
            _mediaView.Filter = FilterMediaPredicate;
            GridMedia.ItemsSource = _mediaView;

            _isUiReady = true;
            UpdateFolderPreview();
            UpdateSummaryStats();

            LanguageManager.LanguageChanged += OnLanguageChanged;

            Loaded += async (_, _) =>
            {
                await AutoLoginGoogleIfEnabledAsync();
                await RefreshCamerasAndScanAsync();
            };

            Closed += (_, _) => LanguageManager.LanguageChanged -= OnLanguageChanged;
        }

        private void OnLanguageChanged()
        {
            SetGoogleProfileUi(_driveService.IsAuthenticated);
            UpdateSummaryStats();
            UpdateFolderPreview();
        }

        private void LoadPreferences()
        {
            try
            {
                if (File.Exists(PrefsFilePath))
                {
                    string json = File.ReadAllText(PrefsFilePath);
                    _prefs = JsonSerializer.Deserialize<AppUserPreferences>(json) ?? new AppUserPreferences();
                }
            }
            catch
            {
                _prefs = new AppUserPreferences();
            }

            if (string.IsNullOrWhiteSpace(_prefs.OutputDirectory))
            {
                _prefs.OutputDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                    "LensDrop"
                );
            }

            ApplyPreferencesToUi();
        }

        private void ApplyPreferencesToUi()
        {
            bool prevReady = _isUiReady;
            _isUiReady = false;

            ChkAutoLoginDrive.IsChecked = _prefs.AutoLoginGoogle;
            TxtOutputDir.Text = _prefs.OutputDirectory;
            TxtDriveRootFolder.Text = _prefs.DriveRootFolder;
            ChkUploadDrive.IsChecked = _prefs.DefaultUploadToDrive;
            ChkSeparateType.IsChecked = _prefs.SeparateType;
            ChkGroupDate.IsChecked = _prefs.GroupDate;
            ChkGroupModel.IsChecked = _prefs.GroupModel;
            ChkRenameTimestamp.IsChecked = _prefs.RenameTimestamp;

            _isUiReady = prevReady;
        }

        private void SavePreferences()
        {
            if (!_isUiReady) return;
            try
            {
                _prefs.AutoLoginGoogle = ChkAutoLoginDrive.IsChecked == true;
                _prefs.OutputDirectory = TxtOutputDir.Text;
                _prefs.DriveRootFolder = TxtDriveRootFolder.Text;
                _prefs.DefaultUploadToDrive = ChkUploadDrive.IsChecked == true;
                _prefs.SeparateType = ChkSeparateType.IsChecked == true;
                _prefs.GroupDate = ChkGroupDate.IsChecked == true;
                _prefs.GroupModel = ChkGroupModel.IsChecked == true;
                _prefs.RenameTimestamp = ChkRenameTimestamp.IsChecked == true;

                Directory.CreateDirectory(Path.GetDirectoryName(PrefsFilePath)!);
                File.WriteAllText(PrefsFilePath, JsonSerializer.Serialize(_prefs, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            source?.AddHook(WndProc);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_DEVICECHANGE && wParam.ToInt32() == DBT_DEVICEARRIVAL && _prefs.AutoScanUsbOnConnect)
            {
                Dispatcher.InvokeAsync(async () =>
                {
                    TxtLog.Text = LanguageManager.Get("LogUsbDetected");
                    await RefreshCamerasAndScanAsync();
                });
            }
            return IntPtr.Zero;
        }

        // ==================== GOOGLE AUTO-LOGIN & PROFILE ====================

        private async Task AutoLoginGoogleIfEnabledAsync()
        {
            if (ChkAutoLoginDrive.IsChecked != true)
                return;

            if (!_driveService.HasSavedToken())
            {
                SetGoogleProfileUi(false);
                return;
            }

            TxtProfileName.Text = LanguageManager.Get("ProfileRestoring");
            TxtProfileEmail.Text = LanguageManager.Get("ProfileAutoLoginSub");
            BtnLoginDrive.IsEnabled = false;

            bool restored = await _driveService.TrySilentAuthenticateAsync("credentials.json");
            SetGoogleProfileUi(restored);

            if (restored)
            {
                TxtLog.Text = LanguageManager.Get("LogAutoLoginSuccess", _driveService.CurrentUser?.Name ?? "");
            }
            else if (!string.IsNullOrWhiteSpace(_driveService.LastAuthError))
            {
                TxtLog.Text = LanguageManager.Get("LogSessionExpired", _driveService.LastAuthError);
            }
        }

        private void SetGoogleProfileUi(bool isConnected)
        {
            if (isConnected && _driveService.CurrentUser != null)
            {
                var user = _driveService.CurrentUser;
                TxtProfileName.Text = user.Name;
                TxtProfileEmail.Text = string.IsNullOrWhiteSpace(user.Email)
                    ? LanguageManager.Get("ProfileDriveActive")
                    : user.Email;
                TxtAvatarInitials.Text = user.Initials;
                AvatarBg.Fill = new SolidColorBrush(Color.FromRgb(5, 150, 105));

                if (!string.IsNullOrWhiteSpace(user.PictureUrl))
                {
                    try
                    {
                        var bmp = new BitmapImage(new Uri(user.PictureUrl, UriKind.Absolute));
                        BrushAvatarImage.ImageSource = bmp;
                        AvatarImageEllipse.Visibility = Visibility.Visible;
                    }
                    catch
                    {
                        AvatarImageEllipse.Visibility = Visibility.Collapsed;
                    }
                }
                else
                {
                    AvatarImageEllipse.Visibility = Visibility.Collapsed;
                }

                BadgeDriveStatus.SetResourceReference(Border.BackgroundProperty, "SuccessLightBrush");
                BadgeDriveStatus.SetResourceReference(Border.BorderBrushProperty, "SuccessBorderBrush");

                BtnLoginDrive.Content = LanguageManager.Get("BtnLogoutGoogle");
                BtnLoginDrive.Background = new SolidColorBrush(Color.FromRgb(220, 38, 38));
                BtnLoginDrive.IsEnabled = true;
            }
            else
            {
                TxtProfileName.Text = LanguageManager.Get("ProfileNotLoggedIn");
                TxtProfileEmail.Text = LanguageManager.Get("ProfileClickToSync");
                TxtAvatarInitials.Text = "G";
                AvatarBg.Fill = new SolidColorBrush(Color.FromRgb(148, 163, 184));
                AvatarImageEllipse.Visibility = Visibility.Collapsed;

                BadgeDriveStatus.SetResourceReference(Border.BackgroundProperty, "BgSubtleBrush");
                BadgeDriveStatus.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

                BtnLoginDrive.Content = LanguageManager.Get("BtnLoginGoogle");
                BtnLoginDrive.Background = new SolidColorBrush(Color.FromRgb(37, 99, 235));
                BtnLoginDrive.IsEnabled = true;
            }
        }

        private async void BtnLoginDrive_Click(object sender, RoutedEventArgs e)
        {
            if (_driveService.IsAuthenticated)
            {
                var confirm = MessageBox.Show(
                    LanguageManager.Get("DlgLogoutMsg", _driveService.CurrentUser?.Email ?? ""),
                    LanguageManager.Get("DlgLogoutTitle"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question
                );
                if (confirm != MessageBoxResult.Yes) return;

                await _driveService.LogoutAsync();
                SetGoogleProfileUi(false);
                TxtLog.Text = LanguageManager.Get("LogLoggedOut");
                return;
            }

            BtnLoginDrive.IsEnabled = false;
            TxtProfileName.Text = LanguageManager.Get("ProfileOpeningBrowser");
            try
            {
                await _driveService.AuthenticateAsync("credentials.json");
                SetGoogleProfileUi(true);
                TxtLog.Text = LanguageManager.Get("LogLoginSuccess", _driveService.CurrentUser?.Name ?? "", _driveService.CurrentUser?.Email ?? "");
            }
            catch (Exception ex)
            {
                SetGoogleProfileUi(false);
                MessageBox.Show(
                    LanguageManager.Get("DlgLoginFailed", ex.Message),
                    LanguageManager.Get("BtnLoginGoogle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void ChkAutoLoginDrive_Changed(object sender, RoutedEventArgs e)
        {
            SavePreferences();
        }

        // ==================== CAMERA & LOCAL FOLDER SOURCE ====================

        private async Task RefreshCamerasAndScanAsync()
        {
            BtnRefreshCameras.IsEnabled = false;
            TxtLog.Text = LanguageManager.Get("LogSearchingSources");

            var existingFolders = _availableSources.OfType<LocalFolderSource>().ToList();
            foreach (var src in _availableSources.Where(s => s is not LocalFolderSource))
                src.Disconnect();

            _availableSources.Clear();
            CmbCameras.Items.Clear();

            var devices = MediaDevice.GetDevices();
            foreach (var dev in devices)
            {
                _availableSources.Add(new UsbCameraSource(dev));
            }

            var wifiIps = await _wifiDiscovery.DiscoverCameraIpsAsync(1200);
            foreach (var ip in wifiIps)
            {
                _availableSources.Add(new WifiPtpIpCameraSource(ip));
            }

            foreach (var folderSrc in existingFolders)
            {
                _availableSources.Add(folderSrc);
            }

            foreach (var src in _availableSources)
            {
                CmbCameras.Items.Add(src);
            }

            if (CmbCameras.Items.Count > 0)
            {
                CmbCameras.SelectedIndex = 0;
                TxtCameraHint.Text = LanguageManager.Get("HintSourcesReady", CmbCameras.Items.Count);
            }
            else
            {
                _mediaItems.Clear();
                UpdateSummaryStats();
                TxtCameraHint.Text = LanguageManager.Get("HintNoSources");
                TxtLog.Text = LanguageManager.Get("LogNoSources");
            }

            BtnRefreshCameras.IsEnabled = true;
        }

        private void BtnSelectSourceFolder_Click(object sender, RoutedEventArgs e)
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = LanguageManager.Get("DlgPickSourceFolderDesc"),
                UseDescriptionForTitle = true,
                SelectedPath = Directory.Exists(_prefs.LastImportedLocalFolder)
                    ? _prefs.LastImportedLocalFolder
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            };

            if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath))
                return;

            string selectedFolder = dialog.SelectedPath;
            _prefs.LastImportedLocalFolder = selectedFolder;
            SavePreferences();

            var duplicate = _availableSources
                .OfType<LocalFolderSource>()
                .FirstOrDefault(f => string.Equals(f.FolderPath, selectedFolder, StringComparison.OrdinalIgnoreCase));

            if (duplicate != null)
            {
                _availableSources.Remove(duplicate);
                CmbCameras.Items.Remove(duplicate);
            }

            var folderSource = new LocalFolderSource(selectedFolder, _prefs.IncludeSubfoldersOnFolderImport);
            _availableSources.Add(folderSource);
            CmbCameras.Items.Add(folderSource);
            CmbCameras.SelectedItem = folderSource;
            TxtCameraHint.Text = LanguageManager.Get("HintLocalFolderActive", selectedFolder);
        }

        private async void CmbCameras_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbCameras.SelectedItem is not ICameraSource selectedSource) return;

            TxtLog.Text = LanguageManager.Get("LogScanningSource", selectedSource.DisplayName);
            _mediaItems.Clear();
            UpdateSummaryStats();

            try
            {
                var items = await selectedSource.ScanMediaAsync();
                foreach (var item in items)
                {
                    item.PropertyChanged += (_, args) =>
                    {
                        if (args.PropertyName == nameof(CameraMediaItem.IsSelected))
                            UpdateSummaryStats();
                    };
                    _mediaItems.Add(item);
                }

                ApplySortOrder();
                _mediaView?.Refresh();
                UpdateSummaryStats();
                TxtLog.Text = LanguageManager.Get("LogScanCompleted", items.Count, selectedSource.DisplayName);
            }
            catch (Exception ex)
            {
                TxtLog.Text = LanguageManager.Get("LogScanFailed");
                MessageBox.Show($"{LanguageManager.Get("LogScanFailed")}: {ex.Message}", LanguageManager.Get("CardSourceTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnRefreshCameras_Click(object sender, RoutedEventArgs e)
        {
            await RefreshCamerasAndScanAsync();
        }

        private void BtnAddWifiIp_Click(object sender, RoutedEventArgs e)
        {
            string ip = TxtWifiIp.Text.Trim();
            if (string.IsNullOrWhiteSpace(ip))
            {
                MessageBox.Show(
                    LanguageManager.Get("DlgEmptyIpMsg"),
                    LanguageManager.Get("DlgEmptyIpTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var wifiCam = new WifiPtpIpCameraSource(ip);
            _availableSources.Add(wifiCam);
            CmbCameras.Items.Add(wifiCam);
            CmbCameras.SelectedItem = wifiCam;
        }

        // ==================== PHOTO EDITOR & BATCH EDIT INTEGRATION ====================

        private async Task OpenPhotoEditorForItemAsync(CameraMediaItem item)
        {
            if (!item.IsEditableImage)
            {
                MessageBox.Show(
                    LanguageManager.Get("DlgUnsupportedFormatMsg"),
                    LanguageManager.Get("DlgUnsupportedFormatTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (CmbCameras.SelectedItem is not ICameraSource activeSource) return;

            try
            {
                if (string.IsNullOrWhiteSpace(item.LocalCachedPath) || !File.Exists(item.LocalCachedPath))
                {
                    TxtLog.Text = LanguageManager.Get("LogDownloadingPreview", item.FileName);
                    string previewCacheDir = Path.Combine(Path.GetTempPath(), "LensDrop_EditCache");
                    item.LocalCachedPath = await activeSource.DownloadFileAsync(item, previewCacheDir);
                }

                var initialSettings = item.EditSettings ?? new PhotoEditSettings
                {
                    JpegQuality = Math.Clamp(_prefs.DefaultJpegQuality, 70, 100)
                };

                int selectedEditableCount = _mediaItems.Count(x => x.IsSelected && x.IsEditableImage);

                var editorWin = new PhotoEditorWindow(
                    item.FileName,
                    item.LocalCachedPath,
                    initialSettings,
                    selectedEditableCount,
                    _prefs.IsProUnlocked)
                {
                    Owner = this
                };

                if (editorWin.ShowDialog() == true)
                {
                    if (editorWin.ApplyToAllRequested)
                    {
                        ApplyBatchEditToSelected(editorWin.ResultSettings, editorWin.IncludeOrientationOnBatch);
                    }
                    else
                    {
                        item.EditSettings = editorWin.ResultSettings;
                        item.IsSelected = true;
                        _mediaView?.Refresh();
                        UpdateSummaryStats();
                        TxtLog.Text = item.HasPendingEdits
                            ? LanguageManager.Get("LogEditApplied", item.FileName, item.EditSettings.PresetName)
                            : LanguageManager.Get("LogEditReverted", item.FileName);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"{LanguageManager.Get("DlgPreviewError", ex.Message)}", LanguageManager.Get("EditorHeaderBadge"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ApplyBatchEditToSelected(PhotoEditSettings sourceSettings, bool includeOrientation)
        {
            var targetPhotos = _mediaItems
                .Where(x => x.IsSelected && x.IsEditableImage)
                .ToList();

            if (!_prefs.IsProUnlocked && targetPhotos.Count > PhotoEditorWindow.FreeMaxBatchEditFiles)
            {
                MessageBox.Show(
                    LanguageManager.Get("DlgBatchEditLimitMsg", PhotoEditorWindow.FreeMaxBatchEditFiles),
                    LanguageManager.Get("DlgBatchEditLimitTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            foreach (var photo in targetPhotos)
            {
                photo.EditSettings = sourceSettings.CopyToTarget(photo.EditSettings, includeOrientation);
            }

            _mediaView?.Refresh();
            UpdateSummaryStats();
            TxtLog.Text = LanguageManager.Get("LogBatchEditApplied", targetPhotos.Count);
        }

        private async void BtnEditSelectedPhoto_Click(object sender, RoutedEventArgs e)
        {
            var item = GridMedia.SelectedItem as CameraMediaItem
                       ?? _mediaItems.FirstOrDefault(x => x.IsSelected && x.IsEditableImage);

            if (item == null)
            {
                MessageBox.Show(
                    LanguageManager.Get("DlgSelectPhotoMsg"),
                    LanguageManager.Get("DlgSelectPhotoTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            await OpenPhotoEditorForItemAsync(item);
        }

        private async void BtnEditRowPhoto_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is CameraMediaItem item)
            {
                await OpenPhotoEditorForItemAsync(item);
            }
        }

        private async void GridMedia_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (GridMedia.SelectedItem is CameraMediaItem item && item.IsEditableImage)
            {
                await OpenPhotoEditorForItemAsync(item);
            }
        }

        // ==================== FILTER, SORTIR & SELECTION ====================

        private bool FilterMediaPredicate(object obj)
        {
            if (obj is not CameraMediaItem item) return false;

            string query = TxtSearchMedia.Text.Trim();
            if (!string.IsNullOrEmpty(query) && !item.FileName.Contains(query, StringComparison.OrdinalIgnoreCase))
                return false;

            return CmbFilterType.SelectedIndex switch
            {
                1 => item.MediaType == "Image",
                2 => item.MediaType == "Video",
                3 => item.HasPendingEdits,
                _ => true
            };
        }

        private void ApplySortOrder()
        {
            if (_mediaView == null) return;
            _mediaView.SortDescriptions.Clear();

            switch (CmbSortOrder.SelectedIndex)
            {
                case 0:
                    _mediaView.SortDescriptions.Add(new SortDescription(nameof(CameraMediaItem.FileName), ListSortDirection.Ascending));
                    break;
                case 1:
                    _mediaView.SortDescriptions.Add(new SortDescription(nameof(CameraMediaItem.FileName), ListSortDirection.Descending));
                    break;
                case 2:
                    _mediaView.SortDescriptions.Add(new SortDescription(nameof(CameraMediaItem.FileSizeBytes), ListSortDirection.Descending));
                    break;
                case 3:
                    _mediaView.SortDescriptions.Add(new SortDescription(nameof(CameraMediaItem.FileSizeBytes), ListSortDirection.Ascending));
                    break;
                case 4:
                    _mediaView.SortDescriptions.Add(new SortDescription(nameof(CameraMediaItem.Extension), ListSortDirection.Ascending));
                    break;
            }
        }

        private void CmbFilterType_SelectionChanged(object sender, SelectionChangedEventArgs e) => _mediaView?.Refresh();
        private void CmbSortOrder_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplySortOrder();
        private void TxtSearchMedia_TextChanged(object sender, TextChangedEventArgs e) => _mediaView?.Refresh();

        private void BtnSelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _mediaItems) item.IsSelected = true;
            UpdateSummaryStats();
        }

        private void BtnDeselectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _mediaItems) item.IsSelected = false;
            UpdateSummaryStats();
        }

        private void UpdateSummaryStats()
        {
            var selected = _mediaItems.Where(x => x.IsSelected).ToList();
            long totalBytes = selected.Sum(x => x.FileSizeBytes);
            double totalMb = totalBytes / (1024.0 * 1024.0);
            int editedCount = selected.Count(x => x.HasPendingEdits);

            string editSuffix = editedCount > 0 ? LanguageManager.Get("StatsEditedSuffix", editedCount) : "";
            TxtSummaryStats.Text = LanguageManager.Get("StatsSummaryFormat", selected.Count, _mediaItems.Count, totalMb, editSuffix);
        }

        private void UpdateFolderPreview()
        {
            if (!_isUiReady) return;
            string preview = _sorterService.BuildPreviewPath(
                TxtOutputDir.Text,
                ChkSeparateType.IsChecked == true,
                ChkGroupDate.IsChecked == true,
                ChkGroupModel.IsChecked == true,
                TxtCustomEventFolder.Text
            );
            TxtFolderPreview.Text = LanguageManager.Get("TargetPreviewPrefix", preview);
            SavePreferences();
        }

        private void SortRule_Changed(object sender, RoutedEventArgs e) => UpdateFolderPreview();
        private void TxtCustomEventFolder_TextChanged(object sender, TextChangedEventArgs e) => UpdateFolderPreview();

        private void BtnBrowseDir_Click(object sender, RoutedEventArgs e)
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = LanguageManager.Get("DlgPickOutputFolderDesc"),
                UseDescriptionForTitle = true,
                SelectedPath = TxtOutputDir.Text
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                TxtOutputDir.Text = dialog.SelectedPath;
                UpdateFolderPreview();
            }
        }

        private void BtnOpenOutputFolder_Click(object sender, RoutedEventArgs e)
        {
            string dir = TxtOutputDir.Text;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }

        // ==================== SETTINGS & FEEDBACK DIALOGS ====================

        private void BtnSettings_Click(object sender, RoutedEventArgs e)
        {
            var settingsWin = new SettingsWindow(_prefs) { Owner = this };
            if (settingsWin.ShowDialog() == true)
            {
                if (settingsWin.ResetRequested)
                {
                    _prefs = new AppUserPreferences
                    {
                        OutputDirectory = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                            "LensDrop"
                        )
                    };
                }
                else
                {
                    _prefs = settingsWin.WorkingPrefs;
                }

                ApplyPreferencesToUi();
                UpdateFolderPreview();
                SavePreferences();
                TxtLog.Text = LanguageManager.Get("LogSettingsUpdated");
            }
        }

        private void BtnFeedback_Click(object sender, RoutedEventArgs e)
        {
            var feedbackWin = new FeedbackWindow(_driveService.CurrentUser?.Email) { Owner = this };
            feedbackWin.ShowDialog();
        }

        // ==================== DRIVE QR & SHARE LINK ====================

        private async Task ShowDriveQrCodeAsync(string folderId)
        {
            try
            {
                TxtLog.Text = LanguageManager.Get("StatusGeneratingDriveLink");
                string shareUrl = await _driveService.MakeFolderShareableAndGetLinkAsync(folderId);
                Clipboard.SetText(shareUrl);

                var qrWin = new DriveQrWindow(shareUrl) { Owner = this };
                qrWin.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    LanguageManager.Get("DlgDriveLinkFailed", ex.Message),
                    LanguageManager.Get("DlgDriveQrTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private async void BtnShowDriveQr_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_lastDriveSortedFolderId))
            {
                await ShowDriveQrCodeAsync(_lastDriveSortedFolderId);
            }
        }

        private void BtnCancelProcess_Click(object sender, RoutedEventArgs e)
        {
            _transferCts?.Cancel();
        }

        // ==================== EXPORT, EDIT & UPLOAD PIPELINE ====================

        private async void BtnStartProcess_Click(object sender, RoutedEventArgs e)
        {
            if (CmbCameras.SelectedItem is not ICameraSource activeSource)
            {
                MessageBox.Show(
                    LanguageManager.Get("DlgNoSourceMsg"),
                    LanguageManager.Get("DlgNoSourceTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var selectedItems = _mediaItems.Where(x => x.IsSelected).ToList();
            if (selectedItems.Count == 0)
            {
                MessageBox.Show(
                    LanguageManager.Get("DlgNoFilesMsg"),
                    LanguageManager.Get("DlgNoFilesTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            // Validasi Batch Edit (maks 10 foto untuk Basic; unlimited untuk Pro)
            int editedCount = selectedItems.Count(x => x.HasPendingEdits && x.EditSettings != null);
            if (!_prefs.IsProUnlocked && editedCount > PhotoEditorWindow.FreeMaxBatchEditFiles)
            {
                MessageBox.Show(
                    LanguageManager.Get("DlgBatchEditLimitMsg", PhotoEditorWindow.FreeMaxBatchEditFiles),
                    LanguageManager.Get("DlgBatchEditLimitTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            bool uploadToDrive = ChkUploadDrive.IsChecked == true;
            if (uploadToDrive && !_driveService.IsAuthenticated)
            {
                var ask = MessageBox.Show(
                    LanguageManager.Get("DlgDriveLoginPromptMsg"),
                    LanguageManager.Get("DlgDriveLoginPromptTitle"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question
                );

                if (ask == MessageBoxResult.Yes)
                {
                    try
                    {
                        await _driveService.AuthenticateAsync("credentials.json");
                        SetGoogleProfileUi(true);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(LanguageManager.Get("DlgLoginFailed", ex.Message), LanguageManager.Get("DlgDriveLoginPromptTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }
                }
                else
                {
                    uploadToDrive = false;
                }
            }

            BtnStartProcess.IsEnabled = false;
            BtnRefreshCameras.IsEnabled = false;
            BtnSelectSourceFolder.IsEnabled = false;
            BtnCancelProcess.Visibility = Visibility.Visible;
            BtnShowDriveQr.Visibility = Visibility.Collapsed;
            _lastDriveSortedFolderId = null;

            _transferCts = new CancellationTokenSource();
            var token = _transferCts.Token;

            string sessionSig = TransferSessionManager.BuildSessionSignature(
                selectedItems.Select(x => $"{x.RemotePath}|{x.FileName}|{x.FileSizeBytes}")
            );
            var completedKeys = TransferSessionManager.GetCompletedIdsForSession(sessionSig);

            string stagingDir = Path.Combine(Path.GetTempPath(), "LensDrop_Staging");
            Directory.CreateDirectory(stagingDir);

            bool isLocalFolderMode = activeSource is LocalFolderSource;
            bool separateType = ChkSeparateType.IsChecked == true;
            bool groupDate = ChkGroupDate.IsChecked == true;
            bool groupModel = ChkGroupModel.IsChecked == true;
            bool renamePrefix = ChkRenameTimestamp.IsChecked == true;
            string customEventFolder = TxtCustomEventFolder.Text.Trim();
            string baseOutputDir = TxtOutputDir.Text;
            string driveRootFolder = string.IsNullOrWhiteSpace(TxtDriveRootFolder.Text) ? "LensDrop_Backup" : TxtDriveRootFolder.Text.Trim();

            int total = selectedItems.Count;
            int completed = 0;
            bool anyError = false;

            try
            {
                foreach (var item in selectedItems)
                {
                    if (token.IsCancellationRequested)
                    {
                        TxtLog.Text = LanguageManager.Get("LogTransferCancelled", completed, total);
                        break;
                    }

                    string itemKey = $"{item.RemotePath}|{item.FileName}|{item.FileSizeBytes}";

                    // Auto-resume: lewati item yang sudah selesai dari sesi sebelumnya
                    if (completedKeys.Contains(itemKey))
                    {
                        item.StatusCategory = "Done";
                        item.Status = LanguageManager.Get("StatusDoneLocal");
                        completed++;
                        double resumePct = (completed * 100.0) / total;
                        ProgressTotal.Value = resumePct;
                        TxtProgressPercent.Text = $"{resumePct:F0}%";
                        continue;
                    }

                    try
                    {
                        item.StatusCategory = "Processing";
                        item.Status = isLocalFolderMode
                            ? LanguageManager.Get("StatusPreparingLocal")
                            : LanguageManager.Get("StatusDownloadingCam");
                        TxtLog.Text = LanguageManager.Get("LogProcessingItem", completed + 1, total, item.FileName);

                        string workingFile;
                        if (!string.IsNullOrWhiteSpace(item.LocalCachedPath) && File.Exists(item.LocalCachedPath))
                        {
                            workingFile = Path.Combine(stagingDir, item.FileName);
                            File.Copy(item.LocalCachedPath, workingFile, overwrite: true);
                        }
                        else
                        {
                            workingFile = await activeSource.DownloadFileAsync(item, stagingDir);
                        }

                        if (item.HasPendingEdits && item.EditSettings != null)
                        {
                            item.Status = LanguageManager.Get("StatusApplyingEdits");
                            TxtLog.Text = LanguageManager.Get("LogRenderingEdits", completed + 1, total, item.FileName);
                            string editedTemp = Path.Combine(stagingDir, $"edited_{item.FileName}");
                            await Task.Run(() => _photoEditorService.ApplyEditsToFile(workingFile, editedTemp, item.EditSettings), token);
                            File.Copy(editedTemp, workingFile, overwrite: true);
                            File.Delete(editedTemp);
                        }

                        item.Status = LanguageManager.Get("StatusSortingLocal");
                        var sortResult = _sorterService.SortFile(
                            workingFile,
                            baseOutputDir,
                            item.MediaType,
                            separateType,
                            groupDate,
                            groupModel,
                            customEventFolder,
                            renamePrefix
                        );

                        if (isLocalFolderMode && !_prefs.CopyLocalFolderFiles && File.Exists(item.RemotePath) &&
                            !string.Equals(item.RemotePath, sortResult.LocalSortedPath, StringComparison.OrdinalIgnoreCase))
                        {
                            try { File.Delete(item.RemotePath); } catch { }
                        }

                        if (uploadToDrive && _driveService.IsAuthenticated)
                        {
                            item.Status = LanguageManager.Get("StatusUploadingDrive");
                            string driveFolderId = await _driveService.EnsureFolderHierarchyAsync(driveRootFolder, sortResult.RelativeFolderHierarchy);
                            _lastDriveSortedFolderId = driveFolderId;
                            await _driveService.UploadFileAsync(sortResult.LocalSortedPath, driveFolderId, pct =>
                            {
                                Dispatcher.Invoke(() =>
                                {
                                    item.Status = LanguageManager.Get("StatusUploadingDrivePct", pct);
                                    TxtLog.Text = LanguageManager.Get("LogUploadingItem", completed + 1, total, item.FileName, pct);
                                });
                            });
                            item.Status = LanguageManager.Get("StatusDoneSynced");
                        }
                        else
                        {
                            item.Status = LanguageManager.Get("StatusDoneLocal");
                        }

                        item.StatusCategory = "Done";
                        TransferSessionManager.MarkItemCompleted(sessionSig, itemKey);
                    }
                    catch (Exception ex)
                    {
                        anyError = true;
                        item.StatusCategory = "Error";
                        item.Status = LanguageManager.Get("StatusFailedFormat", ex.Message);
                    }

                    completed++;
                    double overallPct = (completed * 100.0) / total;
                    ProgressTotal.Value = overallPct;
                    TxtProgressPercent.Text = $"{overallPct:F0}%";
                }

                if (!token.IsCancellationRequested && !anyError && completed == total)
                {
                    TransferSessionManager.ClearSession();
                    TxtLog.Text = LanguageManager.Get("LogBatchFinished", completed, total, baseOutputDir);
                }

                if (!string.IsNullOrWhiteSpace(_lastDriveSortedFolderId))
                {
                    BtnShowDriveQr.Visibility = Visibility.Visible;
                    if (!token.IsCancellationRequested)
                    {
                        var askQr = MessageBox.Show(
                            LanguageManager.Get("DlgDriveUploadDoneMsg", completed),
                            LanguageManager.Get("DlgDriveUploadDoneTitle"),
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Information);

                        if (askQr == MessageBoxResult.Yes)
                        {
                            await ShowDriveQrCodeAsync(_lastDriveSortedFolderId);
                        }
                    }
                }
            }
            finally
            {
                _transferCts?.Dispose();
                _transferCts = null;
                BtnCancelProcess.Visibility = Visibility.Collapsed;
                BtnStartProcess.IsEnabled = true;
                BtnRefreshCameras.IsEnabled = true;
                BtnSelectSourceFolder.IsEnabled = true;
            }
        }

        private async void BtnBrowseDriveFolder_Click(object sender, RoutedEventArgs e)
        {
            if (!_driveService.IsAuthenticated)
            {
                try
                {
                    await _driveService.AuthenticateAsync("credentials.json");
                    SetGoogleProfileUi(true);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(LanguageManager.Get("DlgPleaseLoginFirst", ex.Message), LanguageManager.Get("BtnLoginGoogle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            var picker = new DriveFolderPickerWindow(_driveService) { Owner = this };
            if (picker.ShowDialog() == true)
            {
                TxtDriveRootFolder.Text = picker.SelectedFolderPath;
                SavePreferences();
                string label = string.IsNullOrWhiteSpace(picker.SelectedFolderPath)
                    ? LanguageManager.Get("DriveRootLabel")
                    : picker.SelectedFolderPath;
                TxtLog.Text = LanguageManager.Get("LogDriveFolderSet", label);
            }
        }

        private void TxtDriveRootFolder_TextChanged(object sender, TextChangedEventArgs e) => SavePreferences();
    }
}
