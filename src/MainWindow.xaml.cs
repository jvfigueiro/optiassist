using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Threading;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Windows.Input;
using System.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using OptiAssist.Platform;
using OptiAssist.Debloater;

namespace OptiAssist
{
    public partial class MainWindow : Window, IOptiAssistHost
    {
        private AppSettings _settings;
        private HardwareSummary _hardware;
        private ObservableCollection<AddonEntry> _addons;
        private List<CustomShortcutItem> _customShortcuts = new List<CustomShortcutItem>();
        private WindowsToolsTabsController _windowsToolsController;
        private bool _isRefreshingHardwareBg = false;
        private bool _isLoadingSettings = false;
        private System.Windows.Threading.DispatcherTimer _sidebarHoverTimer;

        public MainWindow()
        {
            FluentIcons.RegisterGlobalVisualTreeHooks();
            InitializeComponent();
            Loaded += MainWindow_Loaded;
            StateChanged += MainWindow_StateChanged;
            if (btnToggleSidebar != null)
            {
                btnToggleSidebar.MouseEnter += BtnToggleSidebar_MouseEnter;
                btnToggleSidebar.MouseLeave += BtnToggleSidebar_MouseLeave;
            }
        }

        [DllImport("dwmapi.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int pvAttribute, int cbAttribute);

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                int preference = 2; // DWMWCP_ROUND (Windows 11 subtle rounded corners)
                DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref preference, sizeof(int));
                ModernChromeHelper.ApplyTaskbarIcon(this, hwnd);
                ModernChromeHelper.AttachMaxWorkAreaHook(hwnd);
            }
            catch { }
        }

        private void MainWindow_StateChanged(object sender, EventArgs e)
        {
            if (windowOuterBorder != null)
            {
                if (WindowState == WindowState.Maximized)
                {
                    windowOuterBorder.BorderThickness = new Thickness(0);
                    windowOuterBorder.CornerRadius = new CornerRadius(0);
                    windowOuterBorder.Padding = new Thickness(0);
                }
                else
                {
                    windowOuterBorder.BorderThickness = new Thickness(1);
                    windowOuterBorder.CornerRadius = new CornerRadius(8);
                    windowOuterBorder.Padding = new Thickness(0);
                }
            }
            if (btnMaximizeWindow != null)
            {
                btnMaximizeWindow.Content = (WindowState == WindowState.Maximized) ? "❐" : "□";
            }
        }

        private void BtnMinimizeWindow_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void BtnMaximizeWindow_Click(object sender, RoutedEventArgs e)
        {
            WindowState = (WindowState == WindowState.Maximized) ? WindowState.Normal : WindowState.Maximized;
        }

        private void BtnCloseWindow_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            LoadApplicationSettings();

            bool skipWizardForPortableArg = (App.CurrentStartupArgs != null && App.CurrentStartupArgs.Portable);
            if (!skipWizardForPortableArg &&
                _settings != null &&
                (string.Equals(_settings.FreshStart, "true", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(_settings.FreshStart)))
            {
                bool completed = AppDeploymentHelper.ShowWelcomeWizard(this, _settings, Log);
                if (!completed)
                {
                    Application.Current.Shutdown();
                    return;
                }
                LoadApplicationSettings();
            }
            else if (skipWizardForPortableArg)
            {
                Log("[STARTUP] Launched with --portable CLI argument; skipping first-run wizard.");
            }

            LoadAppLogo();
            EnsureRequiredFolders();
            UpdateDeploymentButtonsUI();
            ReloadAddonsList();
            _customShortcuts = CustomShortcutsHelper.Load();
            RenderCommonTasks();

            if (_settings != null && _settings.AutoRefreshHardware)
            {
                RefreshHardwareAsync();
            }

            if (App.CurrentStartupArgs != null && !string.IsNullOrEmpty(App.CurrentStartupArgs.InitialTab))
            {
                ApplyStartupInitialTab(App.CurrentStartupArgs.InitialTab);
            }

            FluentIcons.UpgradeVisualTree(this);
        }

        private void ApplyStartupInitialTab(string initialTab)
        {
            if (string.IsNullOrWhiteSpace(initialTab)) return;
            string t = initialTab.Trim().ToLowerInvariant();
            if (t == "tools" || t == "admin") NavigateToWindowsToolsTab(WinToolsTab_Admin);
            else if (t == "security" || t == "defender") NavigateToWindowsToolsTab(WinToolsTab_Security);
            else if (t == "compat" || t == "compatibility") NavigateToWindowsToolsTab(WinToolsTab_Compat);
            else if (t == "optiboost" || t == "debloater") NavigateToWindowsToolsTab(WinToolsTab_OptiBoost);
            else if (t == "toolbox") NavigateToAddon("toolbox");
            else if (t == "cleaner" || t == "system-cleaner") NavigateToAddon("system-cleaner");
            else if (t == "apps" || t == "app-manager") NavigateToAddon("app-manager");
            else if (t == "startup" || t == "startup-manager") NavigateToAddon("startup-manager");
            else if (t == "pcassist" || t == "hardware-monitor") NavigateToAddon("pc-assist");
            else if (t == "report" || t == "maintenance-report") NavigateToAddon("maintenance-report");
        }

        private void EnsureRequiredFolders()
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string configDir = Path.Combine(baseDir, "Config");
                if (!Directory.Exists(configDir)) Directory.CreateDirectory(configDir);

                // In Portable Mode (not installed on PC and not running ephemerally from PowerShell), automatically ensure Installers & Maintenance exist
                if (IsPortableMode && !IsPowerShellMode)
                {
                    string instDir = Path.Combine(baseDir, "Installers");
                    string maintDir = Path.Combine(baseDir, "Maintenance");
                    if (!Directory.Exists(instDir)) Directory.CreateDirectory(instDir);
                    if (!Directory.Exists(maintDir)) Directory.CreateDirectory(maintDir);
                }
            }
            catch { }
        }

        private void UpdateStatusBadge(TextBlock tb, string value)
        {
            if (string.IsNullOrWhiteSpace(value) ||
                value.IndexOf("Detecting", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf("Detectando", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                tb.Text = LocalizationHelper.Get("Status_Unknown", "Unknown");
                tb.Foreground = (SolidColorBrush)FindResource("BrushTextSecondary");
                return;
            }

            if (value == "Indisponível/não suportado" ||
                value.IndexOf("Unavailable", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf("Not supported", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf("Not present", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                tb.Text = LocalizationHelper.Get("Status_NotSupported", "Unavailable/Not supported");
                tb.Foreground = (SolidColorBrush)FindResource("BrushTextSecondary");
                return;
            }

            if (value.StartsWith("Ativo", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("Active", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("Enabled", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("Protected", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("Encrypted", StringComparison.OrdinalIgnoreCase))
            {
                string extra = "";
                int parenIdx = value.IndexOf('(');
                if (parenIdx >= 0) extra = " " + value.Substring(parenIdx);
                tb.Text = LocalizationHelper.Get("Status_Active", "Active") + extra;
                tb.Foreground = (SolidColorBrush)FindResource("BrushSuccess");
            }
            else if (value.StartsWith("Partial", StringComparison.OrdinalIgnoreCase) ||
                     value.StartsWith("Parcial", StringComparison.OrdinalIgnoreCase))
            {
                tb.Text = LocalizationHelper.Get("Status_Partial", "Partial");
                tb.Foreground = (SolidColorBrush)FindResource("BrushWarning");
            }
            else if (value.StartsWith("Inativo", StringComparison.OrdinalIgnoreCase) ||
                     value.StartsWith("Inactive", StringComparison.OrdinalIgnoreCase) ||
                     value.StartsWith("Disabled", StringComparison.OrdinalIgnoreCase) ||
                     value.StartsWith("Suspended", StringComparison.OrdinalIgnoreCase) ||
                     value.StartsWith("Off", StringComparison.OrdinalIgnoreCase))
            {
                tb.Text = LocalizationHelper.Get("Status_Inactive", "Inactive");
                tb.Foreground = (SolidColorBrush)FindResource("BrushDanger");
            }
            else if (value.StartsWith("Disponível", StringComparison.OrdinalIgnoreCase) ||
                     value.StartsWith("Available", StringComparison.OrdinalIgnoreCase) ||
                     value.StartsWith("Ready", StringComparison.OrdinalIgnoreCase))
            {
                string extra = "";
                int parenIdx = value.IndexOf('(');
                if (parenIdx >= 0) extra = " " + value.Substring(parenIdx);
                tb.Text = LocalizationHelper.Get("Status_Available", "Available") + extra;
                tb.Foreground = (SolidColorBrush)FindResource("BrushSuccess");
            }
            else
            {
                tb.Text = value;
                tb.Foreground = (SolidColorBrush)FindResource("BrushTextSecondary");
            }
        }

        #region TAB NAVIGATION
        private void BtnToggleSidebar_MouseEnter(object sender, MouseEventArgs e)
        {
            if (borderSidebar == null || colSidebar == null) return;
            if (borderSidebar.Visibility == Visibility.Collapsed || colSidebar.Width.Value == 0)
            {
                if (_sidebarHoverTimer == null)
                {
                    _sidebarHoverTimer = new System.Windows.Threading.DispatcherTimer();
                    _sidebarHoverTimer.Interval = TimeSpan.FromMilliseconds(700);
                    _sidebarHoverTimer.Tick += (s, args) =>
                    {
                        _sidebarHoverTimer.Stop();
                        if (btnToggleSidebar != null && btnToggleSidebar.IsMouseOver &&
                            (borderSidebar.Visibility == Visibility.Collapsed || colSidebar.Width.Value == 0))
                        {
                            colSidebar.Width = new GridLength(200);
                            borderSidebar.Visibility = Visibility.Visible;
                        }
                    };
                }
                else
                {
                    _sidebarHoverTimer.Stop();
                    _sidebarHoverTimer.Interval = TimeSpan.FromMilliseconds(700);
                }
                _sidebarHoverTimer.Start();
            }
        }

        private void BtnToggleSidebar_MouseLeave(object sender, MouseEventArgs e)
        {
            if (_sidebarHoverTimer != null)
            {
                _sidebarHoverTimer.Stop();
            }
        }

        private void BtnToggleSidebar_Click(object sender, RoutedEventArgs e)
        {
            if (_sidebarHoverTimer != null) _sidebarHoverTimer.Stop();
            if (borderSidebar == null || colSidebar == null) return;
            if (borderSidebar.Visibility == Visibility.Visible)
            {
                borderSidebar.Visibility = Visibility.Collapsed;
                colSidebar.Width = new GridLength(0);
            }
            else
            {
                colSidebar.Width = new GridLength(200);
                borderSidebar.Visibility = Visibility.Visible;
            }
        }

        private RadioButton _lastActiveNavButton;

        private void NavButton_Click(object sender, RoutedEventArgs e)
        {
            RadioButton rb = sender as RadioButton;
            if (rb == null) return;

            // Clicking Terminal opens the native Windows Terminal / PowerShell / cmd log viewer without leaving the current tab
            if (rb == rbNavTerminal)
            {
                OpenExternalLogWindow();
                if (_lastActiveNavButton != null && _lastActiveNavButton != rbNavTerminal)
                {
                    _lastActiveNavButton.IsChecked = true;
                }
                else if (rbNavDashboard != null)
                {
                    rbNavDashboard.IsChecked = true;
                }
                return;
            }

            _lastActiveNavButton = rb;

            // Hide all panels
            scrollViewerContent.Visibility = Visibility.Collapsed;
            panelDashboard.Visibility = Visibility.Collapsed;
            panelShortcuts.Visibility = Visibility.Collapsed;
            panelAddonHost.Visibility = Visibility.Collapsed;
            panelTerminal.Visibility = Visibility.Collapsed;
            panelSettings.Visibility = Visibility.Collapsed;
            panelAbout.Visibility = Visibility.Collapsed;

            // Display corresponding panel
            if (rb == rbNavDashboard)
            {
                scrollViewerContent.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                scrollViewerContent.Visibility = Visibility.Visible;
                panelDashboard.Visibility = Visibility.Visible;
                RefreshHardwareBackground();
            }
            else if (rb == rbNavShortcuts)
            {
                scrollViewerContent.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                scrollViewerContent.Visibility = Visibility.Visible;
                panelShortcuts.Visibility = Visibility.Visible;
            }
            else if (rb == rbNavSettings)
            {
                scrollViewerContent.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                scrollViewerContent.Visibility = Visibility.Visible;
                panelSettings.Visibility = Visibility.Visible;
            }
            else if (rb == rbNavAbout)
            {
                scrollViewerContent.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                scrollViewerContent.Visibility = Visibility.Visible;
                panelAbout.Visibility = Visibility.Visible;
            }
            else if (rb.Tag is AddonEntry)
            {
                AddonEntry entry = (AddonEntry)rb.Tag;
                if (string.Equals(entry.Id, "system-cleaner", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(entry.Id, "toolbox", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(entry.Id, "hardware-monitor", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(entry.Id, "app-manager", StringComparison.OrdinalIgnoreCase))
                {
                    scrollViewerContent.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                }
                else
                {
                    scrollViewerContent.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                }

                scrollViewerContent.Visibility = Visibility.Visible;
                panelAddonHost.Visibility = Visibility.Visible;
                panelAddonHost.Children.Clear();

                if (!entry.IsInitialized)
                {
                    if (txtAddonLoadingTitle != null)
                    {
                        txtAddonLoadingTitle.Text = string.Format("⏳ {0}...", entry.Name);
                    }
                    if (pnlAddonLoadingOverlay != null)
                    {
                        pnlAddonLoadingOverlay.Visibility = Visibility.Visible;
                    }

                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
                    {
                        try
                        {
                            UIElement view = entry.GetOrCreateView();
                            if (view != null && panelAddonHost.Visibility == Visibility.Visible)
                            {
                                panelAddonHost.Children.Clear();
                                panelAddonHost.Children.Add(view);
                                FluentIcons.UpgradeVisualTree(view);
                            }
                        }
                        finally
                        {
                            if (pnlAddonLoadingOverlay != null)
                            {
                                pnlAddonLoadingOverlay.Visibility = Visibility.Collapsed;
                            }
                        }
                    }));
                }
                else
                {
                    UIElement view = entry.GetOrCreateView();
                    if (view != null)
                    {
                        panelAddonHost.Children.Add(view);
                        FluentIcons.UpgradeVisualTree(view);
                    }
                }
            }
        }
        #endregion

        #region CONSOLE & TERMINAL LOGGING
        private LogWindow _externalLogWindow;
        private Process _externalTerminalProc;
        private string _sessionLogFilePath;
        private readonly object _logFileLock = new object();

        private string EnsureSessionLogFile()
        {
            lock (_logFileLock)
            {
                if (string.IsNullOrEmpty(_sessionLogFilePath))
                {
                    int pid = 0;
                    try { pid = Process.GetCurrentProcess().Id; } catch { }
                    _sessionLogFilePath = Path.Combine(Path.GetTempPath(), string.Format("OptiAssist_Terminal_{0}.log", pid));
                }
                if (!File.Exists(_sessionLogFilePath))
                {
                    try
                    {
                        string existing = (txtConsoleLog != null && !string.IsNullOrEmpty(txtConsoleLog.Text))
                            ? txtConsoleLog.Text
                            : string.Format("[{0:HH:mm:ss}] OptiAssist Terminal Session Started{1}", DateTime.Now, Environment.NewLine);
                        File.WriteAllText(_sessionLogFilePath, existing, Encoding.UTF8);
                    }
                    catch { }
                }
                return _sessionLogFilePath;
            }
        }

        public void OpenExternalLogWindow()
        {
            try
            {
                string logPath = EnsureSessionLogFile();

                // Write a dedicated .ps1 script file so wt.exe arguments never contain semicolons
                // (Windows Terminal treats ';' on its command line as a new-tab delimiter).
                int pid = 0;
                try { pid = Process.GetCurrentProcess().Id; } catch { }
                string scriptPath = Path.Combine(Path.GetTempPath(), string.Format("OptiAssist_Terminal_{0}.ps1", pid));
                string escapedLog = logPath.Replace("'", "''");
                StringBuilder ps = new StringBuilder();
                ps.AppendLine("$Host.UI.RawUI.WindowTitle = 'OptiAssist Terminal'");
                ps.AppendLine("Write-Host '=== OptiAssist Live Terminal ===' -ForegroundColor Cyan");
                ps.AppendLine(string.Format("Write-Host 'Log: {0}' -ForegroundColor DarkGray", escapedLog));
                ps.AppendLine("Write-Host ''");
                ps.AppendLine(string.Format("Get-Content -LiteralPath '{0}' -Wait -Encoding UTF8", escapedLog));
                File.WriteAllText(scriptPath, ps.ToString(), new UTF8Encoding(true));

                string wtPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"Microsoft\WindowsApps\wt.exe");

                if (File.Exists(wtPath))
                {
                    ProcessStartInfo wtPsi = new ProcessStartInfo()
                    {
                        FileName = wtPath,
                        Arguments = string.Format("--title \"OptiAssist Terminal\" powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File \"{0}\"", scriptPath),
                        UseShellExecute = true
                    };
                    _externalTerminalProc = Process.Start(wtPsi);
                    return;
                }

                try
                {
                    ProcessStartInfo psPsi = new ProcessStartInfo()
                    {
                        FileName = "powershell.exe",
                        Arguments = string.Format("-NoLogo -NoProfile -ExecutionPolicy Bypass -File \"{0}\"", scriptPath),
                        UseShellExecute = true
                    };
                    _externalTerminalProc = Process.Start(psPsi);
                    return;
                }
                catch { }

                ProcessStartInfo cmdPsi = new ProcessStartInfo()
                {
                    FileName = "cmd.exe",
                    Arguments = string.Format("/k title OptiAssist Terminal & type \"{0}\"", logPath),
                    UseShellExecute = true
                };
                _externalTerminalProc = Process.Start(cmdPsi);
            }
            catch (Exception ex)
            {
                OptiDialog.Show("Could not open Windows Terminal: " + ex.Message, "OptiAssist - Terminal", MessageBoxButton.OK, MessageBoxImage.Warning, this);
            }
        }

        public void OpenLogWindow()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(new Action(OpenLogWindow));
                return;
            }
            OpenExternalLogWindow();
        }

        public void OnExternalLogWindowClosed()
        {
            _externalLogWindow = null;
        }

        public void ClearMainLogConsole()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(new Action(ClearMainLogConsole));
                return;
            }
            if (txtConsoleLog != null)
            {
                txtConsoleLog.Clear();
            }
            try
            {
                lock (_logFileLock)
                {
                    if (!string.IsNullOrEmpty(_sessionLogFilePath) && File.Exists(_sessionLogFilePath))
                    {
                        File.WriteAllText(_sessionLogFilePath, "", Encoding.UTF8);
                    }
                }
            }
            catch { }
        }

        private void BtnPopoutLog_Click(object sender, RoutedEventArgs e)
        {
            OpenExternalLogWindow();
        }

        public void Log(string message)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(new Action(() => Log(message)));
                return;
            }

            if (txtConsoleLog != null)
            {
                txtConsoleLog.AppendText(message + Environment.NewLine);
                txtConsoleLog.CaretIndex = txtConsoleLog.Text.Length;
                txtConsoleLog.ScrollToEnd();
            }

            try
            {
                string logPath = EnsureSessionLogFile();
                lock (_logFileLock)
                {
                    File.AppendAllText(logPath, message + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }

            try { Console.WriteLine(message); } catch { }

            if (_externalLogWindow != null)
            {
                _externalLogWindow.AppendLog(message);
            }
        }

        private void BtnClearLog_Click(object sender, RoutedEventArgs e)
        {
            txtConsoleLog.Clear();
            if (_externalLogWindow != null)
            {
                _externalLogWindow.ClearLog();
            }
        }

        private void BtnCopyLog_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(txtConsoleLog.Text))
            {
                Clipboard.SetText(txtConsoleLog.Text);
                OptiDialog.Show(LocalizationHelper.Get("Msg_LogCopied", "Console log copied to clipboard!"), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void BtnSaveLog_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(txtConsoleLog.Text))
            {
                OptiDialog.Show(LocalizationHelper.Get("Msg_LogEmpty", "The terminal log is currently empty."), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                Microsoft.Win32.SaveFileDialog sfd = new Microsoft.Win32.SaveFileDialog();
                sfd.Filter = "Text File (*.txt)|*.txt|All Files (*.*)|*.*";
                sfd.FileName = string.Format("OptiAssist_Log_{0:yyyyMMdd_HHmmss}.txt", DateTime.Now);
                if (sfd.ShowDialog() == true)
                {
                    System.IO.File.WriteAllText(sfd.FileName, txtConsoleLog.Text, System.Text.Encoding.UTF8);
                    OptiDialog.Show(string.Format(LocalizationHelper.Get("Msg_LogSaved", "Log successfully saved to:\n{0}"), sfd.FileName), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Information);
                    Log("[SAVED] Log exported to: " + sfd.FileName);
                }
            }
            catch (Exception ex)
            {
                OptiDialog.Show(string.Format(LocalizationHelper.Get("Msg_LogSaveError", "Failed to save log: {0}"), ex.Message), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        #endregion

        #region LOAD CONFIGURATION & APPLICATIONS
        private void LoadApplicationSettings()
        {
            _isLoadingSettings = true;
            try
            {
                _settings = SettingsHelper.Load();

                if (txtSettingStore != null) txtSettingStore.Text = _settings.CustomerName;
                if (chkSettingWinget != null) chkSettingWinget.IsChecked = _settings.EnableWingetFallback;
                if (chkSettingAutoRefresh != null) chkSettingAutoRefresh.IsChecked = _settings.AutoRefreshHardware;
                if (chkSettingExternalLogs != null) chkSettingExternalLogs.IsChecked = _settings.OpenExternalLogsByDefault;
                if (chkSettingAlwaysOnTop != null) chkSettingAlwaysOnTop.IsChecked = _settings.AlwaysOnTop;
                this.Topmost = _settings.AlwaysOnTop;

                string currentLang = (App.CurrentStartupArgs != null && !string.IsNullOrEmpty(App.CurrentStartupArgs.LanguageOverride))
                    ? LocalizationHelper.ResolveEffectiveLanguage(App.CurrentStartupArgs.LanguageOverride)
                    : LocalizationHelper.ResolveEffectiveLanguage(_settings.Language);
                ApplyLanguage(currentLang);

                UpdateServiceProviderUI();
                LoadAppLogo();
                UpdateDeploymentButtonsUI();

                // Load and apply custom accent and button color
                string accent = string.IsNullOrEmpty(_settings.AccentColor) ? "#0EA5E9" : _settings.AccentColor;
                txtSettingAccentColor.Text = accent;
                ApplyThemeAccentColor(accent);

                // Load and apply theme ('auto' detects Windows app theme; CLI --dark/--light overrides for session)
                string effectiveTheme = (App.CurrentStartupArgs != null && !string.IsNullOrEmpty(App.CurrentStartupArgs.ThemeOverride))
                    ? App.CurrentStartupArgs.ThemeOverride
                    : _settings.Theme;
                ApplyTheme(SettingsHelper.ResolveEffectiveTheme(effectiveTheme));
            }
            finally
            {
                _isLoadingSettings = false;
            }
        }

        private void UpdateServiceProviderUI()
        {
            if (_settings == null) return;

            // Update top bar application branding
            bool hasCustomName = false;
            if (lblAppTitle != null)
            {
                string customName = _settings.CustomerName;
                if (txtSettingStore != null && !string.IsNullOrWhiteSpace(txtSettingStore.Text))
                {
                    customName = txtSettingStore.Text.Trim();
                }

                if (!string.IsNullOrWhiteSpace(customName) && customName != "N/A" && !customName.Equals("OptiAssist", StringComparison.OrdinalIgnoreCase))
                {
                    lblAppTitle.Text = customName;
                    hasCustomName = true;
                }
                else
                {
                    lblAppTitle.Text = "OptiAssist";
                }
            }

            // Sidebar footer brand label appears only when a custom application name is configured
            if (lblFooterStoreName != null)
            {
                lblFooterStoreName.Text = "OptiAssist";
                lblFooterStoreName.Visibility = hasCustomName ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        #endregion

        #region OVERVIEW (DASHBOARD)
        private System.Windows.Threading.DispatcherTimer _hardwareDetectTimeoutTimer;

        private void ApplyHardwareDetectionUnknownFallback()
        {
            string unknown = LocalizationHelper.Get("Status_Unknown", "Unknown");
            if (lblHeaderDevice != null) lblHeaderDevice.Text = unknown;
            if (lblHeaderCpu != null) lblHeaderCpu.Text = unknown;
            if (lblHeaderRam != null) lblHeaderRam.Text = unknown;

            if (lblOsTitle != null) lblOsTitle.Text = unknown;
            if (lblOsDetails != null) lblOsDetails.Text = unknown;
            if (lblOsInstallDate != null) lblOsInstallDate.Text = LocalizationHelper.Get("Label_OsInstallDate", "Install Date: ") + unknown;
            if (lblOsActivation != null) lblOsActivation.Text = LocalizationHelper.Get("Label_OsActivation", "Activation: ") + unknown;
            if (lblMachineName != null) lblMachineName.Text = unknown;

            if (lblCpuTag != null) lblCpuTag.Text = LocalizationHelper.Get("Label_Processor", "Processor: ");
            if (lblCpuDetails != null) lblCpuDetails.Text = unknown;
            if (lblRamTag != null) lblRamTag.Text = LocalizationHelper.Get("Label_Ram", "RAM Memory: ");
            if (lblRamDetails != null) lblRamDetails.Text = unknown;
            if (lblGpuTag != null) lblGpuTag.Text = LocalizationHelper.Get("Label_Gpu", "Graphics Card: ");
            if (lblGpuDetails != null) lblGpuDetails.Text = unknown;
            if (lblMotherboardTag != null) lblMotherboardTag.Text = LocalizationHelper.Get("Label_Motherboard", "Motherboard: ");
            if (lblMotherboard != null) lblMotherboard.Text = unknown;
            if (lblBiosTag != null) lblBiosTag.Text = LocalizationHelper.Get("Label_Bios", "BIOS: ");
            if (lblBiosInfo != null) lblBiosInfo.Text = unknown;
            if (lblDiskDetails != null) lblDiskDetails.Text = unknown;
            if (lblSerialNumber != null) lblSerialNumber.Text = unknown;

            if (txtBitLockerStatus != null) txtBitLockerStatus.Text = unknown;
            if (txtDefenderStatus != null) txtDefenderStatus.Text = unknown;
            if (txtTpmStatus != null) txtTpmStatus.Text = unknown;
            if (txtSecureBootStatus != null) txtSecureBootStatus.Text = unknown;
            if (txtFirmwareStatus != null) txtFirmwareStatus.Text = unknown;
        }

        private void RefreshHardwareAsync()
        {
            lblHeaderDevice.Text = LocalizationHelper.Get("Status_Detecting", "Detecting...");
            lblHeaderCpu.Text = LocalizationHelper.Get("Status_Detecting", "Detecting processor...");
            lblHeaderRam.Text = LocalizationHelper.Get("Status_Detecting", "Detecting RAM...");
            if (txtHealthHeadline != null)
            {
                txtHealthHeadline.Text = LocalizationHelper.Get("Dashboard_Analyzing", "Analyzing system health...");
            }

            lblOsTitle.Text = LocalizationHelper.Get("Status_Detecting", "Querying system info and WMI...");
            if (lblOsInstallDate != null) lblOsInstallDate.Text = LocalizationHelper.Get("Label_OsInstallDate", "Install Date: ") + LocalizationHelper.Get("Status_Detecting", "Detecting...");
            if (lblOsActivation != null) lblOsActivation.Text = LocalizationHelper.Get("Label_OsActivation", "Activation: ") + LocalizationHelper.Get("Status_Detecting", "Detecting...");
            if (lblCpuTag != null) lblCpuTag.Text = LocalizationHelper.Get("Label_Processor", "Processor: ");
            lblCpuDetails.Text = LocalizationHelper.Get("Status_Detecting", "Detecting...");
            if (lblRamTag != null) lblRamTag.Text = LocalizationHelper.Get("Label_Ram", "RAM Memory: ");
            lblRamDetails.Text = LocalizationHelper.Get("Status_Detecting", "Detecting...");
            if (lblGpuTag != null) lblGpuTag.Text = LocalizationHelper.Get("Label_Gpu", "Graphics Card: ");
            lblGpuDetails.Text = LocalizationHelper.Get("Status_Detecting", "Detecting...");
            if (lblMotherboardTag != null) lblMotherboardTag.Text = LocalizationHelper.Get("Label_Motherboard", "Motherboard: ");
            lblMotherboard.Text = LocalizationHelper.Get("Status_Detecting", "Detecting...");
            if (lblBiosTag != null) lblBiosTag.Text = LocalizationHelper.Get("Label_Bios", "BIOS: ");
            lblBiosInfo.Text = LocalizationHelper.Get("Status_Detecting", "Detecting...");
            lblDiskDetails.Text = LocalizationHelper.Get("Status_Detecting", "Detecting...");
            lblSerialNumber.Text = "...";

            txtBitLockerStatus.Text = LocalizationHelper.Get("Status_Detecting", "Checking...");
            txtBitLockerStatus.Foreground = (SolidColorBrush)FindResource("BrushWarning");
            if (txtDefenderStatus != null)
            {
                txtDefenderStatus.Text = LocalizationHelper.Get("Status_Detecting", "Checking...");
                txtDefenderStatus.Foreground = (SolidColorBrush)FindResource("BrushWarning");
            }
            txtTpmStatus.Text = LocalizationHelper.Get("Status_Detecting", "Checking...");
            txtTpmStatus.Foreground = (SolidColorBrush)FindResource("BrushWarning");
            txtSecureBootStatus.Text = LocalizationHelper.Get("Status_Detecting", "Checking...");
            txtSecureBootStatus.Foreground = (SolidColorBrush)FindResource("BrushWarning");
            if (txtFirmwareStatus != null)
            {
                txtFirmwareStatus.Text = LocalizationHelper.Get("Status_Detecting", "Checking...");
                txtFirmwareStatus.Foreground = (SolidColorBrush)FindResource("BrushWarning");
            }

            _isRefreshingHardwareBg = true;
            if (_hardwareDetectTimeoutTimer != null) _hardwareDetectTimeoutTimer.Stop();
            _hardwareDetectTimeoutTimer = new System.Windows.Threading.DispatcherTimer();
            _hardwareDetectTimeoutTimer.Interval = TimeSpan.FromSeconds(30);
            _hardwareDetectTimeoutTimer.Tick += (ts, te) =>
            {
                _hardwareDetectTimeoutTimer.Stop();
                if (_isRefreshingHardwareBg)
                {
                    ApplyHardwareDetectionUnknownFallback();
                }
            };
            _hardwareDetectTimeoutTimer.Start();

            ThreadPool.QueueUserWorkItem(state =>
            {
                try
                {
                    HardwareSummary info = SystemInfoHelper.GetSystemInfo();
                    _hardware = info;

                    Dispatcher.Invoke(new Action(() =>
                    {
                        UpdateHardwareDisplay(info);
                        Log(string.Format("[INFO] Hardware updated. Serial: {0} | Motherboard: {1}", info.SerialNumber, info.Motherboard));
                    }));
                }
                finally
                {
                    _isRefreshingHardwareBg = false;
                }
            });
        }

        private void RefreshHardwareBackground()
        {
            if (_isRefreshingHardwareBg) return;
            if (_hardware == null)
            {
                RefreshHardwareAsync();
                return;
            }

            _isRefreshingHardwareBg = true;
            if (_hardwareDetectTimeoutTimer != null) _hardwareDetectTimeoutTimer.Stop();
            _hardwareDetectTimeoutTimer = new System.Windows.Threading.DispatcherTimer();
            _hardwareDetectTimeoutTimer.Interval = TimeSpan.FromSeconds(30);
            _hardwareDetectTimeoutTimer.Tick += (ts, te) =>
            {
                _hardwareDetectTimeoutTimer.Stop();
                if (_isRefreshingHardwareBg)
                {
                    ApplyHardwareDetectionUnknownFallback();
                }
            };
            _hardwareDetectTimeoutTimer.Start();

            ThreadPool.QueueUserWorkItem(state =>
            {
                try
                {
                    HardwareSummary info = SystemInfoHelper.GetSystemInfo();
                    _hardware = info;

                    Dispatcher.Invoke(new Action(() =>
                    {
                        UpdateHardwareDisplay(info);
                    }));
                }
                catch { }
                finally
                {
                    _isRefreshingHardwareBg = false;
                }
            });
        }

        private readonly System.Collections.Generic.HashSet<string> _dismissedRecommendations = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private string FallbackIfDetecting(string value)
        {
            if (string.IsNullOrWhiteSpace(value) ||
                value.IndexOf("Detecting", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf("Detectando", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return LocalizationHelper.Get("Status_Unknown", "Unknown");
            }
            return value;
        }

        public void UpdateHardwareDisplay(HardwareSummary info)
        {
            if (_hardwareDetectTimeoutTimer != null) _hardwareDetectTimeoutTimer.Stop();
            if (info == null)
            {
                ApplyHardwareDetectionUnknownFallback();
                return;
            }

            // Update bottom status bar badges
            UpdateStatusBadge(txtBitLockerStatus, info.BitLockerStatus);
            if (txtDefenderStatus != null) UpdateStatusBadge(txtDefenderStatus, info.DefenderStatus);
            UpdateStatusBadge(txtTpmStatus, info.TpmStatus);
            UpdateStatusBadge(txtSecureBootStatus, info.SecureBootStatus);
            if (txtFirmwareStatus != null)
            {
                txtFirmwareStatus.Text = string.IsNullOrEmpty(info.FirmwareMode) ? "Legacy BIOS" : FallbackIfDetecting(info.FirmwareMode);
                txtFirmwareStatus.Foreground = (SolidColorBrush)FindResource(info.IsUefi ? "BrushSuccess" : "BrushWarning");
            }

            string moboText = FallbackIfDetecting(info.Motherboard);
            string cpuText = FallbackIfDetecting(info.CpuName);
            string gpuText = FallbackIfDetecting(info.GpuName);
            string biosText = FallbackIfDetecting(info.BiosInfo);
            string diskText = FallbackIfDetecting(info.PrimaryDiskInfo);

            // Clean Header Bar: Motherboard on line 1, CPU and RAM on line 2
            lblHeaderDevice.Text = moboText;
            lblHeaderDevice.ToolTip = string.Format("{0}: {1}\n{2}: {3}\n{4}: {5}",
                LocalizationHelper.Get("Label_Motherboard", "Motherboard: ").TrimEnd(':', ' '), moboText,
                LocalizationHelper.Get("Label_Bios", "BIOS: ").TrimEnd(':', ' '), biosText,
                LocalizationHelper.Get("Label_SerialNumber", "Serial Number: ").TrimEnd(':', ' '), info.SerialNumber);

            lblHeaderCpu.Text = cpuText;
            lblHeaderCpu.ToolTip = string.Format("{0}: {1}\n{2} Cores / {3} Threads",
                LocalizationHelper.Get("Label_Processor", "Processor: ").TrimEnd(':', ' '), cpuText, info.CpuCores, info.CpuThreads);

            lblHeaderRam.Text = info.RamTotalGb > 0 ? string.Format("{0} GB RAM", info.RamTotalGb) : LocalizationHelper.Get("Status_Unknown", "Unknown");
            lblHeaderRam.ToolTip = string.Format("{0}: {1} GB",
                LocalizationHelper.Get("Label_Ram", "RAM Memory: ").TrimEnd(':', ' '), info.RamTotalGb);

            // Operating System Card (Right)
            lblOsTitle.Text = string.Format("{0} {1}", FallbackIfDetecting(info.OsName), info.OsDisplayVersion);
            lblOsDetails.Text = string.Format("Build: {0} ({1})",
                info.OsBuild, info.OsArchitecture);
            if (lblOsInstallDate != null)
            {
                string installDateVal = !string.IsNullOrEmpty(info.OsInstallDate)
                    ? info.OsInstallDate
                    : LocalizationHelper.Get("Status_NotInformed", "Not informed");
                lblOsInstallDate.Text = string.Format("{0}{1}",
                    LocalizationHelper.Get("Label_OsInstallDate", "Install Date: "), installDateVal);
            }
            if (lblOsActivation != null)
            {
                string actText = info.OsIsActivated
                    ? LocalizationHelper.Get("Status_OsActivated", "Activated")
                    : LocalizationHelper.Get("Status_OsNotActivated", "Not Activated");
                lblOsActivation.Text = string.Format("{0}{1}",
                    LocalizationHelper.Get("Label_OsActivation", "Activation: "), actText);
            }
            lblMachineName.Text = FallbackIfDetecting(info.ComputerName);

            // Hardware Information Card (Left - 1 per line)
            string sn = info.SerialNumber;
            string notAvailStr = LocalizationHelper.Get("Status_NotAvailable", "Not available");
            if (string.IsNullOrEmpty(sn) || sn == "Not informed" || sn == "Não informado" || sn == "Not available" || sn == "Não disponível" || sn == "...")
            {
                lblSerialNumber.Text = notAvailStr;
            }
            else
            {
                lblSerialNumber.Text = sn;
            }

            if (lblCpuTag != null) lblCpuTag.Text = LocalizationHelper.Get("Label_Processor", "Processor: ");
            lblCpuDetails.Text = string.Format("{0} ({1} Cores / {2} Threads)", cpuText, info.CpuCores, info.CpuThreads);
            if (lblRamTag != null) lblRamTag.Text = LocalizationHelper.Get("Label_Ram", "RAM Memory: ");
            lblRamDetails.Text = info.RamTotalGb > 0 ? info.RamTotalGb + " GB" : LocalizationHelper.Get("Status_Unknown", "Unknown");
            if (lblGpuTag != null) lblGpuTag.Text = LocalizationHelper.Get("Label_Gpu", "Graphics Card: ");
            lblGpuDetails.Text = gpuText;
            if (lblMotherboardTag != null) lblMotherboardTag.Text = LocalizationHelper.Get("Label_Motherboard", "Motherboard: ");
            lblMotherboard.Text = moboText;
            if (lblBiosTag != null) lblBiosTag.Text = LocalizationHelper.Get("Label_Bios", "BIOS: ");
            lblBiosInfo.Text = biosText;
            lblDiskDetails.Text = diskText ?? "";
            if (pbPrimaryDisk != null)
            {
                DriveSummaryItem cItem = (info.DriveItems != null)
                    ? info.DriveItems.Find(d => string.Equals(d.DriveLetter, "C:", StringComparison.OrdinalIgnoreCase))
                    : null;
                if (cItem != null)
                {
                    pbPrimaryDisk.Value = cItem.UsedPercent;
                    pbPrimaryDisk.SetResourceReference(ProgressBar.ForegroundProperty,
                        cItem.UsedPercent >= 90 ? "BrushDanger" : (cItem.UsedPercent >= 80 ? "BrushWarning" : "BrushAccent"));
                    pbPrimaryDisk.Visibility = Visibility.Visible;
                }
                else
                {
                    pbPrimaryDisk.Visibility = Visibility.Collapsed;
                }
            }

            if (pnlOtherDisks != null)
            {
                pnlOtherDisks.Children.Clear();
                if (info.DriveItems != null && info.DriveItems.Count > 0)
                {
                    foreach (DriveSummaryItem dItem in info.DriveItems)
                    {
                        if (string.Equals(dItem.DriveLetter, "C:", StringComparison.OrdinalIgnoreCase)) continue;
                        StackPanel spDrive = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 2, 0, 6) };
                        TextBlock tbDrive = new TextBlock
                        {
                            Text = dItem.SummaryText,
                            FontSize = 12,
                            FontWeight = FontWeights.SemiBold,
                            Margin = new Thickness(0, 0, 0, 4),
                            TextWrapping = TextWrapping.Wrap
                        };
                        tbDrive.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
                        ProgressBar pbDrive = new ProgressBar
                        {
                            Height = 6,
                            Minimum = 0,
                            Maximum = 100,
                            Value = dItem.UsedPercent
                        };
                        pbDrive.SetResourceReference(ProgressBar.BackgroundProperty, "BrushBgPrimary");
                        pbDrive.SetResourceReference(ProgressBar.ForegroundProperty,
                            dItem.UsedPercent >= 90 ? "BrushDanger" : (dItem.UsedPercent >= 80 ? "BrushWarning" : "BrushAccent"));
                        spDrive.Children.Add(tbDrive);
                        spDrive.Children.Add(pbDrive);
                        pnlOtherDisks.Children.Add(spDrive);
                    }
                }
            }

            RenderRecommendations(info);
            UpdateDashboardHealthHero(info);
        }

        private bool _lastPendingReboot = false;
        private string _heroAttentionTarget = "";

        private void UpdateDashboardHealthHero(HardwareSummary info)
        {
            if (cardHealthHero == null) return;

            try
            {
                bool isPt = (LocalizationHelper.CurrentLanguage ?? "").StartsWith("pt", StringComparison.OrdinalIgnoreCase);

                // 1. System Disk (C:) space
                double freeGb = 0;
                double totalGb = 0;
                double freePct = 100;
                try
                {
                    string sysDrive = Environment.GetEnvironmentVariable("SystemDrive");
                    if (string.IsNullOrEmpty(sysDrive)) sysDrive = "C:";
                    DriveInfo di = new DriveInfo(sysDrive.Substring(0, 1));
                    if (di.IsReady)
                    {
                        totalGb = di.TotalSize / (1024.0 * 1024.0 * 1024.0);
                        freeGb = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                        freePct = totalGb > 0 ? (freeGb / totalGb) * 100.0 : 100.0;
                    }
                }
                catch { }

                // 2. Protection (Defender / Security)
                bool isProtected = true;
                try
                {
                    using (var rtp = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection", false))
                    {
                        if (rtp != null)
                        {
                            object dis = rtp.GetValue("DisableRealtimeMonitoring");
                            if (dis != null && Convert.ToInt32(dis) == 1)
                            {
                                isProtected = false;
                            }
                        }
                    }
                }
                catch { }

                // 4. Pending Reboot
                bool pendingReboot = DetectPendingReboot();
                _lastPendingReboot = pendingReboot;

                // 5. Compute Health Score (0-100) & Collect Unified Hero Attention/Recommendation Strips
                int score = 100;
                var heroItems = new System.Collections.Generic.List<HardwareRecommendation>();

                if (!isProtected)
                {
                    score -= 20;
                    heroItems.Add(new HardwareRecommendation()
                    {
                        Icon = "⚠️",
                        Title = isPt ? "A proteção do Windows Defender requer atenção." : "Windows Defender protection requires attention.",
                        ActionButtonText = isPt ? "Ver" : "View",
                        ActionTag = "hero_protection",
                        Level = RecommendationLevel.Warning
                    });
                }
                if (totalGb > 0 && freePct < 10.0)
                {
                    score -= 18;
                    heroItems.Add(new HardwareRecommendation()
                    {
                        Icon = "⚠️",
                        Title = isPt ? "Espaço crítico no disco do sistema (menos de 10% livre)." : "Critical free space on system drive (under 10% free).",
                        ActionButtonText = isPt ? "Limpar" : "Clean",
                        ActionTag = "system_cleaner",
                        Level = RecommendationLevel.Critical
                    });
                }
                else if (totalGb > 0 && freePct < 18.0)
                {
                    score -= 8;
                    heroItems.Add(new HardwareRecommendation()
                    {
                        Icon = "⚠️",
                        Title = isPt ? "O disco do sistema está ficando cheio — recomenda-se limpeza." : "System drive is running low on space — cleanup recommended.",
                        ActionButtonText = isPt ? "Limpar" : "Clean",
                        ActionTag = "system_cleaner",
                        Level = RecommendationLevel.Warning
                    });
                }
                if (pendingReboot)
                {
                    score -= 6;
                    heroItems.Add(new HardwareRecommendation()
                    {
                        Icon = "⚠️",
                        Title = isPt ? "Há um reinício pendente do Windows para aplicar atualizações." : "A Windows reboot is pending to complete updates.",
                        ActionButtonText = isPt ? "Ver" : "View",
                        ActionTag = "hero_reboot",
                        Level = RecommendationLevel.Warning
                    });
                }

                // Merge HardwareSummary recommendations
                if (info != null && info.Recommendations != null)
                {
                    for (int i = 0; i < info.Recommendations.Count; i++)
                    {
                        if (info.Recommendations[i] != null) heroItems.Add(info.Recommendations[i]);
                    }
                }

                // Merge PlatformDiagnostic recommendations
                try
                {
                    PlatformDiagnosticSnapshot diag = PlatformDiagnostic;
                    if (diag != null && diag.Recommendations != null)
                    {
                        for (int i = 0; i < diag.Recommendations.Count; i++)
                        {
                            var rec = diag.Recommendations[i];
                            if (rec == null) continue;
                            if (rec.Severity == RecommendationSeverity.Critical) score -= 12;
                            else if (rec.Severity == RecommendationSeverity.Warning) score -= 6;

                            heroItems.Add(new HardwareRecommendation()
                            {
                                Icon = (rec.Category == "Profile") ? "✨" : ((rec.Category == "Win11") ? "🪟" : "⚠️"),
                                Title = rec.Title,
                                Description = rec.Description,
                                DetailsText = rec.Notes,
                                ActionButtonText = string.IsNullOrEmpty(rec.ActionLabel) ? (isPt ? "Ver" : "View") : rec.ActionLabel,
                                ActionTag = rec.ActionTag,
                                Category = rec.Category,
                                Level = (rec.Severity == RecommendationSeverity.Critical) ? RecommendationLevel.Critical
                                      : ((rec.Severity == RecommendationSeverity.Warning) ? RecommendationLevel.Warning : RecommendationLevel.Info)
                            });
                        }
                    }
                }
                catch { }

                if (score < 20) score = 20;
                if (score > 100) score = 100;

                int activeRecCount = 0;
                for (int i = 0; i < heroItems.Count; i++)
                {
                    if (heroItems[i] == null) continue;
                    string dk = (heroItems[i].ActionTag ?? "") + "|" + (heroItems[i].Title ?? "");
                    if (!_dismissedRecommendations.Contains(dk)) activeRecCount++;
                }

                // Update Hero Status Icon based on active recommendation count:
                // 0 = Green Checkmark | 1..2 = Yellow/Amber Warning Triangle | 3+ = Red Exclamation
                string iconPathData;
                Color statusColor;
                if (activeRecCount == 0)
                {
                    iconPathData = FluentIcons.PathCheckmarkCircle;
                    statusColor = Color.FromRgb(34, 197, 94); // #22C55E Green
                }
                else if (activeRecCount <= 2)
                {
                    iconPathData = FluentIcons.PathWarning;
                    statusColor = Color.FromRgb(245, 158, 11); // #F59E0B Amber
                }
                else
                {
                    iconPathData = FluentIcons.PathExclamationCircle;
                    statusColor = Color.FromRgb(239, 68, 68); // #EF4444 Red
                }

                if (pathHealthIcon != null)
                {
                    try
                    {
                        Geometry gIcon = Geometry.Parse(iconPathData);
                        if (gIcon.CanFreeze) gIcon.Freeze();
                        pathHealthIcon.Data = gIcon;
                    }
                    catch { }
                    pathHealthIcon.Fill = new SolidColorBrush(statusColor);
                }
                if (borderHealthIconBg != null)
                {
                    borderHealthIconBg.Background = new SolidColorBrush(Color.FromArgb(26, statusColor.R, statusColor.G, statusColor.B));
                    borderHealthIconBg.BorderBrush = new SolidColorBrush(Color.FromArgb(72, statusColor.R, statusColor.G, statusColor.B));
                }

                if (txtHealthHeadline != null)
                {
                    if (activeRecCount == 0)
                    {
                        txtHealthHeadline.Text = isPt
                            ? "Nenhuma recomendação pendente para este equipamento"
                            : "No pending recommendations for this system";
                    }
                    else if (activeRecCount == 1)
                    {
                        txtHealthHeadline.Text = isPt
                            ? "1 recomendação de diagnóstico disponível"
                            : "1 diagnostic recommendation available";
                    }
                    else
                    {
                        txtHealthHeadline.Text = string.Format(
                            isPt ? "{0} recomendações de diagnóstico disponíveis" : "{0} diagnostic recommendations available",
                            activeRecCount);
                    }
                }

                // Render integrated recommendation strips inside Hero Card (same clean strip style + Dismiss button)
                if (pnlHeroAttentionList != null)
                {
                    pnlHeroAttentionList.Children.Clear();
                    int visibleCount = 0;

                    for (int i = 0; i < heroItems.Count; i++)
                    {
                        HardwareRecommendation rec = heroItems[i];
                        if (rec == null) continue;
                        string dismissKey = (rec.ActionTag ?? "") + "|" + (rec.Title ?? "");
                        if (_dismissedRecommendations.Contains(dismissKey)) continue;

                        visibleCount++;
                        Border strip = new Border()
                        {
                            BorderThickness = new Thickness(0, 1, 0, 0),
                            Margin = new Thickness(0, 8, 0, 0),
                            Padding = new Thickness(0, 10, 0, 0)
                        };
                        strip.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

                        Grid g = new Grid();
                        g.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });
                        g.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
                        g.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });
                        g.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });

                        TextBlock tbIcon = new TextBlock()
                        {
                            Text = string.IsNullOrEmpty(rec.Icon) ? "⚠️" : rec.Icon,
                            FontSize = 13,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, 0, 8, 0)
                        };
                        Grid.SetColumn(tbIcon, 0);
                        g.Children.Add(tbIcon);

                        StackPanel msgStack = new StackPanel()
                        {
                            VerticalAlignment = VerticalAlignment.Center
                        };

                        TextBlock tbMsg = new TextBlock()
                        {
                            Text = rec.Title ?? "",
                            FontSize = 11.5,
                            FontWeight = FontWeights.SemiBold,
                            VerticalAlignment = VerticalAlignment.Center,
                            TextWrapping = TextWrapping.Wrap,
                            ToolTip = string.IsNullOrEmpty(rec.Description) ? rec.Title : rec.Description
                        };
                        tbMsg.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
                        msgStack.Children.Add(tbMsg);

                        bool isInfoOnlyHero = (rec.ActionTag != "hero_protection" && rec.ActionTag != "hero_reboot") && IsInfoOnlyActionTag(rec.ActionTag);
                        string combinedDetail = "";
                        if (!string.IsNullOrWhiteSpace(rec.Description))
                        {
                            combinedDetail = rec.Description.Trim();
                        }
                        if (!string.IsNullOrWhiteSpace(rec.DetailsText) &&
                            combinedDetail.IndexOf(rec.DetailsText.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            combinedDetail = string.IsNullOrEmpty(combinedDetail)
                                ? rec.DetailsText.Trim()
                                : (combinedDetail + "\n\n💡 " + rec.DetailsText.Trim());
                        }

                        Border heroInlineDetails = null;
                        if (isInfoOnlyHero && !string.IsNullOrWhiteSpace(combinedDetail))
                        {
                            heroInlineDetails = new Border()
                            {
                                CornerRadius = new CornerRadius(5),
                                BorderThickness = new Thickness(1),
                                Padding = new Thickness(10, 7, 10, 7),
                                Margin = new Thickness(0, 6, 0, 0),
                                Visibility = Visibility.Collapsed
                            };
                            heroInlineDetails.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
                            heroInlineDetails.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");
                            TextBlock tbHeroDetails = new TextBlock()
                            {
                                Text = combinedDetail,
                                FontSize = 11,
                                LineHeight = 16,
                                TextWrapping = TextWrapping.Wrap
                            };
                            tbHeroDetails.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
                            heroInlineDetails.Child = tbHeroDetails;
                            msgStack.Children.Add(heroInlineDetails);
                        }

                        Grid.SetColumn(msgStack, 1);
                        g.Children.Add(msgStack);

                        HardwareRecommendation capturedRec = rec;
                        if (!isInfoOnlyHero || heroInlineDetails != null)
                        {
                            string defaultBtnText = string.IsNullOrEmpty(rec.ActionButtonText) ? (isPt ? "Ver" : "View") : rec.ActionButtonText;
                            Button btnAct = new Button()
                            {
                                Content = defaultBtnText,
                                Height = 26,
                                Padding = new Thickness(14, 0, 14, 0),
                                FontSize = 11,
                                Margin = new Thickness(10, 0, 6, 0),
                                VerticalAlignment = VerticalAlignment.Center,
                                Cursor = Cursors.Hand
                            };
                            btnAct.SetResourceReference(Button.StyleProperty, isInfoOnlyHero ? "BtnDefault" : "BtnAccent");
                            if (isInfoOnlyHero && heroInlineDetails != null)
                            {
                                Border capturedDetails = heroInlineDetails;
                                string capturedDefault = defaultBtnText;
                                btnAct.Click += (s, e) =>
                                {
                                    bool expand = (capturedDetails.Visibility != Visibility.Visible);
                                    capturedDetails.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
                                    btnAct.Content = expand ? (isPt ? "Ocultar" : "Hide") : capturedDefault;
                                };
                            }
                            else
                            {
                                btnAct.Click += (s, e) =>
                                {
                                    if (capturedRec.ActionTag == "hero_protection") TileProtection_Click(s, null);
                                    else if (capturedRec.ActionTag == "hero_reboot") TileReboot_Click(s, null);
                                    else ExecuteRecommendationAction(capturedRec.ActionTag, capturedRec);
                                };
                            }
                            Grid.SetColumn(btnAct, 2);
                            g.Children.Add(btnAct);
                        }

                        string capturedKey = dismissKey;
                        Button btnDismiss = new Button()
                        {
                            Content = "✕",
                            Width = 26,
                            Height = 26,
                            Padding = new Thickness(0),
                            FontSize = 11,
                            VerticalAlignment = VerticalAlignment.Center,
                            ToolTip = isPt ? "Dispensar esta recomendação" : "Dismiss this recommendation"
                        };
                        btnDismiss.SetResourceReference(Button.StyleProperty, "BtnDefault");
                        btnDismiss.Click += (s, e) =>
                        {
                            _dismissedRecommendations.Add(capturedKey);
                            UpdateDashboardHealthHero(_hardware);
                        };
                        Grid.SetColumn(btnDismiss, 3);
                        g.Children.Add(btnDismiss);

                        strip.Child = g;
                        pnlHeroAttentionList.Children.Add(strip);
                    }

                    pnlHeroAttentionList.Visibility = (visibleCount > 0) ? Visibility.Visible : Visibility.Collapsed;
                    FluentIcons.UpgradeVisualTree(pnlHeroAttentionList);
                }
            }
            catch { }
        }

        private static Geometry BuildHealthArcGeometry(int score, double cx, double cy, double radius)
        {
            double pct = Math.Max(0.01, Math.Min(99.9, (double)score)) / 100.0;
            double angleRad = (pct * 360.0 - 90.0) * Math.PI / 180.0;
            double startX = cx;
            double startY = cy - radius;
            double endX = cx + radius * Math.Cos(angleRad);
            double endY = cy + radius * Math.Sin(angleRad);
            bool isLargeArc = pct > 0.5;

            PathFigure fig = new PathFigure();
            fig.StartPoint = new Point(startX, startY);
            fig.Segments.Add(new ArcSegment(
                new Point(endX, endY),
                new Size(radius, radius),
                0.0,
                isLargeArc,
                SweepDirection.Clockwise,
                true));

            PathGeometry geom = new PathGeometry();
            geom.Figures.Add(fig);
            return geom;
        }

        private static bool DetectPendingReboot()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending", false))
                {
                    if (k != null) return true;
                }
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired", false))
                {
                    if (k != null) return true;
                }
            }
            catch { }
            return false;
        }

        private static string GetWindowsSupportSummary(OsFirmwareInfo os, bool isPt, out bool isEos)
        {
            isEos = false;
            if (os == null) return "";

            string ed = (os.EditionId ?? "").ToLowerInvariant();
            string ver = (os.DisplayVersion ?? os.ReleaseId ?? "").ToUpperInvariant();
            bool isLtsc = ed.Contains("ltsc") || ed.Contains("iotenterprises");
            bool isIot = ed.Contains("iot");

            DateTime eosDate = DateTime.MinValue;
            if (os.CurrentBuild >= 26100)
            {
                // Win11 24H2 / 25H2 / LTSC 2024
                if (isLtsc && isIot) eosDate = new DateTime(2034, 10, 10);
                else if (isLtsc) eosDate = new DateTime(2029, 10, 9);
                else if (ver == "25H2") eosDate = new DateTime(2027, 10, 12);
                else eosDate = new DateTime(2026, 10, 13);
            }
            else if (os.CurrentBuild >= 22631)
            {
                eosDate = new DateTime(2025, 11, 11); // Win11 23H2 Home/Pro
            }
            else if (os.CurrentBuild >= 22621)
            {
                eosDate = new DateTime(2024, 10, 8); // Win11 22H2
            }
            else if (os.CurrentBuild >= 19044 && isLtsc)
            {
                eosDate = isIot ? new DateTime(2032, 1, 13) : new DateTime(2027, 1, 12);
            }
            else if (os.CurrentBuild >= 17763 && isLtsc)
            {
                eosDate = new DateTime(2029, 1, 9);
            }
            else if (os.CurrentBuild >= 19041)
            {
                eosDate = new DateTime(2025, 10, 14); // Win10 Home/Pro
            }

            if (eosDate == DateTime.MinValue) return "";
            isEos = DateTime.Today > eosDate;
            string dateStr = eosDate.ToString("dd/MM/yyyy");
            if (isEos)
            {
                return isPt ? ("suporte encerrado em " + dateStr) : ("support ended " + dateStr);
            }
            return isPt ? ("suporte até " + dateStr) : ("supported until " + dateStr);
        }

        private static void GetLastMaintenanceInfo(bool isPt, out string primary, out string sub)
        {
            primary = isPt ? "Sem registro" : "No record yet";
            sub = isPt ? "Clique para abrir relatório" : "Click to open report";
            try
            {
                DateTime latest = DateTime.MinValue;
                string source = "";

                string debloatReport = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"Config\Data\OptiBoost\backups\last_debloat_report.txt");
                if (File.Exists(debloatReport))
                {
                    DateTime dt = File.GetLastWriteTime(debloatReport);
                    if (dt > latest) { latest = dt; source = "OptiBoost"; }
                }

                string reportsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Reports");
                if (Directory.Exists(reportsDir))
                {
                    string[] files = Directory.GetFiles(reportsDir, "*.txt");
                    for (int i = 0; i < files.Length; i++)
                    {
                        DateTime dt = File.GetLastWriteTime(files[i]);
                        if (dt > latest) { latest = dt; source = isPt ? "Relatório de Manutenção" : "Maintenance Report"; }
                    }
                }

                if (latest > DateTime.MinValue)
                {
                    int days = (int)Math.Floor((DateTime.Now - latest).TotalDays);
                    if (days <= 0) primary = isPt ? "Hoje" : "Today";
                    else if (days == 1) primary = isPt ? "Ontem" : "Yesterday";
                    else primary = string.Format(isPt ? "há {0} dias" : "{0} days ago", days);
                    sub = source + " (" + latest.ToString("dd/MM") + ")";
                }
            }
            catch { }
        }

        private void BtnHealthRefresh_Click(object sender, RoutedEventArgs e)
        {
            RefreshHardwareAsync();
        }

        private void BtnHeroOptimize_Click(object sender, RoutedEventArgs e)
        {
            NavigateToWindowsToolsTab(WinToolsTab_OptiBoost);
        }

        private void BtnHeroClean_Click(object sender, RoutedEventArgs e)
        {
            NavigateToAddon("system-cleaner");
        }

        private void BtnHeroAttentionView_Click(object sender, RoutedEventArgs e)
        {
            if (_heroAttentionTarget == "cleaner") NavigateToAddon("system-cleaner");
            else if (_heroAttentionTarget == "compat") NavigateToWindowsToolsTab(WinToolsTab_Compat);
            else if (_heroAttentionTarget == "protection") TileProtection_Click(sender, null);
            else if (_heroAttentionTarget == "reboot") TileReboot_Click(sender, null);
            else NavigateToWindowsToolsTab(WinToolsTab_OptiBoost);
        }

        private void TileSysDisk_Click(object sender, MouseButtonEventArgs e)
        {
            NavigateToAddon("system-cleaner");
        }

        private void TileProtection_Click(object sender, MouseButtonEventArgs e)
        {
            try { Process.Start("windowsdefender://"); } catch { }
        }

        private void TileWindows_Click(object sender, MouseButtonEventArgs e)
        {
            NavigateToWindowsToolsTab(WinToolsTab_Compat);
        }

        private void TileReboot_Click(object sender, MouseButtonEventArgs e)
        {
            if (_lastPendingReboot)
            {
                try { Process.Start("ms-settings:windowsupdate"); } catch { }
            }
            else
            {
                bool isPt = (LocalizationHelper.CurrentLanguage ?? "").StartsWith("pt", StringComparison.OrdinalIgnoreCase);
                OptiDialog.Show(
                    isPt ? "Nenhum reinício pendente detectado no Windows Update ou Servicing." : "No pending reboot detected in Windows Update or Servicing.",
                    "OptiAssist",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information,
                    this);
            }
        }

        private void TileLastMaint_Click(object sender, MouseButtonEventArgs e)
        {
            if (!NavigateToAddon("maintenance-report"))
            {
                NavigateToWindowsToolsTab(WinToolsTab_OptiBoost);
            }
        }

        private void RenderRecommendations(HardwareSummary info)
        {
            if (pnlRecommendationsList == null) return;
            pnlRecommendationsList.Children.Clear();

            if (txtRecommendationsTitle != null)
            {
                txtRecommendationsTitle.Text = LocalizationHelper.Get("Card_Recommendations_ShortTitle", "Recommendations");
            }

            var recs = new System.Collections.Generic.List<HardwareRecommendation>();
            if (info != null && info.Recommendations != null)
            {
                recs.AddRange(info.Recommendations);
            }

            try
            {
                var diag = PlatformDiagnostic;
                if (diag != null && diag.Recommendations != null)
                {
                    for (int i = 0; i < diag.Recommendations.Count; i++)
                    {
                        var d = diag.Recommendations[i];
                        if (d == null) continue;

                        HardwareRecommendation r = new HardwareRecommendation();
                        r.Title = d.Title;
                        r.Description = d.Description;
                        r.ActionButtonText = d.ActionLabel;
                        r.ActionTag = d.ActionTag;
                        r.Category = d.Category;
                        r.DetailsText = d.Notes;
                        if (d.Severity == RecommendationSeverity.Critical) r.Level = RecommendationLevel.Critical;
                        else if (d.Severity == RecommendationSeverity.Warning) r.Level = RecommendationLevel.Warning;
                        else r.Level = RecommendationLevel.Info;

                        if (d.Category == "Profile") r.Icon = "⚙️";
                        else if (d.Category == "Win11") r.Icon = "🪟";
                        else r.Icon = "⚠️";

                        recs.Add(r);
                    }
                }
            }
            catch { }

            var visibleRecs = new System.Collections.Generic.List<HardwareRecommendation>();
            if (recs != null)
            {
                foreach (var r in recs)
                {
                    string key = (r.ActionTag ?? "") + "|" + (r.Title ?? "");
                    if (!_dismissedRecommendations.Contains(key))
                    {
                        visibleRecs.Add(r);
                    }
                }
            }

            if (visibleRecs.Count == 0)
            {
                Border allGoodCard = new Border
                {
                    Padding = new Thickness(10),
                    CornerRadius = new CornerRadius(5),
                    BorderThickness = new Thickness(1)
                };
                allGoodCard.SetResourceReference(Border.BackgroundProperty, "BrushBgSidebar");
                allGoodCard.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

                StackPanel sp = new StackPanel();
                TextBlock title = new TextBlock
                {
                    Text = recs != null && recs.Count > 0
                        ? "✔️ " + LocalizationHelper.Get("Rec_Dismissed_Title", "Recommendations dismissed for this session")
                        : "✔️ " + LocalizationHelper.Get("Rec_AllGood_Title", "Hardware & System Status Excellent"),
                    FontSize = 11.5,
                    FontWeight = FontWeights.Bold
                };
                title.SetResourceReference(TextBlock.ForegroundProperty, "BrushSuccess");

                TextBlock desc = new TextBlock
                {
                    Text = recs != null && recs.Count > 0
                        ? LocalizationHelper.Get("Rec_Dismissed_Desc", "Dismissed recommendations will reappear the next time OptiAssist is opened.")
                        : LocalizationHelper.Get("Rec_AllGood_Desc", "No critical hardware bottlenecks or driver issues were detected for your system profile."),
                    FontSize = 10.5,
                    Margin = new Thickness(0, 2, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                };
                desc.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");

                sp.Children.Add(title);
                sp.Children.Add(desc);
                allGoodCard.Child = sp;
                pnlRecommendationsList.Children.Add(allGoodCard);
                return;
            }

            foreach (var rec in visibleRecs)
            {
                Border card = new Border
                {
                    CornerRadius = new CornerRadius(5),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                card.SetResourceReference(Border.BackgroundProperty, "BrushBgSidebar");
                card.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

                Grid g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                StackPanel left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

                StackPanel titleRow = new StackPanel { Orientation = Orientation.Horizontal };
                TextBlock iconTb = new TextBlock
                {
                    Text = (rec.Icon ?? "💡") + " ",
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center
                };
                TextBlock titleTb = new TextBlock
                {
                    Text = rec.Title,
                    FontSize = 11.5,
                    FontWeight = FontWeights.Bold,
                    VerticalAlignment = VerticalAlignment.Center
                };

                if (rec.Level == RecommendationLevel.Critical)
                    titleTb.SetResourceReference(TextBlock.ForegroundProperty, "BrushDanger");
                else if (rec.Level == RecommendationLevel.Warning)
                    titleTb.SetResourceReference(TextBlock.ForegroundProperty, "BrushWarning");
                else
                    titleTb.SetResourceReference(TextBlock.ForegroundProperty, "BrushAccent");

                titleRow.Children.Add(iconTb);
                titleRow.Children.Add(titleTb);
                left.Children.Add(titleRow);

                TextBlock descTb = new TextBlock
                {
                    Text = rec.Description,
                    FontSize = 10.5,
                    Margin = new Thickness(0, 3, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                };
                descTb.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
                left.Children.Add(descTb);

                bool isInfoOnly = IsInfoOnlyActionTag(rec.ActionTag);
                Border inlineDetailsBox = null;
                if (isInfoOnly && !string.IsNullOrWhiteSpace(rec.DetailsText))
                {
                    inlineDetailsBox = new Border
                    {
                        CornerRadius = new CornerRadius(4),
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(8, 6, 8, 6),
                        Margin = new Thickness(0, 6, 0, 0),
                        Visibility = Visibility.Collapsed
                    };
                    inlineDetailsBox.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
                    inlineDetailsBox.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");
                    TextBlock detailsTb = new TextBlock
                    {
                        Text = "💡 " + rec.DetailsText.Trim(),
                        FontSize = 10.5,
                        TextWrapping = TextWrapping.Wrap
                    };
                    detailsTb.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
                    inlineDetailsBox.Child = detailsTb;
                    left.Children.Add(inlineDetailsBox);
                }

                Grid.SetColumn(left, 0);
                g.Children.Add(left);

                StackPanel rightActions = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 0, 0)
                };

                if (!string.IsNullOrEmpty(rec.ActionButtonText) && (!isInfoOnly || inlineDetailsBox != null))
                {
                    Button btn = new Button
                    {
                        Content = rec.ActionButtonText,
                        Height = 26,
                        FontSize = 10,
                        Padding = new Thickness(10, 0, 10, 0),
                        Margin = new Thickness(0, 0, 6, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Cursor = Cursors.Hand
                    };
                    btn.SetResourceReference(Button.StyleProperty, (!isInfoOnly && rec.Level == RecommendationLevel.Critical) ? "BtnAccent" : "BtnDefault");
                    if (isInfoOnly && inlineDetailsBox != null)
                    {
                        Border capturedBox = inlineDetailsBox;
                        btn.Click += (s, e) =>
                        {
                            capturedBox.Visibility = (capturedBox.Visibility == Visibility.Visible)
                                ? Visibility.Collapsed
                                : Visibility.Visible;
                        };
                    }
                    else
                    {
                        string actionTag = rec.ActionTag;
                        HardwareRecommendation capturedRec = rec;
                        btn.Click += (s, e) => ExecuteRecommendationAction(actionTag, capturedRec);
                    }
                    rightActions.Children.Add(btn);
                }

                Button btnDismiss = new Button
                {
                    Content = "✕",
                    Width = 26,
                    Height = 26,
                    FontSize = 10,
                    Padding = new Thickness(0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Cursor = Cursors.Hand,
                    ToolTip = LocalizationHelper.Get("Rec_Btn_Dismiss", "Dismiss for this session")
                };
                btnDismiss.SetResourceReference(Button.StyleProperty, "BtnDefault");
                string dismissKey = (rec.ActionTag ?? "") + "|" + (rec.Title ?? "");
                btnDismiss.Click += (s, e) =>
                {
                    _dismissedRecommendations.Add(dismissKey);
                    RenderRecommendations(_hardware);
                };
                rightActions.Children.Add(btnDismiss);

                Grid.SetColumn(rightActions, 1);
                g.Children.Add(rightActions);

                card.Child = g;
                pnlRecommendationsList.Children.Add(card);
            }
        }

        private static bool IsInfoOnlyActionTag(string actionTag)
        {
            if (string.IsNullOrWhiteSpace(actionTag)) return true;
            switch (actionTag.Trim().ToLowerInvariant())
            {
                case "inspect_drivers":
                case "system_cleaner":
                case "memory_diag":
                case "reboot_uefi":
                case "open_debloater":
                case "open_compat_checker":
                case "win11_details":
                case "fix_transparency":
                case "fix_ulps":
                case "fix_gma_ui":
                    return false;
                default:
                    return true;
            }
        }

        private void ExecuteRecommendationAction(string actionTag, HardwareRecommendation rec)
        {
            try
            {
                switch (actionTag)
                {
                    case "system_cleaner":
                        NavigateToAddon("system-cleaner");
                        break;
                    case "inspect_drivers":
                        ShowProblemDriversDialog();
                        break;
                    case "memory_diag":
                        Process.Start("mdsched.exe");
                        break;
                    case "reboot_uefi":
                        BtnRebootBios_Click(this, null);
                        break;
                    case "open_debloater":
                        NavigateToWindowsToolsTab(WinToolsTab_OptiBoost);
                        break;
                    case "open_compat_checker":
                    case "win11_details":
                        NavigateToWindowsToolsTab(WinToolsTab_Compat);
                        break;
                    case "fix_transparency":
                    case "fix_ulps":
                    case "fix_gma_ui":
                        ApplyPlatformQuickFix(actionTag, rec);
                        break;
                    default:
                        break;
                }
            }
            catch (Exception ex)
            {
                OptiDialog.Show("Could not launch action: " + ex.Message, "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ApplyPlatformQuickFix(string actionTag, HardwareRecommendation rec)
        {
            try
            {
                var diag = PlatformDiagnostic;
                if (diag != null && diag.Recommendations != null)
                {
                    for (int i = 0; i < diag.Recommendations.Count; i++)
                    {
                        var item = diag.Recommendations[i];
                        if (item != null && string.Equals(item.ActionTag, actionTag, StringComparison.OrdinalIgnoreCase))
                        {
                            bool ok = PlatformDiagnosticService.Instance.ApplyQuickRegistryFix(item, Log);
                            if (ok)
                            {
                                OptiDialog.Show(this, "Quick Fix applied successfully! Rollback snapshot recorded.", "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Information);
                                if (rec != null)
                                {
                                    _dismissedRecommendations.Add((rec.ActionTag ?? "") + "|" + (rec.Title ?? ""));
                                }
                                RenderRecommendations(_hardware);
                                return;
                            }
                        }
                    }
                }
                OptiDialog.Show(this, "Could not apply quick fix automatically.", "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                OptiDialog.Show(this, "Could not apply fix: " + ex.Message, "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void EnsureWindowsToolsController()
        {
            if (_windowsToolsController == null)
            {
                _windowsToolsController = new WindowsToolsTabsController(this, Log, () =>
                {
                    RenderRecommendations(_hardware);
                    RefreshDefenderBadgeQuick();
                });
                _windowsToolsController.AttachHosts(ccToolsDebloaterContent, ccToolsCompatContent, ccToolsSecurityContent);
            }
        }

        private void RefreshDefenderBadgeQuick()
        {
            try
            {
                OptiAssist.Platform.SecurityFeatureLevel defLevel;
                string st = OptiAssist.Platform.WindowsSecurityInspector.QuickDetectDefenderBadgeStatus(out defLevel);
                if (_hardware != null)
                {
                    _hardware.DefenderStatus = st;
                    _hardware.DefenderActive = (defLevel == OptiAssist.Platform.SecurityFeatureLevel.Protected);
                }
                if (txtDefenderStatus != null)
                {
                    UpdateStatusBadge(txtDefenderStatus, st);
                }
            }
            catch { }
        }

        private const int WinToolsTab_Admin = 0;
        private const int WinToolsTab_Security = 1;
        private const int WinToolsTab_Compat = 2;
        private const int WinToolsTab_OptiBoost = 3;

        private void NavigateToWindowsToolsTab(int subTabIndex)
        {
            if (rbNavShortcuts != null)
            {
                rbNavShortcuts.IsChecked = true;
                NavButton_Click(rbNavShortcuts, new RoutedEventArgs());
            }
            SwitchWindowsToolsSubTab(subTabIndex);
        }

        private void TabToolsAdmin_Click(object sender, MouseButtonEventArgs e)
        {
            SwitchWindowsToolsSubTab(WinToolsTab_Admin);
        }

        private void TabToolsSecurity_Click(object sender, MouseButtonEventArgs e)
        {
            SwitchWindowsToolsSubTab(WinToolsTab_Security);
        }

        private void TabToolsCompat_Click(object sender, MouseButtonEventArgs e)
        {
            SwitchWindowsToolsSubTab(WinToolsTab_Compat);
        }

        private void TabToolsDebloater_Click(object sender, MouseButtonEventArgs e)
        {
            SwitchWindowsToolsSubTab(WinToolsTab_OptiBoost);
        }

        private void SwitchWindowsToolsSubTab(int tabIndex)
        {
            if (tabIndex == WinToolsTab_Security || tabIndex == WinToolsTab_Compat || tabIndex == WinToolsTab_OptiBoost)
            {
                EnsureWindowsToolsController();
                if (tabIndex == WinToolsTab_Security && _windowsToolsController != null)
                {
                    _windowsToolsController.RebuildSecurityView();
                }
            }

            if (pnlToolsAdminContent != null) pnlToolsAdminContent.Visibility = (tabIndex == WinToolsTab_Admin) ? Visibility.Visible : Visibility.Collapsed;
            if (ccToolsSecurityContent != null) ccToolsSecurityContent.Visibility = (tabIndex == WinToolsTab_Security) ? Visibility.Visible : Visibility.Collapsed;
            if (ccToolsCompatContent != null) ccToolsCompatContent.Visibility = (tabIndex == WinToolsTab_Compat) ? Visibility.Visible : Visibility.Collapsed;
            if (ccToolsDebloaterContent != null) ccToolsDebloaterContent.Visibility = (tabIndex == WinToolsTab_OptiBoost) ? Visibility.Visible : Visibility.Collapsed;

            SetSubTabStyle(tabToolsAdmin, txtTabToolsAdmin, tabIndex == WinToolsTab_Admin);
            SetSubTabStyle(tabToolsSecurity, txtTabToolsSecurity, tabIndex == WinToolsTab_Security);
            SetSubTabStyle(tabToolsCompat, txtTabToolsCompat, tabIndex == WinToolsTab_Compat);
            SetSubTabStyle(tabToolsDebloater, txtTabToolsDebloater, tabIndex == WinToolsTab_OptiBoost);
        }

        private void SetSubTabStyle(Border border, TextBlock label, bool isActive)
        {
            if (border == null || label == null) return;
            if (isActive)
            {
                border.SetResourceReference(Border.BorderBrushProperty, "BrushAccent");
                label.SetResourceReference(TextBlock.ForegroundProperty, "BrushAccent");
                label.FontWeight = FontWeights.Bold;
            }
            else
            {
                border.BorderBrush = Brushes.Transparent;
                label.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
                label.FontWeight = FontWeights.SemiBold;
            }
        }

        private void BtnCopySerial_Click(object sender, RoutedEventArgs e)
        {
            string sn = lblSerialNumber.Text;
            string notAvailStr = LocalizationHelper.Get("Status_NotAvailable", "Not available");
            string notInfStr = LocalizationHelper.Get("Status_NotInformed", "Not informed");
            if (!string.IsNullOrEmpty(sn) && sn != "..." && sn != "Não informado" && sn != "Not informed" && sn != "Not available" && sn != "Não disponível" && sn != notAvailStr && sn != notInfStr)
            {
                Clipboard.SetText(sn);
                OptiDialog.Show(LocalizationHelper.Get("Msg_SerialCopied", "Serial number copied to clipboard!") + "\n\n" + sn, "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Information);
                Log(string.Format("[CLIPBOARD] Serial number '{0}' copied to the clipboard.", sn));
            }
            else
            {
                OptiDialog.Show(LocalizationHelper.Get("Status_NotDetected", "No valid serial number was detected on this equipment."), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnRebootBios_Click(object sender, RoutedEventArgs e)
        {
            MessageBoxResult res = OptiDialog.Show(
                LocalizationHelper.Get("Msg_RebootUefiConfirm", "Are you sure you want to reboot directly into the BIOS / UEFI menu?\n\nMake sure to save all open work before continuing."),
                "OptiAssist - BIOS / UEFI",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (res == MessageBoxResult.Yes)
            {
                string error;
                bool ok = SystemInfoHelper.RebootToBios(out error);
                if (!ok)
                {
                    OptiDialog.Show(error, "OptiAssist - Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                    Log("[BIOS WARNING] " + error);
                }
            }
        }

        private void ShowProblemDriversDialog()
        {
            var probDevs = _hardware != null && _hardware.ProblemDevices != null
                ? _hardware.ProblemDevices
                : new System.Collections.Generic.List<ProblemDeviceEntry>();

            Window win = new Window
            {
                Title = LocalizationHelper.Get("Drivers_Dialog_Title", "OptiAssist - Hardware Drivers Status"),
                Width = 636,
                Height = 480,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.CanResize,
                WindowStyle = WindowStyle.None
            };

            Grid root = new Grid { Margin = new Thickness(18) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock header = new TextBlock
            {
                FontSize = 13.5,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 10),
                TextWrapping = TextWrapping.Wrap
            };
            header.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");

            if (probDevs.Count == 0)
            {
                header.Text = "✔️ " + LocalizationHelper.Get("Drivers_Dialog_Ok", "All hardware devices and drivers are currently operating properly with no errors detected.");
                header.SetResourceReference(TextBlock.ForegroundProperty, "BrushSuccess");
            }
            else
            {
                header.Text = string.Format("⚠️ {0} ({1})",
                    LocalizationHelper.Get("Drivers_Dialog_IssuesFound", "The following hardware devices were found with missing or faulty drivers in Windows:"),
                    probDevs.Count);
            }
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            ScrollViewer sv = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(0, 0, 0, 12)
            };
            StackPanel list = new StackPanel();

            if (probDevs.Count == 0)
            {
                Border okBox = new Border
                {
                    Padding = new Thickness(16),
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 10, 0, 0)
                };
                okBox.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
                okBox.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");
                TextBlock okText = new TextBlock
                {
                    Text = "No missing drivers or hardware code errors were found in Device Manager (PnP entities).",
                    FontSize = 11.5,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                okText.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
                okBox.Child = okText;
                list.Children.Add(okBox);
            }
            else
            {
                foreach (var dev in probDevs)
                {
                    Border card = new Border
                    {
                        CornerRadius = new CornerRadius(6),
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(10),
                        Margin = new Thickness(0, 0, 0, 8)
                    };
                    card.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
                    card.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

                    StackPanel cardSp = new StackPanel();

                    TextBlock nameTb = new TextBlock
                    {
                        Text = "⚠️ " + dev.Name,
                        FontWeight = FontWeights.Bold,
                        FontSize = 11.5
                    };
                    nameTb.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
                    cardSp.Children.Add(nameTb);

                    TextBlock statusTb = new TextBlock
                    {
                        Text = "Status: " + dev.StatusDescription,
                        FontSize = 10.5,
                        Margin = new Thickness(0, 2, 0, 4)
                    };
                    statusTb.SetResourceReference(TextBlock.ForegroundProperty, "BrushDanger");
                    cardSp.Children.Add(statusTb);

                    string catalogQuery = SystemInfoHelper.BuildMicrosoftUpdateCatalogQuery(dev.HardwareId, dev.DeviceId);
                    string catalogUrl = SystemInfoHelper.BuildMicrosoftUpdateCatalogUrl(dev.HardwareId, dev.DeviceId);

                    if (!string.IsNullOrEmpty(dev.HardwareId) || !string.IsNullOrEmpty(catalogUrl))
                    {
                        Grid hwRow = new Grid { Margin = new Thickness(0, 2, 0, 0) };
                        hwRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        hwRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        hwRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                        TextBlock hwTb = new TextBlock
                        {
                            Text = "Hardware ID: " + (!string.IsNullOrEmpty(dev.HardwareId) ? dev.HardwareId : catalogQuery),
                            FontSize = 10,
                            FontFamily = new FontFamily("Consolas, Segoe UI"),
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        hwTb.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
                        Grid.SetColumn(hwTb, 0);
                        hwRow.Children.Add(hwTb);

                        string capturedHw = !string.IsNullOrEmpty(dev.HardwareId) ? dev.HardwareId : dev.DeviceId;
                        if (!string.IsNullOrEmpty(capturedHw))
                        {
                            Button btnCopyHw = new Button
                            {
                                Content = LocalizationHelper.Get("Drivers_Btn_CopyId", "📋 Copy ID"),
                                FontSize = 9.5,
                                Height = 22,
                                Padding = new Thickness(7, 0, 7, 0),
                                Margin = new Thickness(6, 0, 0, 0),
                                Cursor = Cursors.Hand
                            };
                            btnCopyHw.SetResourceReference(Button.StyleProperty, "BtnDefault");
                            btnCopyHw.Click += (s, e) =>
                            {
                                try
                                {
                                    Clipboard.SetText(capturedHw);
                                    OptiDialog.Show(win, LocalizationHelper.Get("Drivers_Msg_CopiedId", "Hardware ID copied to clipboard:") + "\n\n" + capturedHw, "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Information);
                                }
                                catch { }
                            };
                            Grid.SetColumn(btnCopyHw, 1);
                            hwRow.Children.Add(btnCopyHw);
                        }

                        if (!string.IsNullOrEmpty(catalogUrl))
                        {
                            string capturedUrl = catalogUrl;
                            string capturedQuery = catalogQuery;
                            Button btnSearchCatalog = new Button
                            {
                                Content = LocalizationHelper.Get("Drivers_Btn_UpdateCatalog", "🌐 Microsoft Update Catalog"),
                                ToolTip = string.Format(LocalizationHelper.Get("Drivers_Tooltip_UpdateCatalog", "Search Microsoft Update Catalog for: {0}"), capturedQuery),
                                FontSize = 9.5,
                                Height = 22,
                                Padding = new Thickness(8, 0, 8, 0),
                                Margin = new Thickness(6, 0, 0, 0),
                                Cursor = Cursors.Hand
                            };
                            btnSearchCatalog.SetResourceReference(Button.StyleProperty, "BtnDefault");
                            btnSearchCatalog.Click += (s, e) =>
                            {
                                try
                                {
                                    Log("[DRIVERS] Opening Microsoft Update Catalog search for '" + capturedQuery + "': " + capturedUrl);
                                    Process.Start(new ProcessStartInfo(capturedUrl) { UseShellExecute = true });
                                }
                                catch (Exception ex)
                                {
                                    OptiDialog.Show(win, ex.Message, "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Warning);
                                }
                            };
                            Grid.SetColumn(btnSearchCatalog, 2);
                            hwRow.Children.Add(btnSearchCatalog);
                        }

                        cardSp.Children.Add(hwRow);
                    }

                    if (!string.IsNullOrEmpty(dev.DeviceId) && dev.DeviceId != dev.HardwareId)
                    {
                        TextBlock idTb = new TextBlock
                        {
                            Text = "Device ID: " + dev.DeviceId,
                            FontSize = 9.5,
                            FontFamily = new FontFamily("Consolas, Segoe UI"),
                            Margin = new Thickness(0, 2, 0, 0),
                            TextTrimming = TextTrimming.CharacterEllipsis
                        };
                        idTb.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMuted");
                        cardSp.Children.Add(idTb);
                    }

                    card.Child = cardSp;
                    list.Children.Add(card);
                }
            }

            sv.Content = list;
            Grid.SetRow(sv, 1);
            root.Children.Add(sv);

            Grid footer = new Grid();
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Button btnDevMgmt = new Button
            {
                Content = LocalizationHelper.Get("Drivers_Btn_OpenDevMgmt", "🖥️ Open Device Manager"),
                Height = 28,
                Padding = new Thickness(12, 0, 12, 0),
                FontSize = 11,
                Cursor = Cursors.Hand
            };
            btnDevMgmt.SetResourceReference(Button.StyleProperty, "BtnDefault");
            btnDevMgmt.Click += (s, e) =>
            {
                try { Process.Start("devmgmt.msc"); } catch { }
            };
            Grid.SetColumn(btnDevMgmt, 0);
            footer.Children.Add(btnDevMgmt);

            Button btnClose = new Button
            {
                Content = LocalizationHelper.Get("Drivers_Btn_Close", "Close"),
                Height = 28,
                Padding = new Thickness(16, 0, 16, 0),
                FontSize = 11,
                Cursor = Cursors.Hand,
                IsCancel = true
            };
            btnClose.SetResourceReference(Button.StyleProperty, "BtnAccent");
            btnClose.Click += (s, e) => win.Close();
            Grid.SetColumn(btnClose, 2);
            footer.Children.Add(btnClose);

            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            FluentIcons.UpgradeVisualTree(root);
            ModernChromeHelper.ApplyChrome(win, root, win.Title, true);
            win.ShowDialog();
        }

        private void BtnRunPostInstallTask_Click(object sender, RoutedEventArgs e)
        {
            MessageBoxResult confirm = OptiDialog.Show(
                LocalizationHelper.Get("Msg_RunPostInstallConfirm", "Are you sure you want to run the automated application installation now?\n\nOptiAssist will navigate to App Manager (Automated Application Installation), open the external Logs window, and start installing the selected programs."),
                LocalizationHelper.Get("Task_RunPostInstall", "🚀 Run Post-Install"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            if (!NavigateToAddon("app-manager"))
            {
                OptiDialog.Show(LocalizationHelper.Get("Msg_AppManagerNotAvailable", "The App Manager module is currently disabled or not installed."), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            OpenExternalLogWindow();

            if (_addons != null)
            {
                foreach (AddonEntry entry in _addons)
                {
                    if (entry != null && string.Equals(entry.Id, "app-manager", StringComparison.OrdinalIgnoreCase) && entry.Instance != null)
                    {
                        try
                        {
                            var method = entry.Instance.GetType().GetMethod("RunAutomatedPostInstall");
                            if (method != null)
                            {
                                method.Invoke(entry.Instance, null);
                            }
                        }
                        catch (Exception ex)
                        {
                            Log("[APP MANAGER ERROR] " + ex.Message);
                        }
                        break;
                    }
                }
            }
        }

        private void BtnTaskPostInstall_Click(object sender, RoutedEventArgs e)
        {
            if (!NavigateToAddon("app-manager"))
            {
                OptiDialog.Show(LocalizationHelper.Get("Msg_AppManagerNotAvailable", "The App Manager module is currently disabled or not installed."), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        #endregion

        #region OPTIMIZATION & MAINTENANCE
        private void RunAsyncTweak(Action action)
        {
            ThreadPool.QueueUserWorkItem(state =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Log("[UNEXPECTED ERROR] " + ex.Message);
                }
            });
        }

        private void BtnChrisTitus_Click(object sender, RoutedEventArgs e)
        {
            Log("[TOOL] Launching Chris Titus Tool (irm https://christitus.com/win | iex)...");
            ShortcutsHelper.OpenChrisTitusTool();
        }

        private void BtnWinSatBenchmark_Click(object sender, RoutedEventArgs e)
        {
            // Check if WinSAT scores already exist
            WinSatScores current = SystemInfoHelper.GetWinSatScores();
            if (current.HasData)
            {
                string infoMsg = string.Format(
                    "CURRENT BENCHMARK RESULTS (WinSAT):\n\n" +
                    "• Overall Score (WinSPR): {0:F1}\n" +
                    "• Processor (CPU):        {1:F1}\n" +
                    "• RAM Memory:             {2:F1}\n" +
                    "• Graphics / Games (D3D): {3:F1}\n" +
                    "• Desktop Graphics:       {4:F1}\n" +
                    "• Primary Disk:           {5:F1}\n\n" +
                    "Do you want to run a NEW full benchmark now? (May take several minutes)",
                    current.OverallScore, current.CpuScore, current.MemoryScore, current.D3DScore, current.GraphicsScore, current.DiskScore);

                MessageBoxResult res = OptiDialog.Show(infoMsg, "OptiAssist", MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (res != MessageBoxResult.Yes)
                {
                    Log(string.Format("[WINSAT] Scores: Overall {0:F1} | CPU {1:F1} | RAM {2:F1} | Disk {3:F1} | D3D {4:F1}",
                        current.OverallScore, current.CpuScore, current.MemoryScore, current.DiskScore, current.D3DScore));
                    return;
                }
            }

            RunAsyncTweak(() =>
            {
                SystemInfoHelper.RunWinSatBenchmark(Log);

                // Query and display new benchmark scores
                WinSatScores updated = SystemInfoHelper.GetWinSatScores();
                if (updated.HasData)
                {
                    Log("\n--- WINSAT BENCHMARK SCORES ---");
                    Log(string.Format("• Overall Score (WinSPR): {0:F1}", updated.OverallScore));
                    Log(string.Format("• Processor (CPU):        {0:F1}", updated.CpuScore));
                    Log(string.Format("• Memory (RAM):           {0:F1}", updated.MemoryScore));
                    Log(string.Format("• Graphics / Games (D3D): {0:F1}", updated.D3DScore));
                    Log(string.Format("• Primary Disk:           {0:F1}", updated.DiskScore));
                    Log("--------------------------------------\n");

                    Dispatcher.Invoke(new Action(() =>
                    {
                        OptiDialog.Show(
                            string.Format(LocalizationHelper.Get("Msg_WinSatCompleted", "WinSAT Benchmark Completed Successfully!\n\nOverall Score: {0:F1}\nCPU: {1:F1} | RAM: {2:F1} | Disk: {3:F1}"),
                            updated.OverallScore, updated.CpuScore, updated.MemoryScore, updated.DiskScore),
                            "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Information);
                    }));
                }
            });
        }

        private void BtnCleanTemp_Click(object sender, RoutedEventArgs e)
        {
            RunAsyncTweak(() => TweakHelper.CleanTempFiles(Log));
        }

        private void BtnCleanUpdate_Click(object sender, RoutedEventArgs e)
        {
            RunAsyncTweak(() => TweakHelper.CleanWindowsUpdateCache(Log));
        }

        private void BtnVisualFX_Click(object sender, RoutedEventArgs e)
        {
            RunAsyncTweak(() => TweakHelper.OptimizeVisualEffects(Log));
        }

        private void BtnTelemetry_Click(object sender, RoutedEventArgs e)
        {
            RunAsyncTweak(() => TweakHelper.OptimizeTelemetryAndServices(Log));
        }

        private void BtnCompactOs_Click(object sender, RoutedEventArgs e)
        {
            RunAsyncTweak(() => TweakHelper.CompactOsInstall(Log));
        }

        private void BtnSfcRepair_Click(object sender, RoutedEventArgs e)
        {
            RunAsyncTweak(() => TweakHelper.RunSfcRepair(Log));
        }

        private void BtnDismRepair_Click(object sender, RoutedEventArgs e)
        {
            RunAsyncTweak(() => TweakHelper.RunDismRepair(Log));
        }

        private void BtnDismSfc_Click(object sender, RoutedEventArgs e)
        {
            RunAsyncTweak(() => TweakHelper.RunDismAndSfc(Log));
        }

        private void BtnChkdsk_Click(object sender, RoutedEventArgs e)
        {
            RunAsyncTweak(() => TweakHelper.RunChkdsk(Log));
        }

        private void BtnFixPrinter_Click(object sender, RoutedEventArgs e)
        {
            RunAsyncTweak(() => TweakHelper.FixNetworkPrinterRpc(Log));
        }

        private void BtnDualBootClock_Click(object sender, RoutedEventArgs e)
        {
            RunAsyncTweak(() => TweakHelper.FixDualBootClock(Log));
        }

        private void BtnWsReset_Click(object sender, RoutedEventArgs e)
        {
            RunAsyncTweak(() => TweakHelper.RepairWindowsStore(Log));
        }

        private void BtnResetNetwork_Click(object sender, RoutedEventArgs e)
        {
            RunAsyncTweak(() => TweakHelper.ResetNetwork(Log));
        }

        private void BtnOpenScriptsFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start("explorer.exe", TweakHelper.GetScriptsDirectory());
            }
            catch { }
        }
        #endregion

        #region WINDOWS TOOLS
        private void BtnDevMgmt_Click(object sender, RoutedEventArgs e) { ShortcutsHelper.OpenWindowsTool("devmgmt.msc"); }
        private void BtnNetplwiz_Click(object sender, RoutedEventArgs e)
        {
            Log("[SHORTCUT] Opening Legacy User Accounts (netplwiz)...");
            ShortcutsHelper.OpenNetplwiz();
        }
        private void BtnDiskMgmt_Click(object sender, RoutedEventArgs e) { ShortcutsHelper.OpenWindowsTool("diskmgmt.msc"); }
        private void BtnControlPanel_Click(object sender, RoutedEventArgs e) { ShortcutsHelper.OpenWindowsTool("control.exe"); }
        private void BtnMsInfo_Click(object sender, RoutedEventArgs e) { ShortcutsHelper.OpenWindowsTool("msinfo32.exe"); }
        private void BtnWinver_Click(object sender, RoutedEventArgs e) { ShortcutsHelper.OpenWindowsTool("winver.exe"); }
        private void BtnMsConfig_Click(object sender, RoutedEventArgs e)
        {
            Log("[SHORTCUT] Opening MSCONFIG tool (msconfig)...");
            ShortcutsHelper.OpenMsConfig();
        }
        private void BtnSysDm_Click(object sender, RoutedEventArgs e) { ShortcutsHelper.OpenWindowsTool("sysdm.cpl"); }
        private void BtnNcpa_Click(object sender, RoutedEventArgs e) { ShortcutsHelper.OpenWindowsTool("ncpa.cpl"); }
        private void BtnOptionalFeatures_Click(object sender, RoutedEventArgs e) { ShortcutsHelper.OpenWindowsTool("optionalfeatures.exe"); }
        private void BtnRegedit_Click(object sender, RoutedEventArgs e) { ShortcutsHelper.OpenWindowsTool("regedit.exe"); }
        private void BtnTaskMgr_Click(object sender, RoutedEventArgs e) { ShortcutsHelper.OpenWindowsTool("taskmgr.exe"); }
        private void BtnResmon_Click(object sender, RoutedEventArgs e) { ShortcutsHelper.OpenWindowsTool("resmon.exe"); }
        private void BtnMemoryDiag_Click(object sender, RoutedEventArgs e)
        {
            Log("[SHORTCUT] Opening Windows Memory Diagnostic (mdsched.exe)...");
            ShortcutsHelper.OpenMemoryDiagnostic();
        }
        private void BtnReliability_Click(object sender, RoutedEventArgs e)
        {
            Log("[SHORTCUT] Opening Reliability Monitor (perfmon.exe /rel)...");
            ShortcutsHelper.OpenReliabilityMonitor();
        }
        private void BtnEventVwr_Click(object sender, RoutedEventArgs e)
        {
            Log("[SHORTCUT] Opening Event Viewer (eventvwr.msc)...");
            ShortcutsHelper.OpenEventViewer();
        }
        private void BtnGpedit_Click(object sender, RoutedEventArgs e)
        {
            Log("[SHORTCUT] Opening GPEDIT tool (gpedit.msc)...");
            ShortcutsHelper.OpenGpedit();
        }

        private void BtnServices_Click(object sender, RoutedEventArgs e)
        {
            Log("[SHORTCUT] Opening Windows Services (services.msc)...");
            ShortcutsHelper.OpenServices();
        }

        private void BtnDateTime_Click(object sender, RoutedEventArgs e)
        {
            Log("[SHORTCUT] Opening Windows Date & Time administrative settings (timedate.cpl)...");
            ShortcutsHelper.OpenDateTimeSettings();
        }

        private void BtnCleanmgr_Click(object sender, RoutedEventArgs e)
        {
            Log("[SHORTCUT] Opening Windows Disk Cleanup (cleanmgr.exe)...");
            ShortcutsHelper.OpenWindowsTool("cleanmgr.exe");
        }

        private void BtnDfrgui_Click(object sender, RoutedEventArgs e)
        {
            Log("[SHORTCUT] Opening Windows Drive Optimizer (dfrgui.exe)...");
            ShortcutsHelper.OpenWindowsTool("dfrgui.exe");
        }

        private void BtnFirewall_Click(object sender, RoutedEventArgs e)
        {
            Log("[SHORTCUT] Opening Windows Defender Firewall (wf.msc)...");
            ShortcutsHelper.OpenWindowsTool("wf.msc");
        }

        private void BtnOsk_Click(object sender, RoutedEventArgs e)
        {
            Log("[SHORTCUT] Opening On-Screen Keyboard (osk.exe)...");
            ShortcutsHelper.OpenWindowsTool("osk.exe");
        }

        private void BtnAdminCmd_Click(object sender, RoutedEventArgs e) { ShortcutsHelper.OpenAdminCmd(); }
        private void BtnAdminPowerShell_Click(object sender, RoutedEventArgs e) { ShortcutsHelper.OpenAdminPowerShell(); }

        private void BtnOpenMaintenanceFolder_Click(object sender, RoutedEventArgs e) { ShortcutsHelper.OpenMaintenanceFolder(); }

        #region COMMON TASKS & CUSTOM SHORTCUTS (DASHBOARD)
        private void BtnCustomizeCommonTasks_Click(object sender, RoutedEventArgs e)
        {
            ShowCustomizeCommonTasksDialog();
        }

        private void ShowCustomizeCommonTasksDialog()
        {
            Window dlg = new Window
            {
                Title = LocalizationHelper.Get("Dashboard_CustomizeTasks_Title", "Customize Common Tasks"),
                Width = 560,
                Height = 490,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.SingleBorderWindow
            };
            dlg.SetResourceReference(Window.BackgroundProperty, "BrushBgPrimary");

            Border card = new Border
            {
                Margin = new Thickness(14),
                Padding = new Thickness(16),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1)
            };
            card.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
            card.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

            Grid mainGrid = new Grid();
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Header
            StackPanel spHeader = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            TextBlock lblTitle = new TextBlock
            {
                Text = "⚙️ " + LocalizationHelper.Get("Dashboard_CustomizeTasks_Title", "Customize Common Tasks"),
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 3)
            };
            lblTitle.SetResourceReference(TextBlock.ForegroundProperty, "BrushAccent");

            TextBlock lblDesc = new TextBlock
            {
                Text = LocalizationHelper.Get("Dashboard_CustomizeTasks_Desc", "Manage, add, reorder or remove shortcuts and actions shown in Common Tasks."),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            };
            lblDesc.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");

            spHeader.Children.Add(lblTitle);
            spHeader.Children.Add(lblDesc);
            Grid.SetRow(spHeader, 0);
            mainGrid.Children.Add(spHeader);

            // Middle: ListBox (Left) and Action Buttons (Right)
            Grid contentGrid = new Grid();
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });

            ListBox lstTasks = new ListBox
            {
                SelectionMode = SelectionMode.Single,
                Margin = new Thickness(0, 0, 10, 0),
                BorderThickness = new Thickness(1),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            lstTasks.SetResourceReference(ListBox.BackgroundProperty, "BrushBgInput");
            lstTasks.SetResourceReference(ListBox.BorderBrushProperty, "BrushBorderCard");
            lstTasks.SetResourceReference(ListBox.ForegroundProperty, "BrushTextPrimary");
            Grid.SetColumn(lstTasks, 0);
            contentGrid.Children.Add(lstTasks);

            StackPanel spActions = new StackPanel { VerticalAlignment = VerticalAlignment.Top };

            Button btnAdd = new Button
            {
                Content = "➕ " + LocalizationHelper.Get("Btn_Add", "Add..."),
                Style = (Style)FindResource("BtnAccent"),
                Height = 30,
                Margin = new Thickness(0, 0, 0, 6),
                FontSize = 11
            };
            Button btnEdit = new Button
            {
                Content = "✏️ " + LocalizationHelper.Get("Btn_Edit", "Edit..."),
                Style = (Style)FindResource("BtnDefault"),
                Height = 30,
                Margin = new Thickness(0, 0, 0, 6),
                FontSize = 11
            };
            Button btnUp = new Button
            {
                Content = LocalizationHelper.Get("Btn_MoveUp", "🔼 Move Up"),
                Style = (Style)FindResource("BtnDefault"),
                Height = 30,
                Margin = new Thickness(0, 0, 0, 6),
                FontSize = 11
            };
            Button btnDown = new Button
            {
                Content = LocalizationHelper.Get("Btn_MoveDown", "🔽 Move Down"),
                Style = (Style)FindResource("BtnDefault"),
                Height = 30,
                Margin = new Thickness(0, 0, 0, 6),
                FontSize = 11
            };
            Button btnRemove = new Button
            {
                Content = "🗑️ " + LocalizationHelper.Get("Btn_Remove", "Remove"),
                Style = (Style)FindResource("BtnDanger"),
                Height = 30,
                Margin = new Thickness(0, 0, 0, 12),
                FontSize = 11
            };
            Button btnRestore = new Button
            {
                Content = LocalizationHelper.Get("Btn_RestoreDefaults", "🔄 Restore Defaults"),
                Style = (Style)FindResource("BtnDefault"),
                Height = 30,
                FontSize = 10.5
            };

            spActions.Children.Add(btnAdd);
            spActions.Children.Add(btnEdit);
            spActions.Children.Add(btnUp);
            spActions.Children.Add(btnDown);
            spActions.Children.Add(btnRemove);
            spActions.Children.Add(btnRestore);
            Grid.SetColumn(spActions, 1);
            contentGrid.Children.Add(spActions);

            Grid.SetRow(contentGrid, 1);
            mainGrid.Children.Add(contentGrid);

            // Populate ListBox
            Action<int> refreshList = (selectIndex) =>
            {
                lstTasks.Items.Clear();
                if (_customShortcuts != null)
                {
                    for (int i = 0; i < _customShortcuts.Count; i++)
                    {
                        var it = _customShortcuts[i];
                        Grid itemGrid = new Grid { Margin = new Thickness(4, 5, 4, 5) };
                        itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                        itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                        TextBlock tbIcon = new TextBlock
                        {
                            Text = !string.IsNullOrWhiteSpace(it.Icon) ? it.Icon : "⚡",
                            FontSize = 14,
                            VerticalAlignment = VerticalAlignment.Center,
                            HorizontalAlignment = HorizontalAlignment.Center
                        };
                        Grid.SetColumn(tbIcon, 0);
                        itemGrid.Children.Add(tbIcon);

                        StackPanel spText = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                        TextBlock tbTitle = new TextBlock
                        {
                            Text = FormatShortcutButtonContent(it),
                            FontWeight = FontWeights.SemiBold,
                            FontSize = 11.5
                        };
                        tbTitle.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");

                        string sub = string.Equals(it.TargetType, "Section", StringComparison.OrdinalIgnoreCase)
                            ? LocalizationHelper.Get("Shortcut_Type_Section", "App Section") + " (" + it.TargetValue + ")"
                            : it.TargetValue;
                        if (!string.IsNullOrWhiteSpace(it.Arguments)) sub += " " + it.Arguments;

                        TextBlock tbSub = new TextBlock
                        {
                            Text = sub,
                            FontSize = 10,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        };
                        tbSub.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMuted");

                        spText.Children.Add(tbTitle);
                        spText.Children.Add(tbSub);
                        Grid.SetColumn(spText, 1);
                        itemGrid.Children.Add(spText);

                        ListBoxItem lbi = new ListBoxItem
                        {
                            Content = itemGrid,
                            Tag = it
                        };
                        lstTasks.Items.Add(lbi);
                    }
                }

                if (selectIndex >= 0 && selectIndex < lstTasks.Items.Count)
                {
                    lstTasks.SelectedIndex = selectIndex;
                    lstTasks.ScrollIntoView(lstTasks.SelectedItem);
                }
                else if (lstTasks.Items.Count > 0)
                {
                    lstTasks.SelectedIndex = 0;
                }
            };

            refreshList(0);

            // Double click to edit
            lstTasks.MouseDoubleClick += (s, e) =>
            {
                ListBoxItem lbi = lstTasks.SelectedItem as ListBoxItem;
                if (lbi != null && lbi.Tag is CustomShortcutItem)
                {
                    int curIdx = lstTasks.SelectedIndex;
                    ShowCustomShortcutDialog((CustomShortcutItem)lbi.Tag, dlg);
                    refreshList(curIdx);
                }
            };

            btnAdd.Click += (s, e) =>
            {
                ShowCustomShortcutDialog(null, dlg);
                refreshList(_customShortcuts != null ? _customShortcuts.Count - 1 : 0);
            };

            btnEdit.Click += (s, e) =>
            {
                ListBoxItem lbi = lstTasks.SelectedItem as ListBoxItem;
                if (lbi != null && lbi.Tag is CustomShortcutItem)
                {
                    int curIdx = lstTasks.SelectedIndex;
                    ShowCustomShortcutDialog((CustomShortcutItem)lbi.Tag, dlg);
                    refreshList(curIdx);
                }
            };

            btnUp.Click += (s, e) =>
            {
                int idx = lstTasks.SelectedIndex;
                if (_customShortcuts != null && idx > 0 && idx < _customShortcuts.Count)
                {
                    var temp = _customShortcuts[idx];
                    _customShortcuts[idx] = _customShortcuts[idx - 1];
                    _customShortcuts[idx - 1] = temp;
                    CustomShortcutsHelper.Save(_customShortcuts);
                    RenderCommonTasks();
                    refreshList(idx - 1);
                }
            };

            btnDown.Click += (s, e) =>
            {
                int idx = lstTasks.SelectedIndex;
                if (_customShortcuts != null && idx >= 0 && idx < _customShortcuts.Count - 1)
                {
                    var temp = _customShortcuts[idx];
                    _customShortcuts[idx] = _customShortcuts[idx + 1];
                    _customShortcuts[idx + 1] = temp;
                    CustomShortcutsHelper.Save(_customShortcuts);
                    RenderCommonTasks();
                    refreshList(idx + 1);
                }
            };

            btnRemove.Click += (s, e) =>
            {
                ListBoxItem lbi = lstTasks.SelectedItem as ListBoxItem;
                if (lbi != null && lbi.Tag is CustomShortcutItem)
                {
                    int curIdx = lstTasks.SelectedIndex;
                    var itemToRemove = (CustomShortcutItem)lbi.Tag;
                    _customShortcuts.Remove(itemToRemove);
                    CustomShortcutsHelper.Save(_customShortcuts);
                    RenderCommonTasks();
                    refreshList(Math.Min(curIdx, _customShortcuts.Count - 1));
                    Log(string.Format("[SHORTCUTS] Common task '{0}' removed.", itemToRemove.Title));
                }
            };

            btnRestore.Click += (s, e) =>
            {
                var res = OptiDialog.Show(dlg,
                    LocalizationHelper.Get("Msg_RestoreCommonTasksConfirm", "Do you want to reset Common Tasks to default factory shortcuts?"),
                    "OptiAssist", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (res == MessageBoxResult.Yes)
                {
                    _customShortcuts = CustomShortcutsHelper.CreateDefaultShortcuts();
                    CustomShortcutsHelper.Save(_customShortcuts);
                    RenderCommonTasks();
                    refreshList(0);
                    Log("[SHORTCUTS] Common tasks restored to defaults.");
                }
            };

            // Bottom Close Bar
            StackPanel spBottom = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };
            Button btnClose = new Button
            {
                Content = LocalizationHelper.Get("Btn_Close", "Close"),
                Style = (Style)FindResource("BtnDefault"),
                Height = 30,
                Padding = new Thickness(20, 0, 20, 0),
                FontSize = 11
            };
            btnClose.Click += (s, e) => dlg.Close();
            spBottom.Children.Add(btnClose);

            Grid.SetRow(spBottom, 2);
            mainGrid.Children.Add(spBottom);

            card.Child = mainGrid;
            dlg.Content = card;
            dlg.ShowDialog();
        }

        private string GetSectionDisplayLabel(string sectionId, out string defaultIcon)
        {
            defaultIcon = "⭐";
            if (string.IsNullOrEmpty(sectionId)) return "";

            switch (sectionId.ToLowerInvariant())
            {
                case "toolbox":
                    defaultIcon = "🧰";
                    return LocalizationHelper.Get("Task_Toolbox", "🧰 Toolbox").Replace("🧰", "").Trim();
                case "app-manager":
                    defaultIcon = "📦";
                    return LocalizationHelper.Get("Task_PostInstall", "📦 App Manager").Replace("📦", "").Trim();
                case "post-install-run":
                    defaultIcon = "🚀";
                    return LocalizationHelper.Get("Task_RunPostInstall", "🚀 Run Post-Install").Replace("🚀", "").Trim();
                case "maintenance-folder":
                    defaultIcon = "📁";
                    return LocalizationHelper.Get("Task_MaintenanceFolder", "📁 Maintenance Folder").Replace("📁", "").Trim();
                case "installers-folder":
                    defaultIcon = "📂";
                    return LocalizationHelper.Get("Task_InstallersFolder", "📂 Installers Folder").Replace("📂", "").Trim();
                case "chris-titus":
                    defaultIcon = "🚀";
                    return LocalizationHelper.Get("Task_ChrisTitus", "🚀 Chris Titus WinUtil").Replace("🚀", "").Trim();
                case "memory-diag":
                    defaultIcon = "🧠";
                    return LocalizationHelper.Get("Task_MemoryDiag", "🧠 Memory Diagnostic").Replace("🧠", "").Trim();
                case "dev-mgmt":
                    defaultIcon = "🖥️";
                    return LocalizationHelper.Get("Task_DevMgmt", "🖥️ Device Manager").Replace("🖥️", "").Trim();
                case "sys-dm":
                    defaultIcon = "⚙️";
                    return LocalizationHelper.Get("Task_SysDm", "⚙️ System Properties").Replace("⚙️", "").Trim();
                case "reboot-uefi":
                    defaultIcon = "⚡";
                    return LocalizationHelper.Get("Task_RebootBios", "⚡ Reboot to UEFI").Replace("⚡", "").Trim();
                case "windows-tools":
                    defaultIcon = "🛠️";
                    return LocalizationHelper.Get("Nav_Shortcuts", "🛠️  Windows Tools").Replace("🛠️", "").Trim();
                case "logs":
                    defaultIcon = "📜";
                    return LocalizationHelper.Get("Nav_Terminal", "📜  Logs").Replace("📜", "").Trim();
                case "settings":
                    defaultIcon = "⚙️";
                    return LocalizationHelper.Get("Nav_Settings", "⚙️  Settings").Replace("⚙️", "").Trim();
                case "about":
                    defaultIcon = "ℹ️";
                    return LocalizationHelper.Get("Nav_About", "ℹ️  About").Replace("ℹ️", "").Trim();
                case "system-cleaner":
                    defaultIcon = "🧹";
                    return LocalizationHelper.Get("Nav_SystemCleaner", "System Cleaner");
                case "startup-manager":
                    defaultIcon = "🚀";
                    return LocalizationHelper.Get("Nav_StartupManager", "Startup Manager");
                case "maintenance-report":
                    defaultIcon = "📋";
                    return LocalizationHelper.Get("Nav_MaintenanceReport", "Maintenance Report");
                case "toggle-theme":
                    defaultIcon = _isDarkMode ? "☀️" : "🌙";
                    return _isDarkMode ? LocalizationHelper.Get("Theme_Light", "Light Mode") : LocalizationHelper.Get("Theme_Dark", "Dark Mode");
                case "install-pc":
                    defaultIcon = "📥";
                    return LocalizationHelper.Get("Btn_InstallOnPC", "Install on PC");
            }

            if (_addons != null)
            {
                foreach (var a in _addons)
                {
                    if (string.Equals(a.Id, sectionId, StringComparison.OrdinalIgnoreCase))
                    {
                        defaultIcon = !string.IsNullOrEmpty(a.Icon) ? a.Icon : "🧩";
                        return a.Name;
                    }
                }
            }

            return sectionId;
        }

        private string FormatShortcutButtonContent(CustomShortcutItem item)
        {
            if (item == null) return "";
            string icon = !string.IsNullOrWhiteSpace(item.Icon) ? item.Icon.Trim() : "";
            string title = item.Title;

            if (string.Equals(item.TargetType, "Section", StringComparison.OrdinalIgnoreCase))
            {
                string defIcon;
                string secTitle = GetSectionDisplayLabel(item.TargetValue, out defIcon);
                if (string.IsNullOrWhiteSpace(title) ||
                    (!string.IsNullOrEmpty(item.Id) && item.Id.StartsWith("default-", StringComparison.OrdinalIgnoreCase)))
                {
                    title = secTitle;
                }
                if (string.IsNullOrWhiteSpace(icon)) icon = defIcon;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(icon)) icon = "⚡";
            }

            return string.Format("{0} {1}", icon, title).Trim();
        }

        private string GetCommonTaskTooltip(CustomShortcutItem item)
        {
            if (item == null) return "";
            if (string.Equals(item.TargetType, "Section", StringComparison.OrdinalIgnoreCase))
            {
                string sec = (item.TargetValue ?? "").Trim().ToLowerInvariant();
                switch (sec)
                {
                    case "post-install-run":
                        return LocalizationHelper.Get("Tooltip_TaskRunPostInstall", "Open App Manager and install all selected applications");
                    case "reboot-uefi":
                        return LocalizationHelper.Get("Tooltip_TaskRebootBios", "Restart computer directly into BIOS / UEFI");
                    case "toolbox":
                        return LocalizationHelper.Get("Tooltip_TaskToolbox", "Open Toolbox custom actions and tools");
                    case "app-manager":
                        return LocalizationHelper.Get("Tooltip_TaskPostInstall", "Go to application and installer manager");
                    case "memory-diag":
                        return LocalizationHelper.Get("Tooltip_TaskMemoryDiag", "Run Windows Memory Diagnostic tool");
                    case "dev-mgmt":
                        return LocalizationHelper.Get("Tooltip_TaskDevMgmt", "Open Windows Device Manager");
                    case "sys-dm":
                        return LocalizationHelper.Get("Tooltip_TaskSysDm", "Open System Properties dialog");
                    case "maintenance-folder":
                        return LocalizationHelper.Get("Tooltip_TaskMaintenanceFolder", "Open Maintenance Tools folder");
                    case "installers-folder":
                        return LocalizationHelper.Get("Tooltip_TaskInstallersFolder", "Open Installers folder");
                    case "chris-titus":
                        return LocalizationHelper.Get("Tooltip_TaskChrisTitus", "Run Chris Titus WinUtil in background");
                    case "toggle-theme":
                        return LocalizationHelper.Get("Tooltip_ToggleTheme", "Toggle between dark mode and light mode");
                    case "install-pc":
                        return LocalizationHelper.Get("Tooltip_InstallOnPC", "Install OptiAssist on this computer with Desktop and Start Menu shortcuts");
                }
                return string.Format("{0}: {1}", LocalizationHelper.Get("Shortcut_Type_Section", "App Section"), FormatShortcutButtonContent(item));
            }

            return !string.IsNullOrWhiteSpace(item.Arguments)
                ? string.Format("{0} {1}", item.TargetValue, item.Arguments)
                : item.TargetValue;
        }

        private void RenderCommonTasks()
        {
            if (ugCommonTasks == null || txtCommonTasksEmpty == null) return;

            ugCommonTasks.Children.Clear();

            // 1. Render configured custom shortcuts (deduplicated by built-in Section target)
            if (_customShortcuts != null)
            {
                HashSet<string> renderedSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (CustomShortcutItem item in _customShortcuts)
                {
                    if (string.Equals(item.TargetType, "Section", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrEmpty(item.TargetValue) &&
                        !renderedSections.Add(item.TargetValue.Trim()))
                    {
                        continue;
                    }

                    // Skip install-pc (now in Dashboard header) and toggle-theme (now in Dashboard header)
                    if (string.Equals(item.TargetType, "Section", StringComparison.OrdinalIgnoreCase) &&
                        (string.Equals(item.TargetValue, "toggle-theme", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(item.TargetValue, "install-pc", StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    // Hide portable-only shortcuts (Run Post-Install, Maintenance folder, Installers folder) when installed on PC,
                    // and always hide Maintenance/Installers folders when launched via PowerShell bootstrapper
                    if (string.Equals(item.TargetType, "Section", StringComparison.OrdinalIgnoreCase) &&
                        ((!IsPortableMode &&
                          (string.Equals(item.TargetValue, "post-install-run", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(item.TargetValue, "maintenance-folder", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(item.TargetValue, "installers-folder", StringComparison.OrdinalIgnoreCase))) ||
                         (IsPowerShellMode &&
                          (string.Equals(item.TargetValue, "maintenance-folder", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(item.TargetValue, "installers-folder", StringComparison.OrdinalIgnoreCase)))))
                    {
                        continue;
                    }

                    CustomShortcutItem currentItem = item;
                    string labelText = FormatShortcutButtonContent(currentItem);
                    string tooltipText = GetCommonTaskTooltip(currentItem);

                    Style btnStyle = (Style)FindResource("BtnDefault");
                    if (string.Equals(currentItem.TargetType, "Section", StringComparison.OrdinalIgnoreCase))
                    {
                        string sec = (currentItem.TargetValue ?? "").Trim().ToLowerInvariant();
                        if (sec == "post-install-run" || sec == "install-pc")
                        {
                            btnStyle = (Style)FindResource("BtnAccent");
                        }
                        else if (sec == "reboot-uefi")
                        {
                            btnStyle = (Style)FindResource("BtnDanger");
                        }
                    }

                    Button btn = new Button
                    {
                        Content = labelText,
                        Style = btnStyle,
                        Height = 34,
                        Margin = new Thickness(3),
                        FontSize = 11,
                        ToolTip = tooltipText
                    };
                    btn.Click += (s, e) => ExecuteCommonTask(currentItem, btn);

                    ContextMenu cm = new ContextMenu();
                    MenuItem miCustomize = new MenuItem { Header = LocalizationHelper.Get("Btn_Customize", "⚙️ Customize...") };
                    miCustomize.Click += (s, e) => ShowCustomizeCommonTasksDialog();
                    MenuItem miEdit = new MenuItem { Header = LocalizationHelper.Get("Shortcut_Menu_Edit", "✏️ Edit Task") };
                    miEdit.Click += (s, e) => ShowCustomShortcutDialog(currentItem);
                    MenuItem miRemove = new MenuItem { Header = LocalizationHelper.Get("Shortcut_Menu_Remove", "🗑️ Remove Task") };
                    miRemove.Click += (s, e) => RemoveCommonTask(currentItem);

                    cm.Items.Add(miCustomize);
                    cm.Items.Add(new Separator());
                    cm.Items.Add(miEdit);
                    cm.Items.Add(miRemove);
                    btn.ContextMenu = cm;

                    ugCommonTasks.Children.Add(btn);
                }
            }

            if (btnDashboardInstallPc != null)
            {
                btnDashboardInstallPc.Content = "📥 " + LocalizationHelper.Get("Btn_InstallOnPC", "Install on PC");
                btnDashboardInstallPc.ToolTip = LocalizationHelper.Get("Tooltip_InstallOnPC", "Install OptiAssist on this computer with Desktop and Start Menu shortcuts");
                btnDashboardInstallPc.Visibility = !AppDeploymentHelper.IsAppInstalled() ? Visibility.Visible : Visibility.Collapsed;
            }

            if (ugCommonTasks.Children.Count == 0)
            {
                txtCommonTasksEmpty.Visibility = Visibility.Visible;
                ugCommonTasks.Visibility = Visibility.Collapsed;
            }
            else
            {
                txtCommonTasksEmpty.Visibility = Visibility.Collapsed;
                ugCommonTasks.Visibility = Visibility.Visible;
            }
        }

        private void RemoveCommonTask(CustomShortcutItem item)
        {
            if (item == null || _customShortcuts == null) return;
            _customShortcuts.Remove(item);
            CustomShortcutsHelper.Save(_customShortcuts);
            RenderCommonTasks();
            Log(string.Format("[SHORTCUTS] Common task '{0}' removed.", item.Title));
        }

        private void ExecuteCommonTask(CustomShortcutItem item, Button runButton = null)
        {
            if (item == null) return;

            if (string.Equals(item.TargetType, "Section", StringComparison.OrdinalIgnoreCase))
            {
                string sec = (item.TargetValue ?? "").Trim().ToLowerInvariant();
                if (sec == "post-install-run")
                {
                    BtnRunPostInstallTask_Click(this, new RoutedEventArgs());
                    return;
                }
                if (sec == "reboot-uefi")
                {
                    BtnRebootBios_Click(this, new RoutedEventArgs());
                    return;
                }
                if (sec == "memory-diag")
                {
                    Log("[SHORTCUTS] Opening Windows Memory Diagnostic...");
                    ShortcutsHelper.OpenMemoryDiagnostic();
                    return;
                }
                if (sec == "dev-mgmt")
                {
                    Log("[SHORTCUTS] Opening Device Manager (devmgmt.msc)...");
                    ShortcutsHelper.OpenWindowsTool("devmgmt.msc");
                    return;
                }
                if (sec == "sys-dm")
                {
                    Log("[SHORTCUTS] Opening System Properties (sysdm.cpl)...");
                    ShortcutsHelper.OpenWindowsTool("sysdm.cpl");
                    return;
                }
                if (sec == "maintenance-folder")
                {
                    Log("[SHORTCUTS] Opening Maintenance folder...");
                    ShortcutsHelper.OpenMaintenanceFolder();
                    return;
                }
                if (sec == "installers-folder")
                {
                    Log("[SHORTCUTS] Opening Installers folder...");
                    ShortcutsHelper.OpenInstallersFolder();
                    return;
                }
                if (sec == "chris-titus")
                {
                    string script = "$OutputEncoding = [Console]::OutputEncoding = [System.Text.Encoding]::UTF8; irm https://christitus.com/win | iex";
                    string base64Cmd = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                    RunShortcutCommandInBackground(
                        "Chris Titus WinUtil",
                        "powershell.exe",
                        "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " + base64Cmd,
                        runButton);
                    return;
                }
                if (sec == "windows-tools")
                {
                    if (rbNavShortcuts != null)
                    {
                        rbNavShortcuts.IsChecked = true;
                        NavButton_Click(rbNavShortcuts, new RoutedEventArgs());
                    }
                    return;
                }
                if (sec == "logs")
                {
                    if (rbNavTerminal != null)
                    {
                        rbNavTerminal.IsChecked = true;
                        NavButton_Click(rbNavTerminal, new RoutedEventArgs());
                    }
                    return;
                }
                if (sec == "settings")
                {
                    if (rbNavSettings != null)
                    {
                        rbNavSettings.IsChecked = true;
                        NavButton_Click(rbNavSettings, new RoutedEventArgs());
                    }
                    return;
                }
                if (sec == "about")
                {
                    if (rbNavAbout != null)
                    {
                        rbNavAbout.IsChecked = true;
                        NavButton_Click(rbNavAbout, new RoutedEventArgs());
                    }
                    return;
                }
                if (sec == "toggle-theme")
                {
                    BtnToggleTheme_Click(this, new RoutedEventArgs());
                    RenderCommonTasks();
                    return;
                }
                if (sec == "install-pc")
                {
                    AppDeploymentHelper.ShowInstallDialog(this, Log);
                    RenderCommonTasks();
                    return;
                }

                NavigateToAddonModule(sec);
                return;
            }

            ExecuteCustomShortcutTarget(item, runButton);
        }

        private void ExecuteCustomShortcutTarget(CustomShortcutItem item, Button runButton = null)
        {
            if (item == null) return;

            string target = Environment.ExpandEnvironmentVariables(item.TargetValue ?? "").Trim();
            string args = (item.Arguments ?? "").Trim();

            // Folders and URLs open directly via ShellExecute
            if (Directory.Exists(target) ||
                target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                    Log(string.Format("[SHORTCUTS] Opened '{0}' -> {1}", item.Title, target));
                }
                catch (Exception ex)
                {
                    OptiDialog.Show(
                        string.Format(LocalizationHelper.Get("Shortcut_Msg_LaunchError", "Unable to launch shortcut '{0}':\n{1}"), item.Title, ex.Message),
                        "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                return;
            }

            // External applications, scripts, and commands follow background execution logic
            string fileName = target;
            string finalArgs = args;
            string ext = "";
            try { ext = Path.GetExtension(target).ToLowerInvariant(); } catch { }

            if (ext == ".ps1")
            {
                fileName = "powershell.exe";
                finalArgs = string.Format("-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{0}\" {1}", target, args).Trim();
            }
            else if (ext == ".bat" || ext == ".cmd")
            {
                fileName = "cmd.exe";
                finalArgs = string.Format("/c \"\"{0}\" {1}\"", target, args).Trim();
            }
            else if (target.StartsWith("powershell ", StringComparison.OrdinalIgnoreCase) ||
                     target.StartsWith("powershell.exe ", StringComparison.OrdinalIgnoreCase))
            {
                int firstSpace = target.IndexOf(' ');
                fileName = "powershell.exe";
                string inlineArgs = firstSpace > 0 ? target.Substring(firstSpace + 1).Trim() : "";
                finalArgs = ("-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden " + inlineArgs + " " + args).Trim();
            }
            else if (target.StartsWith("cmd ", StringComparison.OrdinalIgnoreCase) ||
                     target.StartsWith("cmd.exe ", StringComparison.OrdinalIgnoreCase))
            {
                int firstSpace = target.IndexOf(' ');
                fileName = "cmd.exe";
                string inlineArgs = firstSpace > 0 ? target.Substring(firstSpace + 1).Trim() : "";
                finalArgs = (inlineArgs + " " + args).Trim();
            }

            RunShortcutCommandInBackground(item.Title, fileName, finalArgs, runButton);
        }

        private void RunShortcutCommandInBackground(string title, string fileName, string arguments, Button runButton)
        {
            Log(string.Format("[SHORTCUTS] Starting '{0}' ({1} {2})...", title, fileName, arguments));

            object originalContent = runButton != null ? runButton.Content : null;
            if (runButton != null)
            {
                runButton.IsEnabled = false;
                runButton.Content = "⏳...";
            }

            ThreadPool.QueueUserWorkItem(state =>
            {
                int pid = 0;
                Exception startEx = null;
                bool isConsoleWrapper = fileName.EndsWith("powershell.exe", StringComparison.OrdinalIgnoreCase) ||
                                        fileName.EndsWith("cmd.exe", StringComparison.OrdinalIgnoreCase) ||
                                        fileName.Equals("powershell", StringComparison.OrdinalIgnoreCase) ||
                                        fileName.Equals("cmd", StringComparison.OrdinalIgnoreCase);

                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo
                    {
                        FileName = fileName,
                        Arguments = arguments,
                        WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                        CreateNoWindow = isConsoleWrapper,
                        WindowStyle = isConsoleWrapper ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal,
                        UseShellExecute = !isConsoleWrapper
                    };

                    if (isConsoleWrapper)
                    {
                        psi.RedirectStandardOutput = true;
                        psi.RedirectStandardError = true;
                    }

                    Process proc = new Process { StartInfo = psi };
                    if (isConsoleWrapper)
                    {
                        proc.OutputDataReceived += (s, e) =>
                        {
                            if (!string.IsNullOrEmpty(e.Data))
                            {
                                Log(string.Format("[SHORTCUTS:{0}] {1}", title, e.Data));
                            }
                        };
                        proc.ErrorDataReceived += (s, e) =>
                        {
                            if (!string.IsNullOrEmpty(e.Data))
                            {
                                Log(string.Format("[SHORTCUTS:{0}:ERR] {1}", title, e.Data));
                            }
                        };
                    }

                    proc.Start();
                    try { pid = proc.Id; } catch { }

                    if (isConsoleWrapper)
                    {
                        proc.BeginOutputReadLine();
                        proc.BeginErrorReadLine();
                    }

                    // Brief feedback pause like Toolbox fire-and-forget launch
                    proc.WaitForExit(1000);
                }
                catch (Exception ex)
                {
                    startEx = ex;
                }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (runButton != null)
                    {
                        runButton.IsEnabled = true;
                        runButton.Content = originalContent;
                    }

                    if (startEx != null)
                    {
                        Log(string.Format("[SHORTCUTS] ❌ Failed to start '{0}': {1}", title, startEx.Message));
                        OptiDialog.Show(
                            string.Format(LocalizationHelper.Get("Shortcut_Msg_LaunchError", "Unable to launch shortcut '{0}':\n{1}"), title, startEx.Message),
                            "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    else
                    {
                        Log(string.Format("[SHORTCUTS] ✔️ '{0}' launched in background (PID: {1}).", title, pid));
                    }
                }));
            });
        }

        private void NavigateToAddonModule(string addonId)
        {
            if (_addons != null)
            {
                foreach (AddonEntry addon in _addons)
                {
                    if (string.Equals(addon.Id, addonId, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!addon.IsEnabled)
                        {
                            addon.IsEnabled = true;
                            RebuildSidebarAddonsMenu();
                        }

                        if (addon.SidebarButton != null)
                        {
                            addon.SidebarButton.IsChecked = true;
                            NavButton_Click(addon.SidebarButton, new RoutedEventArgs());
                            return;
                        }
                    }
                }
            }
        }

        private void ShowCustomShortcutDialog(CustomShortcutItem existingItem, Window ownerWindow = null)
        {
            bool isEdit = existingItem != null;
            Window dlg = new Window
            {
                Title = isEdit
                    ? LocalizationHelper.Get("Shortcut_Dialog_EditTitle", "Edit Shortcut / Task")
                    : LocalizationHelper.Get("Shortcut_Dialog_AddTitle", "Add Shortcut / Task"),
                Width = 460,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = ownerWindow ?? this,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.SingleBorderWindow
            };
            dlg.SetResourceReference(Window.BackgroundProperty, "BrushBgPrimary");

            Border card = new Border
            {
                Margin = new Thickness(14),
                Padding = new Thickness(16),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1)
            };
            card.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
            card.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

            StackPanel sp = new StackPanel();

            TextBlock lblHeader = new TextBlock
            {
                Text = isEdit
                    ? "✏️ " + LocalizationHelper.Get("Shortcut_Dialog_EditTitle", "Edit Shortcut / Task")
                    : "➕ " + LocalizationHelper.Get("Shortcut_Dialog_AddTitle", "Add Shortcut / Task"),
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 12)
            };
            lblHeader.SetResourceReference(TextBlock.ForegroundProperty, "BrushAccent");
            sp.Children.Add(lblHeader);

            TextBlock lblType = new TextBlock
            {
                Text = LocalizationHelper.Get("Shortcut_Dialog_TypeLabel", "Shortcut Type:"),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 6)
            };
            lblType.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
            sp.Children.Add(lblType);

            StackPanel spRadios = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            RadioButton rbSection = new RadioButton
            {
                Content = LocalizationHelper.Get("Shortcut_Type_Section", "App Section / Module"),
                FontSize = 11,
                Margin = new Thickness(0, 0, 18, 0),
                IsChecked = !isEdit || string.Equals(existingItem.TargetType, "Section", StringComparison.OrdinalIgnoreCase)
            };
            rbSection.SetResourceReference(RadioButton.ForegroundProperty, "BrushTextPrimary");

            RadioButton rbCustom = new RadioButton
            {
                Content = LocalizationHelper.Get("Shortcut_Type_Custom", "Custom Program / Folder / URL"),
                FontSize = 11,
                IsChecked = isEdit && string.Equals(existingItem.TargetType, "Custom", StringComparison.OrdinalIgnoreCase)
            };
            rbCustom.SetResourceReference(RadioButton.ForegroundProperty, "BrushTextPrimary");

            spRadios.Children.Add(rbSection);
            spRadios.Children.Add(rbCustom);
            sp.Children.Add(spRadios);

            // Section Picker Panel
            StackPanel pnlSection = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            TextBlock lblSelectSection = new TextBlock
            {
                Text = LocalizationHelper.Get("Shortcut_Dialog_SelectSection", "Select Section or Module:"),
                FontSize = 11,
                Margin = new Thickness(0, 0, 0, 4)
            };
            lblSelectSection.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
            pnlSection.Children.Add(lblSelectSection);

            ComboBox cmbSections = new ComboBox { Height = 28, FontSize = 11 };
            string[] sectionIds = new string[]
            {
                "toolbox", "app-manager", "post-install-run",
                "maintenance-folder", "installers-folder", "chris-titus",
                "memory-diag", "dev-mgmt", "sys-dm", "reboot-uefi",
                "toggle-theme", "install-pc",
                "system-cleaner", "startup-manager",
                "windows-tools", "logs", "settings", "about"
            };
            foreach (string sid in sectionIds)
            {
                if (IsPowerShellMode &&
                    (string.Equals(sid, "maintenance-folder", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(sid, "installers-folder", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                string ic;
                string name = GetSectionDisplayLabel(sid, out ic);
                ComboBoxItem cbi = new ComboBoxItem
                {
                    Content = string.Format("{0}  {1}", ic, name),
                    Tag = sid
                };
                cmbSections.Items.Add(cbi);
                if (isEdit && string.Equals(existingItem.TargetValue, sid, StringComparison.OrdinalIgnoreCase))
                {
                    cmbSections.SelectedItem = cbi;
                }
            }

            // Also add any loaded external add-ons
            if (_addons != null)
            {
                foreach (var addon in _addons)
                {
                    bool exists = false;
                    foreach (ComboBoxItem existingCbi in cmbSections.Items)
                    {
                        if (string.Equals(existingCbi.Tag as string, addon.Id, StringComparison.OrdinalIgnoreCase))
                        {
                            exists = true;
                            break;
                        }
                    }
                    if (!exists)
                    {
                        ComboBoxItem cbi = new ComboBoxItem
                        {
                            Content = string.Format("{0}  {1}", !string.IsNullOrEmpty(addon.Icon) ? addon.Icon : "🧩", addon.Name),
                            Tag = addon.Id
                        };
                        cmbSections.Items.Add(cbi);
                        if (isEdit && string.Equals(existingItem.TargetValue, addon.Id, StringComparison.OrdinalIgnoreCase))
                        {
                            cmbSections.SelectedItem = cbi;
                        }
                    }
                }
            }

            if (cmbSections.SelectedIndex < 0 && cmbSections.Items.Count > 0)
            {
                cmbSections.SelectedIndex = 0;
            }
            pnlSection.Children.Add(cmbSections);
            sp.Children.Add(pnlSection);

            // Custom Target Panel
            StackPanel pnlCustom = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            TextBlock lblTarget = new TextBlock
            {
                Text = LocalizationHelper.Get("Shortcut_Dialog_TargetLabel", "Target Path, Command, Folder, or URL *:"),
                FontSize = 11,
                Margin = new Thickness(0, 0, 0, 4)
            };
            lblTarget.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
            pnlCustom.Children.Add(lblTarget);

            Grid targetGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            targetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            targetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            targetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBox txtTarget = new TextBox
            {
                Height = 28,
                FontSize = 11,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 2, 6, 2),
                Text = (isEdit && rbCustom.IsChecked == true) ? existingItem.TargetValue : ""
            };
            Grid.SetColumn(txtTarget, 0);
            targetGrid.Children.Add(txtTarget);

            Button btnBrowseFile = new Button
            {
                Content = "📄 " + LocalizationHelper.Get("Startup_Btn_Browse", "Browse..."),
                Style = (Style)FindResource("BtnDefault"),
                Height = 28,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(6, 0, 0, 0),
                FontSize = 10.5
            };
            Grid.SetColumn(btnBrowseFile, 1);
            targetGrid.Children.Add(btnBrowseFile);

            Button btnBrowseFolder = new Button
            {
                Content = "📁 " + LocalizationHelper.Get("Shortcut_Btn_Folder", "Folder..."),
                Style = (Style)FindResource("BtnDefault"),
                Height = 28,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(4, 0, 0, 0),
                FontSize = 10.5
            };
            Grid.SetColumn(btnBrowseFolder, 2);
            targetGrid.Children.Add(btnBrowseFolder);
            pnlCustom.Children.Add(targetGrid);

            TextBlock lblArgs = new TextBlock
            {
                Text = LocalizationHelper.Get("Shortcut_Dialog_ArgsLabel", "Arguments (optional):"),
                FontSize = 11,
                Margin = new Thickness(0, 0, 0, 4)
            };
            lblArgs.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
            pnlCustom.Children.Add(lblArgs);

            TextBox txtArgs = new TextBox
            {
                Height = 28,
                FontSize = 11,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 2, 6, 2),
                Text = isEdit ? (existingItem.Arguments ?? "") : ""
            };
            pnlCustom.Children.Add(txtArgs);
            sp.Children.Add(pnlCustom);

            // Title & Icon Row
            Grid nameIconGrid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            nameIconGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            nameIconGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel spIcon = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            TextBlock lblIcon = new TextBlock
            {
                Text = LocalizationHelper.Get("Shortcut_Dialog_IconLabel", "Icon:"),
                FontSize = 11,
                Margin = new Thickness(0, 0, 0, 4)
            };
            lblIcon.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
            TextBox txtIcon = new TextBox
            {
                Height = 28,
                FontSize = 12,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Text = isEdit ? existingItem.Icon : "🧰"
            };
            spIcon.Children.Add(lblIcon);
            spIcon.Children.Add(txtIcon);
            Grid.SetColumn(spIcon, 0);
            nameIconGrid.Children.Add(spIcon);

            StackPanel spName = new StackPanel();
            TextBlock lblName = new TextBlock
            {
                Text = LocalizationHelper.Get("Shortcut_Dialog_NameLabel", "Display Name *:"),
                FontSize = 11,
                Margin = new Thickness(0, 0, 0, 4)
            };
            lblName.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
            TextBox txtName = new TextBox
            {
                Height = 28,
                FontSize = 11,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 2, 6, 2),
                Text = isEdit ? existingItem.Title : ""
            };
            spName.Children.Add(lblName);
            spName.Children.Add(txtName);
            Grid.SetColumn(spName, 1);
            nameIconGrid.Children.Add(spName);
            sp.Children.Add(nameIconGrid);

            Action syncSelectionToFields = () =>
            {
                if (rbSection.IsChecked == true)
                {
                    pnlSection.Visibility = Visibility.Visible;
                    pnlCustom.Visibility = Visibility.Collapsed;
                    ComboBoxItem sel = cmbSections.SelectedItem as ComboBoxItem;
                    if (sel != null && sel.Tag != null)
                    {
                        string ic;
                        string nm = GetSectionDisplayLabel(sel.Tag.ToString(), out ic);
                        txtIcon.Text = ic;
                        txtName.Text = nm;
                    }
                }
                else
                {
                    pnlSection.Visibility = Visibility.Collapsed;
                    pnlCustom.Visibility = Visibility.Visible;
                    if (!isEdit && (string.IsNullOrWhiteSpace(txtIcon.Text) || txtIcon.Text == "🧰"))
                    {
                        txtIcon.Text = "⚡";
                    }
                }
            };

            if (!isEdit)
            {
                syncSelectionToFields();
            }
            else
            {
                pnlSection.Visibility = rbSection.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                pnlCustom.Visibility = rbCustom.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            }

            rbSection.Checked += (s, e) => syncSelectionToFields();
            rbCustom.Checked += (s, e) =>
            {
                pnlSection.Visibility = Visibility.Collapsed;
                pnlCustom.Visibility = Visibility.Visible;
                if (string.IsNullOrWhiteSpace(txtName.Text) || cmbSections.SelectedItem != null)
                {
                    if (!isEdit) txtName.Text = "";
                }
                txtIcon.Text = "⚡";
            };
            cmbSections.SelectionChanged += (s, e) =>
            {
                if (rbSection.IsChecked == true) syncSelectionToFields();
            };

            btnBrowseFile.Click += (s, e) =>
            {
                var ofd = new Microsoft.Win32.OpenFileDialog();
                ofd.Filter = "All Files (*.*)|*.*|Programs (*.exe;*.bat;*.cmd;*.ps1;*.msc)|*.exe;*.bat;*.cmd;*.ps1;*.msc";
                if (ofd.ShowDialog(dlg) == true)
                {
                    txtTarget.Text = ofd.FileName;
                    if (string.IsNullOrWhiteSpace(txtName.Text))
                    {
                        txtName.Text = Path.GetFileNameWithoutExtension(ofd.FileName);
                    }
                }
            };

            btnBrowseFolder.Click += (s, e) =>
            {
                using (var fbd = new System.Windows.Forms.FolderBrowserDialog())
                {
                    if (fbd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        txtTarget.Text = fbd.SelectedPath;
                        if (string.IsNullOrWhiteSpace(txtName.Text))
                        {
                            txtName.Text = new DirectoryInfo(fbd.SelectedPath).Name;
                        }
                        txtIcon.Text = "📁";
                    }
                }
            };

            // Bottom Action Buttons
            StackPanel spBtns = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            Button btnCancel = new Button
            {
                Content = LocalizationHelper.Get("Btn_Cancel", "Cancel"),
                Style = (Style)FindResource("BtnDefault"),
                Height = 30,
                Padding = new Thickness(14, 0, 14, 0),
                Margin = new Thickness(0, 0, 8, 0)
            };
            btnCancel.Click += (s, e) => dlg.Close();
            spBtns.Children.Add(btnCancel);

            Button btnSave = new Button
            {
                Content = LocalizationHelper.Get("Startup_Btn_Save", "Save"),
                Style = (Style)FindResource("BtnAccent"),
                Height = 30,
                Padding = new Thickness(18, 0, 18, 0)
            };
            btnSave.Click += (s, e) =>
            {
                bool isSec = rbSection.IsChecked == true;
                string targetVal = "";
                if (isSec)
                {
                    ComboBoxItem sel = cmbSections.SelectedItem as ComboBoxItem;
                    if (sel != null && sel.Tag != null) targetVal = sel.Tag.ToString();
                }
                else
                {
                    targetVal = txtTarget.Text.Trim();
                }

                if (string.IsNullOrWhiteSpace(targetVal))
                {
                    OptiDialog.Show(
                        LocalizationHelper.Get("Shortcut_Msg_Required", "Please specify a valid target path or select an app section."),
                        "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                string titleVal = txtName.Text.Trim();
                if (string.IsNullOrWhiteSpace(titleVal))
                {
                    if (isSec)
                    {
                        string ic;
                        titleVal = GetSectionDisplayLabel(targetVal, out ic);
                    }
                    else
                    {
                        titleVal = targetVal;
                    }
                }

                string iconVal = string.IsNullOrWhiteSpace(txtIcon.Text) ? (isSec ? "⭐" : "⚡") : txtIcon.Text.Trim();

                if (isEdit)
                {
                    existingItem.Title = titleVal;
                    existingItem.Icon = iconVal;
                    existingItem.TargetType = isSec ? "Section" : "Custom";
                    existingItem.TargetValue = targetVal;
                    existingItem.Arguments = isSec ? "" : txtArgs.Text.Trim();
                }
                else
                {
                    CustomShortcutItem newItem = new CustomShortcutItem
                    {
                        Title = titleVal,
                        Icon = iconVal,
                        TargetType = isSec ? "Section" : "Custom",
                        TargetValue = targetVal,
                        Arguments = isSec ? "" : txtArgs.Text.Trim()
                    };
                    if (_customShortcuts == null) _customShortcuts = new List<CustomShortcutItem>();
                    _customShortcuts.Add(newItem);
                }

                CustomShortcutsHelper.Save(_customShortcuts);
                RenderCommonTasks();
                dlg.Close();
            };
            spBtns.Children.Add(btnSave);

            sp.Children.Add(spBtns);
            card.Child = sp;
            dlg.Content = card;
            dlg.ShowDialog();
        }
        #endregion
        #endregion

        #region ADD-ONS & MODULES MANAGEMENT (IOptiAssistHost)
        public string GetLocalizedString(string key, string fallback)
        {
            return LocalizationHelper.Get(key, fallback);
        }

        public string CurrentLanguage
        {
            get { return _settings != null && !string.IsNullOrEmpty(_settings.Language) ? _settings.Language : "en-US"; }
        }

        public AppSettings Settings
        {
            get { return _settings; }
        }

        public HardwareSummary Hardware
        {
            get { return _hardware; }
        }

        public PlatformInfo Platform
        {
            get { return PlatformDiagnostic.Platform; }
        }

        public PlatformDiagnosticSnapshot PlatformDiagnostic
        {
            get
            {
                string ov = _settings != null ? _settings.DebloaterProfileOverride : null;
                return PlatformDiagnosticService.Instance.GetSnapshot(false, ov);
            }
        }

        public void SaveSettings()
        {
            if (_settings != null)
            {
                SettingsHelper.Save(_settings);
            }
        }

        private void ReloadAddonsList()
        {
            try
            {
                List<string> disabled = _settings != null && _settings.DisabledAddons != null ? _settings.DisabledAddons : new List<string>();
                List<string> order = _settings != null && _settings.ModuleOrder != null ? _settings.ModuleOrder : new List<string>();
                List<AddonEntry> list = AddonHelper.LoadDiscoveredAddons(this, disabled)
                    .OrderBy(a => AddonHelper.GetModuleSortOrder(a.Id, order))
                    .ThenBy(a => a.Name)
                    .ToList();
                _addons = new ObservableCollection<AddonEntry>(list);
                if (icAddonsList != null) icAddonsList.ItemsSource = _addons;
                if (icAboutAddonsList != null) icAboutAddonsList.ItemsSource = _addons;

                RebuildSidebarAddonsMenu();
            }
            catch (Exception ex)
            {
                Log("[ADDONS RELOAD ERROR] " + ex.Message);
            }
        }

        private void RebuildSidebarAddonsMenu()
        {
            if (pnlSidebarAddons == null) return;

            string previouslySelectedAddonId = null;
            foreach (object child in pnlSidebarAddons.Children)
            {
                RadioButton existingRb = child as RadioButton;
                if (existingRb != null && existingRb.IsChecked == true && existingRb.Tag is AddonEntry)
                {
                    previouslySelectedAddonId = ((AddonEntry)existingRb.Tag).Id;
                    break;
                }
            }

            pnlSidebarAddons.Children.Clear();

            if (_addons == null) return;

            List<string> order = _settings != null && _settings.ModuleOrder != null ? _settings.ModuleOrder : new List<string>();
            var sortedAddons = _addons
                .OrderBy(a => AddonHelper.GetModuleSortOrder(a.Id, order))
                .ThenBy(a => a.Name)
                .ToList();

            bool restoredActiveAddon = false;
            foreach (AddonEntry entry in sortedAddons)
            {
                entry.ActiveLabel = LocalizationHelper.Get("Addons_Label_Active", "Active");
                entry.RemoveLabel = LocalizationHelper.Get("Btn_RemoveAddon", "🗑️ Remove");

                if (!entry.IsEnabled) continue;

                RadioButton rb = new RadioButton();
                rb.Style = (Style)FindResource("BtnNav");
                rb.GroupName = "SidebarNavGroup";
                rb.Tag = entry;
                rb.Content = string.Format("{0}  {1}", entry.Icon, entry.Name);
                rb.Click += NavButton_Click;

                entry.SidebarButton = rb;
                pnlSidebarAddons.Children.Add(rb);

                if (!string.IsNullOrEmpty(previouslySelectedAddonId) &&
                    string.Equals(entry.Id, previouslySelectedAddonId, StringComparison.OrdinalIgnoreCase))
                {
                    rb.IsChecked = true;
                    restoredActiveAddon = true;
                    if (string.Equals(entry.Id, "system-cleaner", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(entry.Id, "toolbox", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(entry.Id, "hardware-monitor", StringComparison.OrdinalIgnoreCase))
                    {
                        scrollViewerContent.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                    }
                    else
                    {
                        scrollViewerContent.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                    }
                    if (panelAddonHost != null)
                    {
                        panelAddonHost.Children.Clear();
                        UIElement view = entry.GetOrCreateView();
                        if (view != null) panelAddonHost.Children.Add(view);
                    }
                }
            }

            // If an add-on was active in the main view and got disabled or removed, fall back to Settings or Dashboard
            if (!string.IsNullOrEmpty(previouslySelectedAddonId) && !restoredActiveAddon)
            {
                if (panelAddonHost != null)
                {
                    panelAddonHost.Children.Clear();
                    panelAddonHost.Visibility = Visibility.Collapsed;
                }
                if (rbNavSettings != null && panelSettings != null && panelSettings.Visibility == Visibility.Visible)
                {
                    rbNavSettings.IsChecked = true;
                }
                else if (rbNavDashboard != null)
                {
                    rbNavDashboard.IsChecked = true;
                    scrollViewerContent.Visibility = Visibility.Visible;
                    panelDashboard.Visibility = Visibility.Visible;
                }
            }
        }

        public bool NavigateToAddon(string addonId)
        {
            if (_addons == null) return false;
            foreach (AddonEntry entry in _addons)
            {
                if (entry != null && string.Equals(entry.Id, addonId, StringComparison.OrdinalIgnoreCase))
                {
                    if (entry.SidebarButton != null)
                    {
                        entry.SidebarButton.IsChecked = true;
                        NavButton_Click(entry.SidebarButton, new RoutedEventArgs());
                        return true;
                    }
                }
            }
            return false;
        }

        private void BtnTaskToolbox_Click(object sender, RoutedEventArgs e)
        {
            if (!NavigateToAddon("toolbox"))
            {
                Log("[Toolbox] Module not loaded or disabled in Settings.");
            }
        }

        private void BtnAddAddon_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog();
                dlg.Title = LocalizationHelper.Get("Btn_AddAddon", "➕ Add Module (.dll)");
                dlg.Filter = "OptiAssist Module DLL (*.dll)|*.dll";
                dlg.CheckFileExists = true;

                if (dlg.ShowDialog() == true)
                {
                    string installedAddonName;
                    string errorMsg;
                    bool ok = AddonHelper.InstallAddonFromDll(dlg.FileName, this, out installedAddonName, out errorMsg);
                    if (ok)
                    {
                        Log("[ADDON] Installed module from: " + dlg.FileName);
                        ReloadAddonsList();
                        OptiDialog.Show(
                            LocalizationHelper.Get("Msg_AddonAdded", "Module (.dll) successfully added and integrated into OptiAssist!"),
                            "OptiAssist",
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                    }
                    else
                    {
                        Log("[ADDON ERROR] Failed to install module: " + errorMsg);
                        OptiDialog.Show(
                            string.Format(LocalizationHelper.Get("Msg_AddonAddError", "Could not load or install the selected DLL module:\n{0}"), errorMsg),
                            "OptiAssist",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                Log("[ADDON ADD ERROR] " + ex.Message);
            }
        }

        private void BtnRemoveAddon_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            AddonEntry entry = btn != null ? btn.DataContext as AddonEntry : null;
            if (entry == null) return;

            string confirmMsg = string.Format(
                LocalizationHelper.Get("Msg_RemoveAddonConfirm", "Are you sure you want to remove the module '{0}' ({1})?\n\nThis will delete its DLL from Config\\Addons and remove it from the sidebar."),
                entry.Name,
                entry.DisplayPath);

            MessageBoxResult res = OptiDialog.Show(confirmMsg, "OptiAssist", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (res != MessageBoxResult.Yes) return;

            string errorMsg;
            if (AddonHelper.RemoveAddon(entry, out errorMsg))
            {
                if (_settings != null && _settings.DisabledAddons != null && _settings.DisabledAddons.Contains(entry.Id))
                {
                    _settings.DisabledAddons.Remove(entry.Id);
                    SettingsHelper.Save(_settings);
                }

                Log(string.Format("[ADDON] Removed module '{0}' ({1}).", entry.Name, entry.Id));
                ReloadAddonsList();

                OptiDialog.Show(
                    LocalizationHelper.Get("Msg_AddonRemoved", "Module removed successfully."),
                    "OptiAssist",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            else
            {
                Log("[ADDON REMOVE ERROR] " + errorMsg);
                OptiDialog.Show(
                    string.Format(LocalizationHelper.Get("Msg_AddonRemoveError", "Failed to remove module:\n{0}"), errorMsg),
                    "OptiAssist",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void BtnOpenAddonsFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string dir = AddonHelper.GetAddonsDirectory();
                Process.Start("explorer.exe", dir);
                Log("[ADDON] Opening Add-ons directory: " + dir);
            }
            catch (Exception ex)
            {
                Log("[ADDON ERROR] Could not open directory: " + ex.Message);
            }
        }

        private void BtnReloadAddons_Click(object sender, RoutedEventArgs e)
        {
            ReloadAddonsList();
            Log("[ADDON] Add-ons list and sidebar modules reloaded.");
        }

        private void BtnMoveAddonUp_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            AddonEntry entry = btn != null ? btn.DataContext as AddonEntry : null;
            MoveAddonOrder(entry, -1);
        }

        private void BtnMoveAddonDown_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            AddonEntry entry = btn != null ? btn.DataContext as AddonEntry : null;
            MoveAddonOrder(entry, 1);
        }

        private void MoveAddonOrder(AddonEntry entry, int delta)
        {
            if (entry == null || _addons == null || _addons.Count < 2) return;
            int oldIndex = _addons.IndexOf(entry);
            int newIndex = oldIndex + delta;
            if (oldIndex < 0 || newIndex < 0 || newIndex >= _addons.Count) return;

            _addons.Move(oldIndex, newIndex);

            if (_settings != null)
            {
                _settings.ModuleOrder = _addons
                    .Where(a => !string.IsNullOrEmpty(a.Id))
                    .Select(a => a.Id)
                    .ToList();
                SettingsHelper.Save(_settings);
            }

            RebuildSidebarAddonsMenu();
            Log(string.Format("[ADDON] Reordered module '{0}' to position {1}.", entry.Name, newIndex + 1));
        }

        private void AddonEnableCheckbox_Click(object sender, RoutedEventArgs e)
        {
            CheckBox cb = sender as CheckBox;
            AddonEntry entry = cb != null ? cb.DataContext as AddonEntry : null;
            if (entry != null && _settings != null)
            {
                if (!entry.CanModify)
                {
                    cb.IsChecked = true;
                    entry.IsEnabled = true;
                    return;
                }
                if (_settings.DisabledAddons == null) _settings.DisabledAddons = new List<string>();
                if (cb.IsChecked == true)
                {
                    entry.IsEnabled = true;
                    if (_settings.DisabledAddons.Contains(entry.Id))
                    {
                        _settings.DisabledAddons.Remove(entry.Id);
                    }
                }
                else
                {
                    entry.IsEnabled = false;
                    if (!_settings.DisabledAddons.Contains(entry.Id))
                    {
                        _settings.DisabledAddons.Add(entry.Id);
                    }
                }
                SettingsHelper.Save(_settings);
                RebuildSidebarAddonsMenu();
                Log(string.Format("[ADDON] Module '{0}' ({1}) is now {2}.", entry.Name, entry.Id, cb.IsChecked == true ? "Enabled" : "Disabled"));
            }
        }
        #endregion

        #region SETTINGS & LOCALIZATION
        private bool _isUpdatingLanguageCombo = false;

        private void CmbSettingsLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingLanguageCombo) return;
            ComboBoxItem item = cmbSettingsLanguage != null ? cmbSettingsLanguage.SelectedItem as ComboBoxItem : null;
            if (item != null && item.Tag != null)
            {
                string code = item.Tag.ToString();
                SetLanguage(code);
            }
        }

        private void BtnLangPt_Click(object sender, RoutedEventArgs e)
        {
            SetLanguage("pt-BR");
        }

        private void BtnLangEn_Click(object sender, RoutedEventArgs e)
        {
            SetLanguage("en-US");
        }

        public void SetLanguage(string langCode)
        {
            if (_settings == null) _settings = new AppSettings();
            _settings.Language = langCode;
            SettingsHelper.Save(_settings);
            ApplyLanguage(langCode);
            Log(string.Format("[LANGUAGE] Language changed to {0} and saved in Config\\settings.json.", langCode));
        }

        public void ApplyLanguage(string langCode)
        {
            if (string.IsNullOrWhiteSpace(langCode)) langCode = "en-US";
            LocalizationHelper.LoadLanguage(langCode);

            // 0. Window Title & Header Controls
            this.Title = LocalizationHelper.Get("App_Title", "OptiAssist");
            if (btnToggleSidebar != null) btnToggleSidebar.ToolTip = LocalizationHelper.Get("Tooltip_ToggleSidebar", "Toggle Sidebar");

            // 1. Sidebar Navigation
            if (rbNavDashboard != null) rbNavDashboard.Content = LocalizationHelper.Get("Nav_Dashboard", "💻  Dashboard");
            if (rbNavShortcuts != null) rbNavShortcuts.Content = LocalizationHelper.Get("Nav_Shortcuts", "🛠️  Windows Tools");
            if (rbNavTerminal != null) rbNavTerminal.Content = ">_  Terminal";
            if (rbNavSettings != null) rbNavSettings.Content = LocalizationHelper.Get("Nav_Settings", "⚙️  Settings");
            if (rbNavAbout != null) rbNavAbout.Content = LocalizationHelper.Get("Nav_About", "ℹ️  About");

            // 2. Overview (Dashboard)
            if (txtDashboardTitle != null) txtDashboardTitle.Text = LocalizationHelper.Get("Dashboard_Title", "Welcome to OptiAssist!");
            if (txtDashboardSubtitle != null)
            {
                txtDashboardSubtitle.Text = "";
                txtDashboardSubtitle.Visibility = Visibility.Collapsed;
            }
            if (txtHwCardTitle != null) txtHwCardTitle.Text = LocalizationHelper.Get("Card_Hardware_ShortTitle", "Hardware Info");
            if (txtHwCardSubtitle != null) txtHwCardSubtitle.Text = LocalizationHelper.Get("Card_Hardware_Subtitle", "Processor, Board, RAM & GPU");
            if (txtOsCardTitle != null) txtOsCardTitle.Text = LocalizationHelper.Get("Card_Os_ShortTitle", "Operating System");
            if (txtOsCardSubtitle != null) txtOsCardSubtitle.Text = LocalizationHelper.Get("Card_Os_Subtitle", "OS Information");
            if (txtStorageCardTitle != null) txtStorageCardTitle.Text = LocalizationHelper.Get("Card_Storage_ShortTitle", "Storage");
            if (txtStorageCardSubtitle != null) txtStorageCardSubtitle.Text = LocalizationHelper.Get("Card_Storage_Subtitle", "Disk Information");
            if (txtRecommendationsTitle != null) txtRecommendationsTitle.Text = LocalizationHelper.Get("Card_Recommendations_ShortTitle", "Recommendations");
            if (txtRecommendationsSubtitle != null) txtRecommendationsSubtitle.Text = LocalizationHelper.Get("Card_Recommendations_Subtitle", "System & Hardware Advice");
            if (lblSerialTag != null) lblSerialTag.Text = LocalizationHelper.Get("Label_SerialNumber", "Serial Number: ");
            if (btnCopySerial != null)
            {
                btnCopySerial.Content = LocalizationHelper.Get("Btn_Copy", "📋 Copy");
                btnCopySerial.ToolTip = LocalizationHelper.Get("Tooltip_CopySerial", "Copy serial number to clipboard");
            }
            if (lblMachineNameTag != null) lblMachineNameTag.Text = LocalizationHelper.Get("Label_DeviceName", "Device Name:");
            if (txtCommonTasksTitle != null) txtCommonTasksTitle.Text = LocalizationHelper.Get("Card_CommonTasks_Title", "⚡ Common Tasks");
            if (btnCustomizeCommonTasks != null)
            {
                bool isPtLoc = (LocalizationHelper.CurrentLanguage ?? "").StartsWith("pt", StringComparison.OrdinalIgnoreCase);
                btnCustomizeCommonTasks.Content = isPtLoc ? "⚙️ Personalizar Tarefas Comuns..." : "⚙️ Personalize Common Tasks...";
                btnCustomizeCommonTasks.ToolTip = LocalizationHelper.Get("Tooltip_CustomizeCommonTasks", "Customize common tasks, add new shortcuts, reorganize or remove buttons");
                btnCustomizeCommonTasks.Visibility = IsPowerShellMode ? Visibility.Collapsed : Visibility.Visible;
            }
            if (txtCommonTasksEmpty != null)
            {
                txtCommonTasksEmpty.Text = LocalizationHelper.Get("Dashboard_CommonTasks_Empty", "No common tasks configured. Click 'Customize' to add or restore default tasks.");
            }
            RenderCommonTasks();

            // 5. Windows Administrative Tools
            if (txtToolsTitle != null) txtToolsTitle.Text = LocalizationHelper.Get("Nav_Shortcuts", "🛠️  Windows Tools");
            if (txtToolsSubtitle != null) txtToolsSubtitle.Text = LocalizationHelper.Get("Tools_Subtitle", "Quick access to primary management consoles and native system utilities");
            if (txtAdminToolsTitle != null) txtAdminToolsTitle.Text = LocalizationHelper.Get("Tools_Section_Title", "🛠️ Administrative Tools");
            if (btnDevMgmtTool != null) btnDevMgmtTool.Content = LocalizationHelper.Get("Tool_DevMgmt", "Device Manager");
            if (btnNetplwiz != null) btnNetplwiz.Content = LocalizationHelper.Get("Tool_Netplwiz", "User Accounts");
            if (btnDiskMgmt != null) btnDiskMgmt.Content = LocalizationHelper.Get("Tool_DiskMgmt", "Disk Management");
            if (btnControl != null) btnControl.Content = LocalizationHelper.Get("Tool_Control", "Classic Control Panel");
            if (btnMsinfo != null) btnMsinfo.Content = LocalizationHelper.Get("Tool_Msinfo", "System Information");
            if (btnWinver != null) btnWinver.Content = LocalizationHelper.Get("Tool_Winver", "About Windows");
            if (btnMsconfig != null) btnMsconfig.Content = LocalizationHelper.Get("Tool_Msconfig", "MSCONFIG Tool");
            if (btnSysDmTool != null) btnSysDmTool.Content = LocalizationHelper.Get("Tool_SysDm", "System Properties");
            if (btnNcpa != null) btnNcpa.Content = LocalizationHelper.Get("Tool_Ncpa", "Network Connections");
            if (btnOptionalFeatures != null) btnOptionalFeatures.Content = LocalizationHelper.Get("Tool_OptionalFeatures", "Windows Features");
            if (btnRegedit != null) btnRegedit.Content = LocalizationHelper.Get("Tool_Regedit", "Registry Editor");
            if (btnTaskmgr != null) btnTaskmgr.Content = LocalizationHelper.Get("Tool_Taskmgr", "Task Manager");
            if (btnResmon != null) btnResmon.Content = LocalizationHelper.Get("Tool_Resmon", "Resource Monitor");
            if (btnMemoryDiagTool != null) btnMemoryDiagTool.Content = LocalizationHelper.Get("Tool_MemoryDiag", "Memory Diagnostic");
            if (btnRelMon != null) btnRelMon.Content = LocalizationHelper.Get("Tool_Reliability", "Reliability Monitor");
            if (btnEventVwr != null) btnEventVwr.Content = LocalizationHelper.Get("Tool_EventVwr", "Event Viewer");
            if (txtBtnGpeditText != null) txtBtnGpeditText.Text = LocalizationHelper.Get("Tool_Gpedit", "GPEDIT Tool (Pro/Ent)");
            if (btnGpedit != null) btnGpedit.ToolTip = LocalizationHelper.Get("Tooltip_Gpedit", "Group Policy Editor (gpedit.msc) - Available in Windows Pro & Enterprise editions");
            if (btnServicesTool != null)
            {
                btnServicesTool.Content = LocalizationHelper.Get("Tool_Services", "Windows Services");
                btnServicesTool.ToolTip = LocalizationHelper.Get("Tooltip_ToolServices", "Windows Services console (services.msc)");
            }
            if (btnDateTimeTool != null)
            {
                btnDateTimeTool.Content = LocalizationHelper.Get("Tool_DateTime", "Date & Time");
                btnDateTimeTool.ToolTip = LocalizationHelper.Get("Tooltip_ToolDateTime", "Windows Date & Time administrative settings (timedate.cpl)");
            }
            if (btnCleanmgrTool != null)
            {
                btnCleanmgrTool.Content = LocalizationHelper.Get("Tool_Cleanmgr", "Disk Cleanup");
                btnCleanmgrTool.ToolTip = LocalizationHelper.Get("Tooltip_ToolCleanmgr", "Windows Disk Cleanup utility (cleanmgr.exe)");
            }
            if (btnDfrguiTool != null)
            {
                btnDfrguiTool.Content = LocalizationHelper.Get("Tool_Dfrgui", "Drive Optimizer");
                btnDfrguiTool.ToolTip = LocalizationHelper.Get("Tooltip_ToolDfrgui", "Windows Drive Optimizer and Defragmenter (dfrgui.exe)");
            }
            if (btnFirewallTool != null)
            {
                btnFirewallTool.Content = LocalizationHelper.Get("Tool_Firewall", "Windows Firewall");
                btnFirewallTool.ToolTip = LocalizationHelper.Get("Tooltip_ToolFirewall", "Windows Defender Firewall with Advanced Security (wf.msc)");
            }
            if (btnOskTool != null)
            {
                btnOskTool.Content = LocalizationHelper.Get("Tool_Osk", "On-Screen Keyboard");
                btnOskTool.ToolTip = LocalizationHelper.Get("Tooltip_ToolOsk", "Windows On-Screen Keyboard utility (osk.exe)");
            }
            if (btnOpenMaintenanceFolderTool != null)
            {
                btnOpenMaintenanceFolderTool.Content = LocalizationHelper.Get("Btn_OpenMaintenanceFolder", "📁 Maintenance Tools");
                btnOpenMaintenanceFolderTool.ToolTip = LocalizationHelper.Get("Tooltip_OpenMaintenanceFolder", "Access local Maintenance folder containing portable tools");
                btnOpenMaintenanceFolderTool.Visibility = (IsPortableMode && !IsPowerShellMode) ? Visibility.Visible : Visibility.Collapsed;
            }

            if (cardSettingsPersonalize != null)
            {
                cardSettingsPersonalize.Visibility = IsPowerShellMode ? Visibility.Collapsed : Visibility.Visible;
            }
            if (cardSettingsAddons != null)
            {
                cardSettingsAddons.Visibility = IsPowerShellMode ? Visibility.Collapsed : Visibility.Visible;
            }

            // 5.5. Add-ons & Modular Plugins Management (in Settings + Dynamic Sidebar Modules)
            if (txtAddonsManagerTitle != null) txtAddonsManagerTitle.Text = LocalizationHelper.Get("Addons_Manager_Title", "🧩 Modular Add-ons & Plugins");
            if (txtAddonsManagerSubtitle != null) txtAddonsManagerSubtitle.Text = LocalizationHelper.Get("Addons_Manager_Subtitle", "Add, enable, disable, or remove modular DLL plugins stored in Config\\Addons. Active modules appear directly in the sidebar.");
            if (btnAddAddon != null) btnAddAddon.Content = LocalizationHelper.Get("Btn_AddAddon", "➕ Add Module (.dll)");
            if (btnOpenAddonsFolder != null) btnOpenAddonsFolder.Content = LocalizationHelper.Get("Btn_OpenAddonsFolder", "📁 Open Add-ons Folder");
            if (btnReloadAddons != null) btnReloadAddons.Content = LocalizationHelper.Get("Btn_ReloadAddons", "🔄 Reload Modules");
            if (txtAddonsHelpTitle != null) txtAddonsHelpTitle.Text = LocalizationHelper.Get("Addons_Help_Title", "💡 How Modular DLL Add-ons Work");
            if (txtAddonsHelpText != null) txtAddonsHelpText.Text = LocalizationHelper.Get("Addons_Help_Text", "Each OptiAssist module is a compiled .NET library (.dll) stored in Config\\Addons\\<ModuleName>\\<ModuleName>.dll implementing IOptiAssistAddon. Enabled modules integrate seamlessly into the sidebar navigation as native pages.");

            if (_addons != null)
            {
                string activeLbl = LocalizationHelper.Get("Addons_Label_Active", "Active");
                string removeLbl = LocalizationHelper.Get("Btn_RemoveAddon", "🗑️ Remove");
                foreach (AddonEntry addon in _addons)
                {
                    addon.ActiveLabel = activeLbl;
                    addon.RemoveLabel = removeLbl;
                    if (addon.Instance != null)
                    {
                        try
                        {
                            addon.Instance.OnLanguageChanged(langCode);
                        }
                        catch { }
                    }
                    addon.RefreshMetadataFromInstance();
                }
                RebuildSidebarAddonsMenu();
            }

            // 7. Logs
            if (txtLogsTitle != null) txtLogsTitle.Text = LocalizationHelper.Get("Nav_Terminal", "📜  Logs");
            if (txtLogsSub != null) txtLogsSub.Text = LocalizationHelper.Get("Logs_Subtitle", "Real-time log of diagnostics, scripts, and system executions");
            if (btnPopoutLog != null)
            {
                btnPopoutLog.Content = LocalizationHelper.Get("Btn_PopoutLog", "🗗 Pop-out Logs");
                btnPopoutLog.ToolTip = LocalizationHelper.Get("Tooltip_PopoutLog", "Open Logs in a separate floating window");
            }
            if (btnExportLog != null) btnExportLog.Content = LocalizationHelper.Get("Btn_ExportLog", "💾 Export Log");
            if (btnCopyAllLog != null) btnCopyAllLog.Content = LocalizationHelper.Get("Btn_CopyAllLog", "📋 Copy All");
            if (btnClearLog != null) btnClearLog.Content = LocalizationHelper.Get("Btn_ClearLog", "🗑️ Clear Console");

            // 8. Settings
            if (txtSettingsTitle != null) txtSettingsTitle.Text = LocalizationHelper.Get("Nav_Settings", "⚙️  Settings");
            if (txtSettingsSub != null) txtSettingsSub.Text = LocalizationHelper.Get("Settings_Subtitle", "Configure general preferences, language, visual theme, system installation, and modular add-ons");
            if (txtLangLabel != null) txtLangLabel.Text = LocalizationHelper.Get("Settings_Label_Language", "Application Language:");
            SetupLanguageControls(langCode);

            if (chkSettingWinget != null) chkSettingWinget.Content = LocalizationHelper.Get("Settings_Chk_WingetFallback", "Enable Winget download fallback when program is not in Installers folder");
            if (chkSettingAutoRefresh != null) chkSettingAutoRefresh.Content = LocalizationHelper.Get("Settings_Chk_AutoRefresh", "Automatically refresh hardware specs on startup");
            if (chkSettingExternalLogs != null) chkSettingExternalLogs.Content = LocalizationHelper.Get("Settings_Chk_ExternalLogs", "Open external Logs window by default");
            if (chkSettingAlwaysOnTop != null) chkSettingAlwaysOnTop.Content = LocalizationHelper.Get("Settings_Chk_AlwaysOnTop", "Keep OptiAssist main window always on top (Always on top)");
            if (btnSaveSettings != null) btnSaveSettings.Content = LocalizationHelper.Get("Btn_SaveSettings", "💾 Save Settings");
            if (btnResetSettings != null) btnResetSettings.Content = LocalizationHelper.Get("Btn_ResetSettings", "🔄 Restore Defaults");

            if (txtPersonalizeTitle != null) txtPersonalizeTitle.Text = LocalizationHelper.Get("Settings_Personalize_Title", "🎨 Customize Application");
            if (txtPersonalizeSub != null) txtPersonalizeSub.Text = LocalizationHelper.Get("Settings_Personalize_Subtitle", "Customize the visual theme, button accent colors, branding, and styling of OptiAssist:");
            if (txtStoreNameLabel != null) txtStoreNameLabel.Text = LocalizationHelper.Get("Settings_Label_StoreName", "Custom application name:");
            if (txtSettingStore != null) txtSettingStore.ToolTip = LocalizationHelper.Get("Settings_Hint_StoreName", "Customize the application according to the name you prefer.");
            if (txtStoreNameHint != null) txtStoreNameHint.Text = LocalizationHelper.Get("Settings_Hint_StoreName", "Customize the application according to the name you prefer.");
            if (btnChangeAppLogo != null)
            {
                btnChangeAppLogo.Content = LocalizationHelper.Get("Btn_ChangeAppLogo", "🖼️ Change App Logo");
                btnChangeAppLogo.ToolTip = LocalizationHelper.Get("Tooltip_ChangeAppLogo", "Select a custom logo image (.png, .jpg, .ico) for the application");
            }
            if (txtThemeLabel != null) txtThemeLabel.Text = LocalizationHelper.Get("Settings_Label_Theme", "Visual Theme:");
            if (txtThemeText != null) txtThemeText.Text = _isDarkMode ? LocalizationHelper.Get("Theme_Light", "Light Mode") : LocalizationHelper.Get("Theme_Dark", "Dark Mode");
            if (btnToggleTheme != null) btnToggleTheme.ToolTip = LocalizationHelper.Get("Tooltip_ToggleTheme", "Toggle between dark mode and light mode");
            if (txtAccentLabel != null) txtAccentLabel.Text = LocalizationHelper.Get("Settings_Label_AccentColor", "Accent & Button Color (Hexadecimal):");
            if (btnOpenColorDialog != null)
            {
                btnOpenColorDialog.Content = LocalizationHelper.Get("Btn_ColorPicker", "🎨 Pick Color...");
                btnOpenColorDialog.ToolTip = LocalizationHelper.Get("Tooltip_ColorPicker", "Open Windows color picker dialog");
            }
            if (btnApplyCustomColor != null)
            {
                btnApplyCustomColor.Content = LocalizationHelper.Get("Btn_ApplyColor", "Apply Color");
                btnApplyCustomColor.ToolTip = LocalizationHelper.Get("Tooltip_ApplyColor", "Apply the specified accent color immediately to OptiAssist");
            }
            if (txtPreviewLabel != null) txtPreviewLabel.Text = LocalizationHelper.Get("Settings_Label_Preview", "Preview: ");
            if (borderPreviewColor != null) borderPreviewColor.ToolTip = LocalizationHelper.Get("Tooltip_PreviewColor", "Current accent color");
            if (txtPresetLabel != null) txtPresetLabel.Text = LocalizationHelper.Get("Settings_Label_Presets", "Suggested Colors:");

            // Suggested color presets
            if (btnPresetBlue != null) btnPresetBlue.Content = "🔵 " + LocalizationHelper.Get("Color_Blue", "Blue (Default)");
            if (btnPresetGreen != null) btnPresetGreen.Content = "🟢 " + LocalizationHelper.Get("Color_Green", "Light Green");
            if (btnPresetPurple != null) btnPresetPurple.Content = "🟣 " + LocalizationHelper.Get("Color_Purple", "Purple");
            if (btnPresetOrange != null) btnPresetOrange.Content = "🟠 " + LocalizationHelper.Get("Color_Orange", "Orange");
            if (btnPresetRed != null) btnPresetRed.Content = "🔴 " + LocalizationHelper.Get("Color_Red", "Red");
            if (btnPresetYellow != null) btnPresetYellow.Content = "🟡 " + LocalizationHelper.Get("Color_Yellow", "Yellow");
            if (btnPresetPink != null) btnPresetPink.Content = "🌸 " + LocalizationHelper.Get("Color_Pink", "Pink");

            // Install / Uninstall buttons (in main Settings card)
            if (btnInstallApp != null)
            {
                btnInstallApp.ToolTip = LocalizationHelper.Get("Tooltip_InstallApp", "Open installation & portable deployment options for OptiAssist");
            }
            if (btnUninstallApp != null)
            {
                btnUninstallApp.Content = LocalizationHelper.Get("Btn_UninstallApp", "🗑️ Uninstall OptiAssist");
                btnUninstallApp.ToolTip = LocalizationHelper.Get("Tooltip_UninstallApp", "Uninstall OptiAssist from this device and remove all shortcuts");
            }
            UpdateDeploymentButtonsUI();

            // 9. About
            if (txtAboutTitle != null) txtAboutTitle.Text = LocalizationHelper.Get("Nav_About", "ℹ️  About");
            if (txtAboutSub != null) txtAboutSub.Text = LocalizationHelper.Get("About_Subtitle", "Version information, copyright, and open-source license");
            if (btnAboutGithub != null) btnAboutGithub.Content = LocalizationHelper.Get("Btn_AboutGithub", "🌐 GitHub Repository");
            if (txtTabToolsAdmin != null) txtTabToolsAdmin.Text = "🛠️  " + LocalizationHelper.Get("Tools_Tab_Admin", "Administrative Tools");
            if (txtTabToolsSecurity != null) txtTabToolsSecurity.Text = "🛡️  " + LocalizationHelper.Get("Tools_Tab_Security", "Security");
            if (txtTabToolsCompat != null) txtTabToolsCompat.Text = "✅  " + LocalizationHelper.Get("Tools_Tab_Compat", "Compatibility Checker");
            if (txtTabToolsDebloater != null) txtTabToolsDebloater.Text = "✨  OptiBoost";
            if (_windowsToolsController != null) _windowsToolsController.OnLanguageChanged();
            if (btnAboutWebsite != null) btnAboutWebsite.Content = LocalizationHelper.Get("Btn_AboutWebsite", "🔗 Official Website");
            if (btnAboutDocumentation != null)
            {
                btnAboutDocumentation.Content = LocalizationHelper.Get("Btn_AboutDocumentation", "📖 Documentation");
                btnAboutDocumentation.ToolTip = LocalizationHelper.Get("Tooltip_AboutDocumentation", "Access the official OptiAssist documentation");
            }
            if (btnAboutLicense != null)
            {
                btnAboutLicense.Content = LocalizationHelper.Get("Btn_AboutLicense", "⚖️ License and Third-party information");
                btnAboutLicense.ToolTip = LocalizationHelper.Get("Tooltip_AboutLicense", "View GNU GPLv3 license and third-party component notices");
            }
            if (btnAboutCheckUpdates != null)
            {
                btnAboutCheckUpdates.Content = LocalizationHelper.Get("Btn_CheckUpdates", "🔄 Check for Updates");
                btnAboutCheckUpdates.ToolTip = LocalizationHelper.Get("Tooltip_CheckUpdates", "Check GitHub Releases for a newer version of OptiAssist");
            }
            if (borderSidebarVersion != null)
            {
                borderSidebarVersion.ToolTip = LocalizationHelper.Get("Tooltip_CheckUpdates", "Check GitHub Releases for a newer version of OptiAssist");
            }
            if (txtSidebarVersion != null)
            {
                string ver = GitHubUpdateChecker.GetCurrentVersion();
                txtSidebarVersion.Text = IsPowerShellMode ? (ver + " PowerShell") : ver;
            }
            if (txtAboutVersion != null)
            {
                string ver = GitHubUpdateChecker.GetCurrentVersion();
                txtAboutVersion.Text = IsPowerShellMode ? ("OptiAssist v" + ver + " PowerShell") : ("OptiAssist v" + ver);
            }
            if (txtAboutAddonsTitle != null) txtAboutAddonsTitle.Text = LocalizationHelper.Get("About_Addons_Title", "🧩 About Plugins");

            // 10. Bottom status bar
            if (txtBitLockerLabel != null) txtBitLockerLabel.Text = LocalizationHelper.Get("Status_BitLocker", "🔒 BitLocker: ");
            if (txtDefenderLabel != null) txtDefenderLabel.Text = LocalizationHelper.Get("Status_Defender", "🛡️ Security: ");
            if (txtTpmLabel != null) txtTpmLabel.Text = LocalizationHelper.Get("Status_Tpm", "🛡️ TPM: ");
            if (txtSecureBootLabel != null) txtSecureBootLabel.Text = LocalizationHelper.Get("Status_SecureBoot", "⚡ Secure Boot: ");
            if (pnlBitLockerStatus != null) pnlBitLockerStatus.ToolTip = LocalizationHelper.Get("Tooltip_BitLockerStatus", "Click to open BitLocker / Device Encryption settings");
            if (pnlDefenderStatus != null) pnlDefenderStatus.ToolTip = LocalizationHelper.Get("Tooltip_DefenderStatus", "Click to open the Security Dashboard");
            if (pnlTpmStatus != null) pnlTpmStatus.ToolTip = LocalizationHelper.Get("Tooltip_TpmStatus", "Click to open TPM Management console (tpm.msc)");

            // 11. Update hardware display or detecting placeholders
            if (_hardware != null)
            {
                UpdateHardwareDisplay(_hardware);
            }
            else
            {
                string detecting = LocalizationHelper.Get("Status_Detecting", "Detecting...");
                if (lblHeaderDevice != null)
                {
                    lblHeaderDevice.Text = detecting;
                    lblHeaderDevice.ToolTip = LocalizationHelper.Get("Tooltip_HeaderMotherboard", "Motherboard Model");
                }
                if (lblHeaderCpu != null)
                {
                    lblHeaderCpu.Text = detecting;
                    lblHeaderCpu.ToolTip = LocalizationHelper.Get("Tooltip_HeaderCpu", "Processor");
                }
                if (lblHeaderRam != null)
                {
                    lblHeaderRam.Text = detecting;
                    lblHeaderRam.ToolTip = LocalizationHelper.Get("Tooltip_HeaderRam", "Total RAM Memory");
                }
                if (lblOsTitle != null) lblOsTitle.Text = LocalizationHelper.Get("Status_Detecting", "Detecting Windows...");
                if (lblOsDetails != null) lblOsDetails.Text = detecting;
                if (lblOsInstallDate != null) lblOsInstallDate.Text = LocalizationHelper.Get("Label_OsInstallDate", "Install Date: ") + detecting;
                if (lblOsActivation != null) lblOsActivation.Text = LocalizationHelper.Get("Label_OsActivation", "Activation: ") + detecting;
                if (lblCpuTag != null) lblCpuTag.Text = LocalizationHelper.Get("Label_Processor", "Processor: ");
                if (lblCpuDetails != null) lblCpuDetails.Text = detecting;
                if (lblRamTag != null) lblRamTag.Text = LocalizationHelper.Get("Label_Ram", "RAM Memory: ");
                if (lblRamDetails != null) lblRamDetails.Text = detecting;
                if (lblGpuTag != null) lblGpuTag.Text = LocalizationHelper.Get("Label_Gpu", "Graphics Card: ");
                if (lblGpuDetails != null) lblGpuDetails.Text = detecting;
                if (lblMotherboardTag != null) lblMotherboardTag.Text = LocalizationHelper.Get("Label_Motherboard", "Motherboard: ");
                if (lblMotherboard != null) lblMotherboard.Text = detecting;
                if (lblBiosTag != null) lblBiosTag.Text = LocalizationHelper.Get("Label_Bios", "BIOS: ");
                if (lblBiosInfo != null) lblBiosInfo.Text = detecting;
                if (lblDiskDetails != null) lblDiskDetails.Text = detecting;
                if (lblSerialNumber != null) lblSerialNumber.Text = LocalizationHelper.Get("Status_NotDetected", "Not available");
                if (lblMachineName != null) lblMachineName.Text = detecting;

                if (txtBitLockerStatus != null) txtBitLockerStatus.Text = detecting;
                if (txtDefenderStatus != null) txtDefenderStatus.Text = detecting;
                if (txtTpmStatus != null) txtTpmStatus.Text = detecting;
                if (txtSecureBootStatus != null) txtSecureBootStatus.Text = detecting;
            }

            FluentIcons.UpgradeVisualTree(this);
        }

        private void SetupLanguageControls(string activeLang)
        {
            if (cmbSettingsLanguage == null) return;
            _isUpdatingLanguageCombo = true;
            try
            {
                cmbSettingsLanguage.Items.Clear();
                var items = LocalizationHelper.GetAvailableLanguageItems();
                ComboBoxItem selectedItem = null;
                foreach (var lang in items)
                {
                    ComboBoxItem cbi = new ComboBoxItem
                    {
                        Content = lang.Name,
                        Tag = lang.Code
                    };
                    cmbSettingsLanguage.Items.Add(cbi);
                    if (string.Equals(lang.Code, activeLang, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedItem = cbi;
                    }
                }
                if (selectedItem != null)
                {
                    cmbSettingsLanguage.SelectedItem = selectedItem;
                }
                else if (cmbSettingsLanguage.Items.Count > 0)
                {
                    cmbSettingsLanguage.SelectedIndex = 0;
                }

                if (lblCurrentLanguageAuthor != null)
                {
                    string author = LocalizationHelper.GetLanguageAuthor(activeLang);
                    if (!string.IsNullOrWhiteSpace(author))
                    {
                        lblCurrentLanguageAuthor.Text = LocalizationHelper.Get("Settings_LangAuthor", "Translator:") + " " + author;
                        lblCurrentLanguageAuthor.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        lblCurrentLanguageAuthor.Text = "";
                        lblCurrentLanguageAuthor.Visibility = Visibility.Collapsed;
                    }
                }
            }
            finally
            {
                _isUpdatingLanguageCombo = false;
            }
        }

        private void TxtSettingStore_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isLoadingSettings) return;
            UpdateServiceProviderUI();
        }

        private void PnlBitLockerStatus_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            Log("[SHORTCUT] Opening BitLocker / Device Encryption settings...");
            ShortcutsHelper.OpenBitLockerSettings();
        }

        private void PnlDefenderStatus_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            Log("[SHORTCUT] Navigating to Windows Tools -> Security Dashboard...");
            NavigateToWindowsToolsTab(WinToolsTab_Security);
        }

        private void PnlTpmStatus_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            Log("[SHORTCUT] Opening TPM Management console (tpm.msc)...");
            ShortcutsHelper.OpenWindowsTool("tpm.msc");
        }

        private void ChkSettingWinget_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingSettings) return;

            if (_settings == null) _settings = SettingsHelper.Load();
            _settings.EnableWingetFallback = chkSettingWinget.IsChecked == true;
            SettingsHelper.Save(_settings);

            Log(string.Format("[CONFIG] EnableWingetFallback updated to {0} and saved to settings.json.", _settings.EnableWingetFallback));
        }

        private void ChkSettingAutoRefresh_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingSettings) return;

            if (_settings == null) _settings = SettingsHelper.Load();
            _settings.AutoRefreshHardware = chkSettingAutoRefresh.IsChecked == true;
            SettingsHelper.Save(_settings);

            Log(string.Format("[CONFIG] AutoRefreshHardware updated to {0} and saved to settings.json.", _settings.AutoRefreshHardware));
        }

        private void ChkSettingExternalLogs_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingSettings) return;

            if (_settings == null) _settings = SettingsHelper.Load();
            _settings.OpenExternalLogsByDefault = chkSettingExternalLogs.IsChecked == true;
            SettingsHelper.Save(_settings);

            Log(string.Format("[CONFIG] OpenExternalLogsByDefault updated to {0} and saved to settings.json.", _settings.OpenExternalLogsByDefault));
        }

        private void ChkSettingAlwaysOnTop_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingSettings) return;

            if (_settings == null) _settings = SettingsHelper.Load();
            _settings.AlwaysOnTop = chkSettingAlwaysOnTop.IsChecked == true;
            this.Topmost = _settings.AlwaysOnTop;
            SettingsHelper.Save(_settings);

            Log(string.Format("[CONFIG] AlwaysOnTop updated to {0} and saved to settings.json.", _settings.AlwaysOnTop));
        }

        private void BtnSaveSettings_Click(object sender, RoutedEventArgs e)
        {
            if (_settings == null) _settings = new AppSettings();
            _settings.CustomerName = txtSettingStore != null ? txtSettingStore.Text.Trim() : "";
            _settings.EnableWingetFallback = chkSettingWinget != null && chkSettingWinget.IsChecked == true;
            _settings.AutoRefreshHardware = chkSettingAutoRefresh != null && chkSettingAutoRefresh.IsChecked == true;
            _settings.OpenExternalLogsByDefault = chkSettingExternalLogs != null && chkSettingExternalLogs.IsChecked == true;
            _settings.AlwaysOnTop = chkSettingAlwaysOnTop != null && chkSettingAlwaysOnTop.IsChecked == true;
            _settings.AccentColor = txtSettingAccentColor.Text.Trim();

            this.Topmost = _settings.AlwaysOnTop;
            SettingsHelper.Save(_settings);

            UpdateServiceProviderUI();
            ApplyThemeAccentColor(_settings.AccentColor);

            OptiDialog.Show(LocalizationHelper.Get("Msg_SettingsSaved", "Settings successfully saved in Config\\settings.json!"), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Information);
            Log("[CONFIG] Application settings updated and saved.");
        }

        private void BtnResetSettings_Click(object sender, RoutedEventArgs e)
        {
            var res = OptiDialog.Show(
                LocalizationHelper.Get("Msg_ResetSettingsConfirm", "Do you want to restore all application settings to their default values?"),
                "OptiAssist", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (res != MessageBoxResult.Yes) return;

            // A fresh AppSettings instance holds the factory defaults
            AppSettings defaults = new AppSettings();
            SettingsHelper.Save(defaults);

            // Reload everything from disk so language, theme, accent color and visibility are re-applied
            LoadApplicationSettings();

            OptiDialog.Show(LocalizationHelper.Get("Msg_ResetSettingsDone", "Default settings successfully restored!"), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Information);
            Log("[CONFIG] Application settings restored to factory defaults.");
        }

        private void BtnCreateAutorun_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string driveRoot = Path.GetPathRoot(baseDir);

                if (string.IsNullOrEmpty(driveRoot))
                {
                    throw new InvalidOperationException("Could not determine drive root path.");
                }

                string exeFullPath = null;
                try
                {
                    var curProc = Process.GetCurrentProcess();
                    if (curProc != null && curProc.MainModule != null)
                    {
                        exeFullPath = curProc.MainModule.FileName;
                    }
                }
                catch
                {
                    // Fallback to standard base path executable if Process module cannot be queried
                }

                if (string.IsNullOrEmpty(exeFullPath) || !File.Exists(exeFullPath))
                {
                    exeFullPath = Path.Combine(baseDir, "OptiAssist.exe");
                }

                // Compute relative path from drive root to the application executable
                string relativeExePath;
                if (exeFullPath.StartsWith(driveRoot, StringComparison.OrdinalIgnoreCase))
                {
                    relativeExePath = exeFullPath.Substring(driveRoot.Length).TrimStart('\\', '/');
                }
                else
                {
                    relativeExePath = Path.GetFileName(exeFullPath);
                }

                string autorunPath = Path.Combine(driveRoot, "autorun.inf");

                // Clear any existing read-only or hidden attributes before writing
                if (File.Exists(autorunPath))
                {
                    File.SetAttributes(autorunPath, FileAttributes.Normal);
                }

                // AutoRun configuration without altering volume label
                string autorunContent = string.Format(
                    "[AutoRun]\r\nopen={0}\r\naction=Executar o OptiAssist\r\nicon={0},0\r\n",
                    relativeExePath);

                File.WriteAllText(autorunPath, autorunContent, Encoding.Default);

                Log(string.Format("[AUTORUN] autorun.inf created successfully at: {0}", autorunPath));
                OptiDialog.Show(
                    string.Format(LocalizationHelper.Get("Msg_AutorunCreated", "autorun.inf created successfully on drive root: {0}\nWhen connecting the USB drive, Windows will display the OptiAssist icon and execution action."), autorunPath),
                    "AutoRun",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Log(string.Format("[AUTORUN ERROR] Failed to create autorun.inf: {0}", ex.Message));
                OptiDialog.Show(
                    string.Format(LocalizationHelper.Get("Msg_AutorunError", "Failed to create autorun.inf: {0}"), ex.Message),
                    "AutoRun",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        #region APPLICATION BRANDING & LOGO
        private void LoadAppLogo()
        {
            try
            {
                string logoPath = null;
                if (_settings != null && !string.IsNullOrWhiteSpace(_settings.CustomLogoPath))
                {
                    string p = _settings.CustomLogoPath;
                    if (!Path.IsPathRooted(p))
                    {
                        p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, p);
                    }
                    if (File.Exists(p))
                    {
                        logoPath = p;
                    }
                }

                if (string.IsNullOrEmpty(logoPath))
                {
                    string defaultPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app.png");
                    if (File.Exists(defaultPath))
                    {
                        logoPath = defaultPath;
                    }
                }

                if (!string.IsNullOrEmpty(logoPath) && File.Exists(logoPath))
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(logoPath, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();

                    // Only update the top header bar logo per configuration
                    if (imgAppHeaderLogo != null) imgAppHeaderLogo.Source = bmp;
                }
            }
            catch (Exception ex)
            {
                Log("[LOGO ERROR] Failed to load logo: " + ex.Message);
            }
        }

        private void BtnChangeAppLogo_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var ofd = new Microsoft.Win32.OpenFileDialog();
                ofd.Filter = LocalizationHelper.Get("Filter_Images", "Image Files (*.png;*.jpg;*.jpeg;*.ico;*.bmp)|*.png;*.jpg;*.jpeg;*.ico;*.bmp|All Files (*.*)|*.*");
                ofd.Title = LocalizationHelper.Get("Title_SelectLogo", "Select Application Logo");
                if (ofd.ShowDialog() == true)
                {
                    string selectedFile = ofd.FileName;
                    string configDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Config");
                    if (!Directory.Exists(configDir))
                    {
                        Directory.CreateDirectory(configDir);
                    }

                    string ext = Path.GetExtension(selectedFile);
                    string destFile = Path.Combine(configDir, "custom_logo" + ext);

                    File.Copy(selectedFile, destFile, true);

                    if (_settings == null) _settings = SettingsHelper.Load();
                    _settings.CustomLogoPath = Path.Combine("Config", "custom_logo" + ext);
                    SettingsHelper.Save(_settings);

                    LoadAppLogo();

                    OptiDialog.Show(LocalizationHelper.Get("Msg_LogoChanged", "Application logo updated successfully!"), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Information);
                    Log("[CONFIG] Custom application logo changed to: " + _settings.CustomLogoPath);
                }
            }
            catch (Exception ex)
            {
                OptiDialog.Show(string.Format(LocalizationHelper.Get("Msg_LogoError", "Failed to update logo: {0}"), ex.Message), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Error);
                Log("[CONFIG ERROR] Failed to change logo: " + ex.Message);
            }
        }
        #endregion

        #region APPLICATION DEPLOYMENT (INSTALL / UNINSTALL)
        private void UpdateDeploymentButtonsUI()
        {
            try
            {
                bool isInstalled = AppDeploymentHelper.IsAppInstalled();
                string installedDir = AppDeploymentHelper.GetInstalledDirectory().TrimEnd('\\', '/');
                string currentDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
                bool runningFromInstalled = string.Equals(installedDir, currentDir, StringComparison.OrdinalIgnoreCase);

                if (btnInstallApp != null)
                {
                    if (runningFromInstalled)
                    {
                        btnInstallApp.IsEnabled = false;
                        btnInstallApp.Content = LocalizationHelper.Get("Btn_AppInstalled", "✔️ OptiAssist Installed");
                    }
                    else
                    {
                        btnInstallApp.IsEnabled = true;
                        btnInstallApp.Content = LocalizationHelper.Get("Btn_InstallApp", "📥 Install OptiAssist");
                    }
                }

                if (btnUninstallApp != null)
                {
                    bool showUninstall = isInstalled || runningFromInstalled;
                    btnUninstallApp.Visibility = showUninstall ? Visibility.Visible : Visibility.Collapsed;
                    btnUninstallApp.IsEnabled = showUninstall;
                }
            }
            catch { }
        }

        private void BtnInstallApp_Click(object sender, RoutedEventArgs e)
        {
            Log("[INSTALL] Opening OptiAssist installation & deployment window...");
            AppDeploymentHelper.ShowInstallDialog(this, Log);
            UpdateDeploymentButtonsUI();
        }

        private void BtnUninstallApp_Click(object sender, RoutedEventArgs e)
        {
            Log("[UNINSTALL] Requesting OptiAssist uninstallation...");
            AppDeploymentHelper.UninstallOptiAssist(Log);
            UpdateDeploymentButtonsUI();
        }
        #endregion

        #region THEME & COLOR PERSONALIZATION
        public void ApplyThemeAccentColor(string hexColor)
        {
            if (string.IsNullOrWhiteSpace(hexColor)) return;
            if (!hexColor.StartsWith("#")) hexColor = "#" + hexColor;

            try
            {
                var colorObj = System.Windows.Media.ColorConverter.ConvertFromString(hexColor);
                if (colorObj == null) return;
                System.Windows.Media.Color color = (System.Windows.Media.Color)colorObj;

                // Lighter tone for hover and darker tone for pressed
                System.Windows.Media.Color hoverColor = System.Windows.Media.Color.FromArgb(
                    color.A,
                    (byte)Math.Min(255, color.R + 35),
                    (byte)Math.Min(255, color.G + 35),
                    (byte)Math.Min(255, color.B + 35));

                System.Windows.Media.Color pressedColor = System.Windows.Media.Color.FromArgb(
                    color.A,
                    (byte)Math.Max(0, color.R - 35),
                    (byte)Math.Max(0, color.G - 35),
                    (byte)Math.Max(0, color.B - 35));

                // Update dynamic global application resources
                Application.Current.Resources["ColorAccent"] = color;
                Application.Current.Resources["ColorAccentHover"] = hoverColor;
                Application.Current.Resources["ColorAccentPressed"] = pressedColor;

                SolidColorBrush mainBrush = new SolidColorBrush(color);
                SolidColorBrush hoverBrush = new SolidColorBrush(hoverColor);
                SolidColorBrush pressedBrush = new SolidColorBrush(pressedColor);

                Application.Current.Resources["BrushAccent"] = mainBrush;
                Application.Current.Resources["BrushAccentHover"] = hoverBrush;
                Application.Current.Resources["BrushAccentPressed"] = pressedBrush;

                if (borderPreviewColor != null)
                {
                    borderPreviewColor.Background = mainBrush;
                }
            }
            catch { }
        }

        private void TxtSettingAccentColor_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (txtSettingAccentColor == null || borderPreviewColor == null) return;
            string hex = txtSettingAccentColor.Text.Trim();
            if (!hex.StartsWith("#")) hex = "#" + hex;
            if (hex.Length == 7 || hex.Length == 9)
            {
                try
                {
                    var colorObj = System.Windows.Media.ColorConverter.ConvertFromString(hex);
                    if (colorObj != null)
                    {
                        borderPreviewColor.Background = new SolidColorBrush((System.Windows.Media.Color)colorObj);
                    }
                }
                catch { }
            }
        }

        private void BtnOpenColorDialog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                using (var cd = new System.Windows.Forms.ColorDialog())
                {
                    cd.AllowFullOpen = true;
                    cd.AnyColor = true;
                    try
                    {
                        string hex = txtSettingAccentColor.Text.Trim();
                        if (!hex.StartsWith("#")) hex = "#" + hex;
                        var cur = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
                        cd.Color = System.Drawing.Color.FromArgb(cur.R, cur.G, cur.B);
                    }
                    catch { }

                    if (cd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        string hex = string.Format("#{0:X2}{1:X2}{2:X2}", cd.Color.R, cd.Color.G, cd.Color.B);
                        txtSettingAccentColor.Text = hex;
                        ApplyThemeAccentColor(hex);
                        if (_settings == null) _settings = new AppSettings();
                        _settings.AccentColor = hex;
                        SettingsHelper.Save(_settings);
                        Log("[CONFIG] Custom color selected and saved: " + hex);
                    }
                }
            }
            catch (Exception ex)
            {
                OptiDialog.Show(string.Format(LocalizationHelper.Get("Msg_ColorPickerError", "Error opening color picker: {0}"), ex.Message), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnApplyCustomColor_Click(object sender, RoutedEventArgs e)
        {
            string hex = txtSettingAccentColor.Text.Trim();
            if (!hex.StartsWith("#")) hex = "#" + hex;
            try
            {
                System.Windows.Media.ColorConverter.ConvertFromString(hex);
                ApplyThemeAccentColor(hex);
                if (_settings == null) _settings = new AppSettings();
                _settings.AccentColor = hex;
                SettingsHelper.Save(_settings);
                Log("[CONFIG] Custom color applied and saved: " + hex);
                OptiDialog.Show(string.Format(LocalizationHelper.Get("Msg_ColorApplied", "Button and accent color applied successfully!\n{0}"), hex), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch
            {
                OptiDialog.Show(LocalizationHelper.Get("Msg_ColorInvalid", "Invalid hexadecimal code! Use format #RRGGBB (e.g. #0EA5E9)."), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnColorPreset_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            if (btn != null && btn.Tag != null)
            {
                string hex = btn.Tag.ToString();
                txtSettingAccentColor.Text = hex;
                ApplyThemeAccentColor(hex);
                if (_settings == null) _settings = new AppSettings();
                _settings.AccentColor = hex;
                SettingsHelper.Save(_settings);
                Log("[CONFIG] Custom color applied and saved: " + hex);
            }
        }

        private bool _isDarkMode = false;
        public bool IsDarkMode { get { return _isDarkMode; } }
        public bool IsPortableMode { get { return AppDeploymentHelper.IsPortableMode(); } }
        public bool IsPowerShellMode { get { return App.CurrentStartupArgs != null && App.CurrentStartupArgs.PowerShellMode; } }

        public void ApplyTheme(bool isDark)
        {
            _isDarkMode = isDark;

            SetColorResource("BrushBgPrimary", isDark ? "#0D1320" : "#F8FAFC");
            SetColorResource("BrushBgSidebar", isDark ? "#080C14" : "#FFFFFF");
            SetColorResource("BrushBgCard", isDark ? "#131B2E" : "#FFFFFF");
            SetColorResource("BrushBorderCard", isDark ? "#1E293B" : "#E2E8F0");
            SetColorResource("BrushCardHover", isDark ? "#1A243D" : "#F1F5F9");
            SetColorResource("BrushTextPrimary", isDark ? "#F8FAFC" : "#0F172A");
            SetColorResource("BrushTextSecondary", isDark ? "#94A3B8" : "#475569");
            SetColorResource("BrushTextMuted", isDark ? "#64748B" : "#94A3B8");
            SetColorResource("BrushBtnBg", isDark ? "#1A2336" : "#F1F5F9");
            SetColorResource("BrushBtnHover", isDark ? "#243049" : "#E2E8F0");
            SetColorResource("BrushBtnBorderHover", isDark ? "#334155" : "#CBD5E1");
            SetColorResource("BrushBtnPressed", isDark ? "#131B2E" : "#CBD5E1");
            SetColorResource("BrushNavHover", isDark ? "#111827" : "#F1F5F9");
            SetColorResource("BrushNavChecked", isDark ? "#162033" : "#E0F2FE");
            SetColorResource("BrushInputBg", isDark ? "#0F172A" : "#FFFFFF");
            SetColorResource("BrushConsoleBg", isDark ? "#060911" : "#0F172A");
            SetColorResource("BrushConsoleText", isDark ? "#E2E8F0" : "#F8FAFC");

            if (txtThemeIcon != null && txtThemeText != null)
            {
                txtThemeIcon.Text = isDark ? "☀️" : "🌙";
                txtThemeText.Text = isDark ? LocalizationHelper.Get("Theme_Light", "Light Mode") : LocalizationHelper.Get("Theme_Dark", "Dark Mode");
            }
            if (txtDashboardThemeIcon != null)
            {
                txtDashboardThemeIcon.Text = isDark ? "☀️" : "🌙";
            }
            if (btnDashboardThemeToggle != null)
            {
                btnDashboardThemeToggle.ToolTip = isDark ? LocalizationHelper.Get("Theme_Light", "Light Mode") : LocalizationHelper.Get("Theme_Dark", "Dark Mode");
            }

            if (_externalLogWindow != null)
            {
                _externalLogWindow.ApplyTheme(isDark);
            }

            RenderCommonTasks();
            FluentIcons.UpgradeVisualTree(this);
        }

        private void SetColorResource(string key, string hex)
        {
            try
            {
                var col = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
                Application.Current.Resources[key] = new SolidColorBrush(col);
            }
            catch { }
        }

        private void BtnDashboardInstallPc_Click(object sender, RoutedEventArgs e)
        {
            AppDeploymentHelper.ShowInstallDialog(this, Log);
            RenderCommonTasks();
        }

        private void BtnQuickTools_Click(object sender, RoutedEventArgs e)
        {
            if (rbNavShortcuts != null)
            {
                rbNavShortcuts.IsChecked = true;
                NavButton_Click(rbNavShortcuts, new RoutedEventArgs());
            }
        }

        private void BtnToggleTheme_Click(object sender, RoutedEventArgs e)
        {
            ApplyTheme(!_isDarkMode);
            if (_settings == null) _settings = new AppSettings();
            _settings.Theme = _isDarkMode ? "Dark" : "Light";
            SettingsHelper.Save(_settings);
            Log(string.Format("[THEME] Visual mode switched to: {0}", _isDarkMode ? "Dark" : "Light"));
        }
        #endregion

        #region ABOUT APPLICATION
        private void BtnAboutGithub_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://github.com/jvfigueiro/optiassist") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                OptiDialog.Show(string.Format(LocalizationHelper.Get("Msg_LinkOpenError", "Unable to open link: {0}"), ex.Message), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnAboutWebsite_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://jvfigueiro.com/projects/optiassist") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                OptiDialog.Show(string.Format(LocalizationHelper.Get("Msg_LinkOpenError", "Unable to open link: {0}"), ex.Message), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnAboutDocumentation_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://github.com/jvfigueiro/optiassist/tree/main/Docs") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                OptiDialog.Show(
                    string.Format(LocalizationHelper.Get("Msg_LinkOpenError", "Unable to open link: {0}"), ex.Message),
                    "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnAboutLicense_Click(object sender, RoutedEventArgs e)
        {
            AppDeploymentHelper.ShowLicenseDialog(this);
        }

        private bool _isCheckingUpdates = false;

        private void BtnAboutCheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            CheckForUpdatesAsync();
        }

        private void SidebarVersionBadge_Click(object sender, MouseButtonEventArgs e)
        {
            CheckForUpdatesAsync();
        }

        private void CheckForUpdatesAsync()
        {
            if (_isCheckingUpdates) return;
            _isCheckingUpdates = true;

            string defaultBtnText = LocalizationHelper.Get("Btn_CheckUpdates", "🔄 Check for Updates");
            string checkingText = LocalizationHelper.Get("Btn_CheckingUpdates", "⏳ Checking...");
            string curVer = GitHubUpdateChecker.GetCurrentVersion();

            if (btnAboutCheckUpdates != null)
            {
                btnAboutCheckUpdates.IsEnabled = false;
                btnAboutCheckUpdates.Content = checkingText;
            }
            if (txtSidebarVersion != null)
            {
                txtSidebarVersion.Text = "⏳ ...";
            }
            Mouse.OverrideCursor = Cursors.Wait;
            Log("[UPDATE] Checking GitHub Releases for newer version (current: v" + curVer + ")...");

            ThreadPool.QueueUserWorkItem(state =>
            {
                GitHubUpdateResult res = GitHubUpdateChecker.CheckLatestRelease();
                Dispatcher.Invoke(new Action(() =>
                {
                    _isCheckingUpdates = false;
                    Mouse.OverrideCursor = null;
                    if (btnAboutCheckUpdates != null)
                    {
                        btnAboutCheckUpdates.IsEnabled = true;
                        btnAboutCheckUpdates.Content = defaultBtnText;
                    }
                    if (txtSidebarVersion != null)
                    {
                        txtSidebarVersion.Text = IsPowerShellMode ? (curVer + " PowerShell") : curVer;
                    }

                    if (res.Success)
                    {
                        Log(string.Format("[UPDATE] Latest GitHub release: v{0} (Update available: {1})", res.LatestVersion, res.IsUpdateAvailable));
                    }
                    else
                    {
                        Log("[UPDATE:WARN] Check failed: " + res.ErrorMessage);
                    }

                    GitHubUpdateChecker.ShowUpdateResultDialog(this, res, Log);
                }));
            });
        }
        #endregion
        #endregion
    }
}
