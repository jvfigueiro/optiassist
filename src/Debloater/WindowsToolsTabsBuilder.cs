using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OptiAssist.Platform;

namespace OptiAssist.Debloater
{
    /// <summary>
    /// Builds and manages the Windows Debloater 2.0 tab and the Compatibility Checker tab
    /// integrated natively inside OptiAssist's Windows Tools section.
    /// Strict .NET Framework 4.8 / C# 5 compatible.
    /// </summary>
    public class WindowsToolsTabsController
    {
        private readonly IOptiAssistHost _host;
        private readonly Action<string> _log;
        private readonly Action _onQuickFixApplied;

        private DebloaterEngine _debloatEngine;
        private readonly List<KeyValuePair<CheckBox, DebloatTweakDefinition>> _debloatChecks = new List<KeyValuePair<CheckBox, DebloatTweakDefinition>>();
        private readonly List<KeyValuePair<Border, DebloatTweakDefinition>> _debloatCards = new List<KeyValuePair<Border, DebloatTweakDefinition>>();
        private TextBlock _txtDebloatRiskCounter;
        private CheckBox _chkDebloatRestorePoint;
        private bool _userToggledRestorePoint = false;
        private string _selectedProfile = "";
        private string _selectedDebloatCategory = "all";
        private string _debloatViewMode = "all";
        private string _debloatSearchText = "";
        private Border _tileDebloatAll;
        private Border _tileDebloatRecommended;
        private Border _tileDebloatCaution;
        private Border _debloatCautionBanner;
        private TextBlock _txtDebloatCautionBanner;
        private string _lastDebloatSessionId = "";
        private ContentControl _debloaterHost;
        private ContentControl _compatHost;
        private ContentControl _securityHost;
        private StackPanel _debloatCardsHost;
        private Border _debloatProgressOverlay;
        private TextBlock _txtDebloatProgressTitle;
        private TextBlock _txtDebloatProgressItem;
        private ProgressBar _pbDebloatProgress;
        private Button _btnDebloatProgressTerminal;

        public WindowsToolsTabsController(IOptiAssistHost host, Action<string> log, Action onQuickFixApplied)
        {
            _host = host;
            _log = log;
            _onQuickFixApplied = onQuickFixApplied;
        }

        private string T(string key, string fallback)
        {
            return LocalizationHelper.Get(key, fallback);
        }

        private void HostLog(string msg)
        {
            if (_log != null) _log(msg);
            else if (_host != null) _host.Log(msg);
        }

        public void AttachHosts(ContentControl debloaterHost, ContentControl compatHost, ContentControl securityHost = null)
        {
            _debloaterHost = debloaterHost;
            _compatHost = compatHost;
            _securityHost = securityHost;
            RebuildDebloaterView();
            RebuildCompatibilityView(false);
            if (_securityHost != null)
            {
                RebuildSecurityView();
            }
        }

        public void RefreshLanguage()
        {
            RebuildDebloaterView();
            RebuildCompatibilityView(false);
            if (_securityHost != null)
            {
                RebuildSecurityView();
            }
        }

        #region TAB 2: WINDOWS DEBLOATER 2.0

        public void OnLanguageChanged()
        {
            try
            {
                if (_debloaterHost != null && _debloaterHost.Content != null)
                {
                    RebuildDebloaterView();
                }
                if (_compatHost != null && _compatHost.Content != null)
                {
                    RebuildCompatibilityView(false);
                }
                if (_securityHost != null && _securityHost.Content != null)
                {
                    RebuildSecurityView();
                }
            }
            catch { }
        }

        public void RebuildDebloaterView()
        {
            if (_debloaterHost == null) return;

            HashSet<string> preservedChecked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool hadChecks = (_debloatChecks.Count > 0);
            for (int i = 0; i < _debloatChecks.Count; i++)
            {
                if (_debloatChecks[i].Key.IsChecked == true && _debloatChecks[i].Value != null)
                {
                    preservedChecked.Add(_debloatChecks[i].Value.id);
                }
            }

            UIElement content = BuildDebloaterContent();
            FluentIcons.UpgradeVisualTree(content);
            _debloaterHost.Content = content;

            if (hadChecks && preservedChecked.Count > 0)
            {
                for (int i = 0; i < _debloatChecks.Count; i++)
                {
                    if (_debloatChecks[i].Value != null)
                    {
                        _debloatChecks[i].Key.IsChecked = preservedChecked.Contains(_debloatChecks[i].Value.id);
                    }
                }
                UpdateDebloatRiskCounter();
            }
        }

        private UIElement BuildDebloaterContent()
        {
            _debloatChecks.Clear();
            _debloatCards.Clear();

            if (_debloatEngine == null)
            {
                _debloatEngine = new DebloaterEngine(_host);
            }

            List<DebloatTweakDefinition> catalogTweaks = DebloaterCatalogLoader.LoadAllTweaks();
            _debloatEngine.RefreshAllStates(catalogTweaks);

            StackPanel root = new StackPanel() { Margin = new Thickness(0, 0, 0, 12) };

            // Header & Controls Hero Card (Dashboard style)
            Border topCard = new Border()
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(18, 16, 18, 16),
                Margin = new Thickness(0, 0, 0, 12)
            };
            topCard.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
            topCard.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

            StackPanel topCardStack = new StackPanel();

            Grid heroHeaderGrid = new Grid();
            heroHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });
            heroHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });

            Border boostIconCircle = CreateHeroIconCircle(
                "M12 2L14.4 8.6L21 11L14.4 13.4L12 20L9.6 13.4L3 11L9.6 8.6L12 2Z",
                Color.FromRgb(59, 130, 246));
            Grid.SetColumn(boostIconCircle, 0);
            heroHeaderGrid.Children.Add(boostIconCircle);

            StackPanel heroRightCol = new StackPanel() { VerticalAlignment = VerticalAlignment.Center };

            StackPanel infoStack = new StackPanel() { VerticalAlignment = VerticalAlignment.Center };
            TextBlock lblTitle = new TextBlock()
            {
                Text = T("OptiBoost_Title", "OptiBoost"),
                FontSize = 15,
                FontWeight = FontWeights.SemiBold
            };
            lblTitle.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
            TextBlock lblSub = new TextBlock()
            {
                Text = T("OptiBoost_Subtitle", "OptiBoost evaluates your installed hardware and Windows edition to determine automatic optimization suggestions tailored to your PC, or lets you configure everything manually with pre-change snapshots and rollback."),
                FontSize = 11.5,
                Margin = new Thickness(0, 3, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            lblSub.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
            infoStack.Children.Add(lblTitle);
            infoStack.Children.Add(lblSub);
            heroRightCol.Children.Add(infoStack);

            WrapPanel btnPanel = new WrapPanel()
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 0)
            };

            _chkDebloatRestorePoint = new CheckBox()
            {
                Content = "🛡️ " + T("Debloater_Chk_RestorePoint", "Restore Point"),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 8, 4),
                ToolTip = T("Debloater_Chk_RestorePoint_Tooltip", "Create a Windows System Restore Point before applying (auto-enabled when Medium/High risk tweaks are selected)")
            };
            _chkDebloatRestorePoint.SetResourceReference(CheckBox.ForegroundProperty, "BrushTextPrimary");
            _chkDebloatRestorePoint.Click += (s, e) => { _userToggledRestorePoint = true; };

            Button btnSelectAll = new Button() { Content = T("Btn_SelectAll", "Select All"), Height = 28, Padding = new Thickness(10, 0, 10, 0), FontSize = 11, Margin = new Thickness(0, 0, 6, 4) };
            btnSelectAll.SetResourceReference(Button.StyleProperty, "BtnDefault");
            btnSelectAll.Click += (s, e) => { foreach (var kv in _debloatChecks) kv.Key.IsChecked = true; };

            Button btnClearAll = new Button() { Content = T("Btn_ClearAll", "Clear"), Height = 28, Padding = new Thickness(10, 0, 10, 0), FontSize = 11, Margin = new Thickness(0, 0, 6, 4) };
            btnClearAll.SetResourceReference(Button.StyleProperty, "BtnDefault");
            btnClearAll.Click += (s, e) => { foreach (var kv in _debloatChecks) kv.Key.IsChecked = false; };

            Button btnDryRun = new Button() { Content = "🔍 " + T("Debloater_DryRun", "Dry-Run"), Height = 28, Padding = new Thickness(10, 0, 10, 0), FontSize = 11, Margin = new Thickness(0, 0, 6, 4) };
            btnDryRun.SetResourceReference(Button.StyleProperty, "BtnDefault");
            btnDryRun.Click += (s, e) =>
            {
                List<DebloatTweakDefinition> selected = GetSelectedDebloatDefinitions();
                if (selected.Count == 0)
                {
                    OptiDialog.Show(T("Debloater_NoneSelected", "Select at least one debloat tweak to apply or simulate."), "OptiAssist - OptiBoost", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                ShowDryRunDialog(selected);
            };

            Button btnRevertSession = new Button() { Content = "↩ " + T("Debloater_RevertSession", "Revert Last Session"), Height = 28, Padding = new Thickness(10, 0, 10, 0), FontSize = 11, Margin = new Thickness(0, 0, 6, 4) };
            btnRevertSession.SetResourceReference(Button.StyleProperty, "BtnDefault");
            btnRevertSession.IsEnabled = (DebloaterEngine.GetBackupSessionFilesNewestFirst().Count > 0);
            btnRevertSession.Click += (s, e) =>
            {
                MessageBoxResult confirm = OptiDialog.Show(
                    T("Debloater_ConfirmRevertSession", "Revert all changes from the most recent Windows Debloater backup session?"),
                    "OptiAssist - OptiBoost",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (confirm != MessageBoxResult.Yes) return;

                if (_host != null) _host.OpenLogWindow();
                string sessionId;
                bool ok = _debloatEngine.RevertLatestBackupSession(HostLog, out sessionId);
                RebuildDebloaterView();
                if (ok)
                {
                    OptiDialog.Show(
                        string.Format(T("Debloater_Msg_RevertedSession", "Backup session '{0}' was reverted successfully."), sessionId),
                        "OptiAssist - OptiBoost",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                else
                {
                    OptiDialog.Show(
                        T("Debloater_Msg_NoSnapshot", "No backup snapshot was found for this operation."),
                        "OptiAssist - OptiBoost",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            };

            Button btnCopyReport = new Button() { Content = "📋 " + T("Debloater_CopyReport", "Report Summary"), Height = 28, Padding = new Thickness(10, 0, 10, 0), FontSize = 11, Margin = new Thickness(0, 0, 6, 4) };
            btnCopyReport.SetResourceReference(Button.StyleProperty, "BtnDefault");
            btnCopyReport.Click += (s, e) =>
            {
                List<DebloatTweakDefinition> appliedList = new List<DebloatTweakDefinition>();
                for (int i = 0; i < _debloatChecks.Count; i++)
                {
                    if (_debloatChecks[i].Value != null && (_debloatChecks[i].Value.CurrentState == DebloatTweakState.Applied || _debloatChecks[i].Key.IsChecked == true))
                    {
                        appliedList.Add(_debloatChecks[i].Value);
                    }
                }
                string summary = _debloatEngine.GenerateMaintenanceReportSummary(appliedList, _lastDebloatSessionId, T, _selectedProfile);
                try { Clipboard.SetText(summary); } catch { }
                OptiDialog.Show(
                    T("Debloater_Msg_ReportCopied", "Structured Windows Debloater summary copied to clipboard for the Maintenance Report!"),
                    "OptiAssist - OptiBoost",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            };

            Button btnApplySelected = new Button() { Content = "🚀 " + T("Debloater_ApplySelected", "Apply Selected"), Height = 28, Padding = new Thickness(14, 0, 14, 0), FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 4) };
            btnApplySelected.SetResourceReference(Button.StyleProperty, "BtnAccent");
            btnApplySelected.Click += (s, e) =>
            {
                List<DebloatTweakDefinition> selected = GetSelectedDebloatDefinitions();
                if (selected.Count == 0)
                {
                    OptiDialog.Show(T("Debloater_NoneSelected", "Select at least one debloat tweak to apply or simulate."), "OptiAssist - OptiBoost", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                List<DebloatTweakDefinition> filtered = FilterAndConfirmDebloatDefinitions(selected);
                if (filtered.Count == 0) return;
                MessageBoxResult confirm = OptiDialog.Show(
                    string.Format(T("Debloater_ConfirmBatch", "Apply {0} selected Windows Debloater tweaks with automatic snapshot backup?"), filtered.Count),
                    "OptiAssist - OptiBoost",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (confirm != MessageBoxResult.Yes) return;
                RunDeclarativeDebloatAsync(filtered, btnApplySelected);
            };

            btnPanel.Children.Add(_chkDebloatRestorePoint);
            btnPanel.Children.Add(btnSelectAll);
            btnPanel.Children.Add(btnClearAll);
            btnPanel.Children.Add(btnDryRun);
            btnPanel.Children.Add(btnRevertSession);
            btnPanel.Children.Add(btnCopyReport);
            btnPanel.Children.Add(btnApplySelected);

            // Auto-detected Profile Strip ABOVE the action buttons (Dashboard recommendation strip style)
            PlatformDiagnosticSnapshot diagSnapshot = (_host != null) ? _host.PlatformDiagnostic : PlatformDiagnosticService.Instance.GetSnapshot(false);
            string recProfileCode = (diagSnapshot != null && diagSnapshot.ProfileRecommendation != null)
                ? diagSnapshot.ProfileRecommendation.ProfileCode
                : "conventional";

            if (string.IsNullOrEmpty(_selectedProfile))
            {
                _selectedProfile = recProfileCode;
            }

            if (diagSnapshot != null && diagSnapshot.ProfileRecommendation != null)
            {
                Border recStrip = new Border()
                {
                    BorderThickness = new Thickness(0, 1, 0, 1),
                    Padding = new Thickness(0, 8, 0, 8),
                    Margin = new Thickness(0, 10, 0, 2)
                };
                recStrip.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

                Grid recGrid = new Grid();
                recGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });
                recGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });

                TextBlock recIcon = new TextBlock()
                {
                    Text = "⭐",
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                Grid.SetColumn(recIcon, 0);
                recGrid.Children.Add(recIcon);

                StackPanel spRec = new StackPanel() { VerticalAlignment = VerticalAlignment.Center };
                TextBlock recTitleTb = new TextBlock()
                {
                    Text = T("Debloater_Rec_Banner_Title", "Auto-Detected Profile:") + " " + diagSnapshot.ProfileRecommendation.Title + " (" + diagSnapshot.ProfileRecommendation.ConfidenceLevel + " " + T("Debloater_Confidence", "Confidence") + ")",
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                };
                recTitleTb.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
                spRec.Children.Add(recTitleTb);

                if (diagSnapshot.ProfileRecommendation.Reasons != null && diagSnapshot.ProfileRecommendation.Reasons.Count > 0)
                {
                    TextBlock reasonsTb = new TextBlock()
                    {
                        Text = string.Join(" • ", diagSnapshot.ProfileRecommendation.Reasons.ToArray()),
                        FontSize = 10.5,
                        Margin = new Thickness(0, 2, 0, 0),
                        TextWrapping = TextWrapping.Wrap
                    };
                    reasonsTb.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
                    spRec.Children.Add(reasonsTb);
                }

                Grid.SetColumn(spRec, 1);
                recGrid.Children.Add(spRec);
                recStrip.Child = recGrid;
                heroRightCol.Children.Add(recStrip);
            }

            Grid.SetColumn(heroRightCol, 1);
            heroHeaderGrid.Children.Add(heroRightCol);
            topCardStack.Children.Add(heroHeaderGrid);
            topCard.Child = topCardStack;
            root.Children.Add(topCard);

            // Card 2: Action Buttons & Filter Bar
            Border actionsCard = new Border()
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 10)
            };
            actionsCard.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
            actionsCard.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");
            btnPanel.Margin = new Thickness(0);

            StackPanel actionsStack = new StackPanel();
            actionsStack.Children.Add(btnPanel);

            // Card 3: Approved Profiles (Common Tasks grid style)
            Border profilesCard = new Border()
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 0, 10)
            };
            profilesCard.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
            profilesCard.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

            StackPanel profilesStack = new StackPanel();
            TextBlock lblPresets = new TextBlock()
            {
                Text = T("Debloater_Presets_Label", "Profiles:"),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8)
            };
            lblPresets.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
            profilesStack.Children.Add(lblPresets);

            System.Windows.Controls.Primitives.UniformGrid presetGrid = new System.Windows.Controls.Primitives.UniformGrid()
            {
                Columns = 4,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            presetGrid.Children.Add(CreateProfilePresetButton("🎮 " + T("Debloater_Preset_Gaming", "Gaming PC"), "gaming", string.Equals(recProfileCode, "gaming", StringComparison.OrdinalIgnoreCase)));
            presetGrid.Children.Add(CreateProfilePresetButton("🛠️ " + T("Debloater_Preset_Workstation", "Workstation"), "workstation", string.Equals(recProfileCode, "workstation", StringComparison.OrdinalIgnoreCase)));
            presetGrid.Children.Add(CreateProfilePresetButton("⚡ " + T("Debloater_Preset_Hybrid", "Hybrid"), "hybrid", string.Equals(recProfileCode, "hybrid", StringComparison.OrdinalIgnoreCase)));
            presetGrid.Children.Add(CreateProfilePresetButton("🖥️ " + T("Debloater_Preset_Conventional", "Conventional Desktop"), "conventional", string.Equals(recProfileCode, "conventional", StringComparison.OrdinalIgnoreCase)));
            presetGrid.Children.Add(CreateProfilePresetButton("💻 " + T("Debloater_Preset_Laptop", "Laptop"), "laptop", string.Equals(recProfileCode, "laptop", StringComparison.OrdinalIgnoreCase)));
            presetGrid.Children.Add(CreateProfilePresetButton("🔥 " + T("Debloater_Preset_LaptopGaming", "Gaming Laptop"), "laptopGaming", string.Equals(recProfileCode, "laptopGaming", StringComparison.OrdinalIgnoreCase)));
            presetGrid.Children.Add(CreateProfilePresetButton("🪶 " + T("Debloater_Preset_Ultraportable", "Ultraportable"), "ultraportable", string.Equals(recProfileCode, "ultraportable", StringComparison.OrdinalIgnoreCase)));
            profilesStack.Children.Add(presetGrid);
            profilesCard.Child = profilesStack;

            // Filter Bar (Category + Quick Search + Risk Counter)
            Grid filterBar = new Grid() { Margin = new Thickness(0, 10, 0, 0) };
            filterBar.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });
            filterBar.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
            filterBar.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });

            ComboBox cmbCat = new ComboBox()
            {
                Width = 185,
                Height = 28,
                FontSize = 11,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            KeyValuePair<string, string>[] categories = new KeyValuePair<string, string>[]
            {
                new KeyValuePair<string, string>("all", T("Debloater_Cat_All", "All Categories")),
                new KeyValuePair<string, string>("power", T("Debloater_Cat_Power", "⚡ Power & Plans")),
                new KeyValuePair<string, string>("appearance_ui", T("Debloater_Cat_Appearance", "🎨 Appearance & UI")),
                new KeyValuePair<string, string>("services", T("Debloater_Cat_Services", "⚙️ Windows Services")),
                new KeyValuePair<string, string>("features_capabilities", T("Debloater_Cat_Features", "🧩 Features & Capabilities")),
                new KeyValuePair<string, string>("policies_gpo", T("Debloater_Cat_Policies", "📜 Policies (GPO)")),
                new KeyValuePair<string, string>("security_best_effort", T("Debloater_Cat_Security", "🛡️ Security (Best Effort)")),
                new KeyValuePair<string, string>("apps_ctt", T("Debloater_Cat_Apps", "📦 Apps & Curated"))
            };
            int selCatIdx = 0;
            for (int c = 0; c < categories.Length; c++)
            {
                cmbCat.Items.Add(new ComboBoxItem() { Content = categories[c].Value, Tag = categories[c].Key });
                if (string.Equals(categories[c].Key, _selectedDebloatCategory, StringComparison.OrdinalIgnoreCase)) selCatIdx = c;
            }
            cmbCat.SelectedIndex = selCatIdx;
            cmbCat.SelectionChanged += (s, e) =>
            {
                ComboBoxItem sel = cmbCat.SelectedItem as ComboBoxItem;
                _selectedDebloatCategory = (sel != null && sel.Tag != null) ? sel.Tag.ToString() : "all";
                ApplyDebloatFilters();
            };
            Grid.SetColumn(cmbCat, 0);
            filterBar.Children.Add(cmbCat);

            Grid searchBoxHost = new Grid() { Margin = new Thickness(0, 0, 10, 0) };
            TextBox txtSearch = new TextBox()
            {
                Height = 28,
                FontSize = 11,
                Padding = new Thickness(8, 0, 8, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Text = _debloatSearchText ?? ""
            };
            TextBlock lblHint = new TextBlock()
            {
                Text = "🔍 " + T("Debloater_Search_Placeholder", "Quick search tweaks by title, description or ID..."),
                FontSize = 11,
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Visibility = string.IsNullOrEmpty(_debloatSearchText) ? Visibility.Visible : Visibility.Collapsed
            };
            lblHint.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
            txtSearch.TextChanged += (s, e) =>
            {
                _debloatSearchText = txtSearch.Text ?? "";
                lblHint.Visibility = string.IsNullOrEmpty(_debloatSearchText) ? Visibility.Visible : Visibility.Collapsed;
                ApplyDebloatFilters();
            };
            searchBoxHost.Children.Add(txtSearch);
            searchBoxHost.Children.Add(lblHint);
            Grid.SetColumn(searchBoxHost, 1);
            filterBar.Children.Add(searchBoxHost);

            _txtDebloatRiskCounter = new TextBlock()
            {
                Text = "",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            _txtDebloatRiskCounter.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
            Grid.SetColumn(_txtDebloatRiskCounter, 2);
            filterBar.Children.Add(_txtDebloatRiskCounter);

            actionsStack.Children.Add(filterBar);
            actionsCard.Child = actionsStack;
            root.Children.Add(actionsCard);
            root.Children.Add(profilesCard);

            // Dashboard-style Summary Tiles (Recommended / Available / Caution)
            int availCount = 0;
            int recCount = 0;
            int cautionCount = 0;
            for (int cIdx = 0; cIdx < catalogTweaks.Count; cIdx++)
            {
                DebloatTweakDefinition ct = catalogTweaks[cIdx];
                if (ct == null || !ct.IsApplicable) continue;
                availCount++;
                if (IsTweakRecommended(ct)) recCount++;
                if (IsTweakCaution(ct)) cautionCount++;
            }

            Grid summaryGrid = new Grid() { Margin = new Thickness(0, 0, 0, 10) };
            summaryGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
            summaryGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(10) });
            summaryGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
            summaryGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(10) });
            summaryGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });

            _tileDebloatRecommended = CreateDebloatSummaryTile("✨ " + T("Debloater_View_Recommended", "Recommended"), recCount.ToString(), "recommended", "BrushAccent");
            Grid.SetColumn(_tileDebloatRecommended, 0);
            summaryGrid.Children.Add(_tileDebloatRecommended);

            _tileDebloatAll = CreateDebloatSummaryTile("📦 " + T("Debloater_View_Available", "Available"), availCount.ToString(), "all", "BrushTextPrimary");
            Grid.SetColumn(_tileDebloatAll, 2);
            summaryGrid.Children.Add(_tileDebloatAll);

            _tileDebloatCaution = CreateDebloatSummaryTile("⚠️ " + T("Debloater_View_Caution", "Caution / General Use"), cautionCount.ToString(), "caution", "BrushWarning");
            Grid.SetColumn(_tileDebloatCaution, 4);
            summaryGrid.Children.Add(_tileDebloatCaution);

            root.Children.Add(summaryGrid);
            UpdateDebloatSummaryTileStyles();

            _debloatCautionBanner = new Border()
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 10),
                Visibility = Visibility.Collapsed
            };
            _debloatCautionBanner.Background = new SolidColorBrush(Color.FromArgb(24, 245, 158, 11));
            _debloatCautionBanner.BorderBrush = new SolidColorBrush(Color.FromArgb(120, 245, 158, 11));
            _txtDebloatCautionBanner = new TextBlock()
            {
                Text = T("Debloater_Caution_Banner", "⚠️ Caution: Selected items include optimizations that may affect general-purpose features (such as printing, Windows Search, or legacy app display). Review before applying."),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            _txtDebloatCautionBanner.SetResourceReference(TextBlock.ForegroundProperty, "BrushWarning");
            _debloatCautionBanner.Child = _txtDebloatCautionBanner;
            root.Children.Add(_debloatCautionBanner);

            _debloatProgressOverlay = new Border()
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(28),
                Margin = new Thickness(0, 4, 0, 10),
                Visibility = Visibility.Collapsed
            };
            _debloatProgressOverlay.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
            _debloatProgressOverlay.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

            StackPanel overlayCenter = new StackPanel()
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            _txtDebloatProgressTitle = new TextBlock()
            {
                Text = T("OptiBoost_Overlay_Title", "⏳ Applying selected optimizations..."),
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            _txtDebloatProgressTitle.SetResourceReference(TextBlock.ForegroundProperty, "BrushAccent");
            overlayCenter.Children.Add(_txtDebloatProgressTitle);

            _txtDebloatProgressItem = new TextBlock()
            {
                Text = "",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 16)
            };
            _txtDebloatProgressItem.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
            overlayCenter.Children.Add(_txtDebloatProgressItem);

            _pbDebloatProgress = new ProgressBar()
            {
                Height = 8,
                Width = 340,
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Margin = new Thickness(0, 0, 0, 14)
            };
            _pbDebloatProgress.SetResourceReference(ProgressBar.ForegroundProperty, "BrushAccent");
            _pbDebloatProgress.SetResourceReference(ProgressBar.BackgroundProperty, "BrushBgPrimary");
            overlayCenter.Children.Add(_pbDebloatProgress);

            _btnDebloatProgressTerminal = new Button()
            {
                Content = ">_ " + T("Btn_CheckStatusTerminal", "Check Status via Terminal"),
                Height = 30,
                Padding = new Thickness(16, 0, 16, 0),
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                Cursor = Cursors.Hand
            };
            _btnDebloatProgressTerminal.SetResourceReference(Button.StyleProperty, "BtnDefault");
            _btnDebloatProgressTerminal.Click += (s, e) =>
            {
                if (_host != null) _host.OpenLogWindow();
            };
            overlayCenter.Children.Add(_btnDebloatProgressTerminal);

            _debloatProgressOverlay.Child = overlayCenter;
            root.Children.Add(_debloatProgressOverlay);

            _debloatCardsHost = new StackPanel();
            root.Children.Add(_debloatCardsHost);

            // Tweak Cards
            for (int i = 0; i < catalogTweaks.Count; i++)
            {
                DebloatTweakDefinition tweak = catalogTweaks[i];
                if (tweak == null || !tweak.IsApplicable) continue;

                Border card = new Border()
                {
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(12, 10, 12, 10),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                card.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
                card.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

                Grid row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });

                CheckBox chk = new CheckBox()
                {
                    IsChecked = false,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 12, 0)
                };
                chk.Checked += (s, e) => UpdateDebloatRiskCounter();
                chk.Unchecked += (s, e) => UpdateDebloatRiskCounter();
                Grid.SetColumn(chk, 0);
                row.Children.Add(chk);

                StackPanel textCol = new StackPanel() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
                WrapPanel headerRow = new WrapPanel() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

                TextBlock titleTxt = new TextBlock()
                {
                    Text = T(tweak.titleKey, tweak.titleFallback),
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                titleTxt.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
                headerRow.Children.Add(titleTxt);

                headerRow.Children.Add(CreateStateBadge(tweak.CurrentState));
                if (!string.Equals(tweak.risk, "low", StringComparison.OrdinalIgnoreCase))
                {
                    headerRow.Children.Add(CreateRiskBadge(tweak.risk));
                }
                if (!string.IsNullOrEmpty(tweak.HardwareConditionBadge))
                {
                    headerRow.Children.Add(CreateHardwareConditionBadge(tweak.HardwareConditionBadge, tweak.HardwareConditionReason, tweak.ForceUncheckedByCondition));
                }

                TextBlock descTxt = new TextBlock()
                {
                    Text = T(tweak.descKey, tweak.descFallback),
                    FontSize = 11,
                    Margin = new Thickness(0, 3, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                };
                descTxt.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");

                textCol.Children.Add(headerRow);
                textCol.Children.Add(descTxt);

                if (!string.IsNullOrEmpty(tweak.HardwareConditionReason))
                {
                    TextBlock hwNote = new TextBlock()
                    {
                        Text = "ℹ️ " + tweak.HardwareConditionReason,
                        FontSize = 10.5,
                        Margin = new Thickness(0, 3, 0, 0),
                        TextWrapping = TextWrapping.Wrap,
                        Visibility = tweak.ShowConditionNoteOnlyWhenChecked ? Visibility.Collapsed : Visibility.Visible
                    };
                    hwNote.SetResourceReference(TextBlock.ForegroundProperty, tweak.ForceUncheckedByCondition ? "BrushWarning" : "BrushAccent");
                    textCol.Children.Add(hwNote);

                    if (tweak.ShowConditionNoteOnlyWhenChecked)
                    {
                        TextBlock capturedHwNote = hwNote;
                        chk.Checked += (s, e) => { capturedHwNote.Visibility = Visibility.Visible; };
                        chk.Unchecked += (s, e) => { capturedHwNote.Visibility = Visibility.Collapsed; };
                    }
                }

                if (tweak.warnings != null && tweak.warnings.Count > 0)
                {
                    TextBlock warnNote = new TextBlock()
                    {
                        Text = "⚠️ " + string.Join(" ", tweak.warnings.ToArray()),
                        FontSize = 10.5,
                        Margin = new Thickness(0, 3, 0, 0),
                        TextWrapping = TextWrapping.Wrap,
                        Visibility = Visibility.Collapsed
                    };
                    warnNote.SetResourceReference(TextBlock.ForegroundProperty, "BrushWarning");
                    textCol.Children.Add(warnNote);

                    TextBlock capturedWarnNote = warnNote;
                    chk.Checked += (s, e) => { capturedWarnNote.Visibility = Visibility.Visible; };
                    chk.Unchecked += (s, e) => { capturedWarnNote.Visibility = Visibility.Collapsed; };
                }

                Grid.SetColumn(textCol, 1);
                row.Children.Add(textCol);

                StackPanel actionCol = new StackPanel() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                DebloatTweakDefinition captured = tweak;

                if (!string.IsNullOrEmpty(tweak.QuickActionUri))
                {
                    string capturedUri = tweak.QuickActionUri;
                    Button btnQuickUri = new Button()
                    {
                        Content = string.IsNullOrEmpty(tweak.QuickActionLabel) ? "🔗 Open" : tweak.QuickActionLabel,
                        Height = 28,
                        Padding = new Thickness(10, 0, 10, 0),
                        FontSize = 11,
                        Margin = new Thickness(0, 0, 6, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = capturedUri
                    };
                    btnQuickUri.SetResourceReference(Button.StyleProperty, "BtnDefault");
                    btnQuickUri.Click += (s, e) =>
                    {
                        try { Process.Start(new ProcessStartInfo(capturedUri) { UseShellExecute = true }); }
                        catch (Exception ex) { HostLog("[Debloater] Could not open " + capturedUri + ": " + ex.Message); }
                    };
                    actionCol.Children.Add(btnQuickUri);
                }

                if (tweak.HasBackupSnapshot)
                {
                    Button btnRevertOne = new Button()
                    {
                        Content = "↩ " + T("Debloater_Btn_Revert", "Revert"),
                        Height = 28,
                        Padding = new Thickness(10, 0, 10, 0),
                        FontSize = 11,
                        Margin = new Thickness(0, 0, 6, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    btnRevertOne.SetResourceReference(Button.StyleProperty, "BtnDefault");
                    btnRevertOne.Click += (s, e) =>
                    {
                        string tTitle = T(captured.titleKey, captured.titleFallback);
                        MessageBoxResult res = OptiDialog.Show(
                            string.Format(T("Debloater_ConfirmRevertOne", "Revert tweak '{0}' using the most recent snapshot backup?"), tTitle),
                            "OptiAssist - OptiBoost",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Question);
                        if (res != MessageBoxResult.Yes) return;

                        if (_host != null) _host.OpenLogWindow();
                        bool ok = _debloatEngine.RevertSingleTweak(captured.id, HostLog);
                        RebuildDebloaterView();
                        if (ok)
                        {
                            OptiDialog.Show(
                                string.Format(T("Debloater_Msg_RevertedOne", "Tweak '{0}' was reverted from snapshot."), tTitle),
                                "OptiAssist - OptiBoost",
                                MessageBoxButton.OK,
                                MessageBoxImage.Information);
                        }
                    };
                    actionCol.Children.Add(btnRevertOne);
                }

                Button btnApplyOne = new Button()
                {
                    Content = "▶ " + T("Btn_Apply", "Apply"),
                    Height = 28,
                    Padding = new Thickness(12, 0, 12, 0),
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center
                };
                btnApplyOne.SetResourceReference(Button.StyleProperty, "BtnDefault");
                btnApplyOne.Click += (s, e) =>
                {
                    List<DebloatTweakDefinition> singleList = new List<DebloatTweakDefinition>() { captured };
                    List<DebloatTweakDefinition> confirmed = FilterAndConfirmDebloatDefinitions(singleList);
                    if (confirmed.Count > 0)
                    {
                        RunDeclarativeDebloatAsync(confirmed, btnApplyOne);
                    }
                };
                actionCol.Children.Add(btnApplyOne);

                Grid.SetColumn(actionCol, 2);
                row.Children.Add(actionCol);

                card.Child = row;
                _debloatCardsHost.Children.Add(card);
                _debloatChecks.Add(new KeyValuePair<CheckBox, DebloatTweakDefinition>(chk, tweak));
                _debloatCards.Add(new KeyValuePair<Border, DebloatTweakDefinition>(card, tweak));
            }

            if (!string.IsNullOrEmpty(_selectedProfile))
            {
                ApplyDebloaterProfile(_selectedProfile);
            }
            ApplyDebloatFilters();
            UpdateDebloatRiskCounter();

            return root;
        }

        private Button CreateProfilePresetButton(string label, string profileId, bool isRecommended)
        {
            string displayLabel = isRecommended ? label + " " + T("Debloater_Btn_Recommended", "(Recommended)") : label;
            Button btn = new Button()
            {
                Content = displayLabel,
                Height = 32,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 11,
                Margin = new Thickness(3)
            };
            btn.SetResourceReference(Button.StyleProperty, isRecommended ? "BtnAccent" : "BtnDefault");
            string capturedProfile = profileId;
            btn.Click += (s, e) =>
            {
                _selectedProfile = capturedProfile;
                ApplyDebloaterProfile(capturedProfile);
                if (_host != null && _host.Settings != null)
                {
                    _host.Settings.DebloaterProfileOverride = capturedProfile;
                    _host.SaveSettings();
                }
            };
            return btn;
        }

        private void ApplyDebloaterProfile(string profileId)
        {
            for (int i = 0; i < _debloatChecks.Count; i++)
            {
                DebloatTweakDefinition def = _debloatChecks[i].Value;
                if (def != null && def.profiles != null)
                {
                    if (def.ForceUncheckedByCondition)
                    {
                        _debloatChecks[i].Key.IsChecked = false;
                    }
                    else
                    {
                        string mode = def.profiles.GetModeForProfile(profileId);
                        _debloatChecks[i].Key.IsChecked = string.Equals(mode, "on", StringComparison.OrdinalIgnoreCase);
                    }
                }
                else
                {
                    _debloatChecks[i].Key.IsChecked = false;
                }
            }
            UpdateDebloatRiskCounter();
        }

        private void ApplyDebloatFilters()
        {
            string cat = (_selectedDebloatCategory ?? "all").Trim().ToLowerInvariant();
            string query = (_debloatSearchText ?? "").Trim();

            for (int i = 0; i < _debloatCards.Count; i++)
            {
                Border card = _debloatCards[i].Key;
                DebloatTweakDefinition tweak = _debloatCards[i].Value;
                if (card == null || tweak == null) continue;

                bool catOk = (cat == "all" || string.Equals(tweak.category ?? "", cat, StringComparison.OrdinalIgnoreCase));
                bool viewOk = true;
                if (string.Equals(_debloatViewMode, "recommended", StringComparison.OrdinalIgnoreCase))
                {
                    viewOk = IsTweakRecommended(tweak);
                }
                else if (string.Equals(_debloatViewMode, "caution", StringComparison.OrdinalIgnoreCase))
                {
                    viewOk = IsTweakCaution(tweak);
                }
                bool searchOk = true;
                if (!string.IsNullOrEmpty(query))
                {
                    string title = T(tweak.titleKey, tweak.titleFallback);
                    string desc = T(tweak.descKey, tweak.descFallback);
                    searchOk = (title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                desc.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                (tweak.id != null && tweak.id.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) ||
                                (tweak.category != null && tweak.category.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0));
                }

                card.Visibility = (catOk && viewOk && searchOk) ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private bool IsTweakRecommended(DebloatTweakDefinition tweak)
        {
            if (tweak == null || tweak.profiles == null || tweak.ForceUncheckedByCondition) return false;
            string profileKey = string.IsNullOrEmpty(_selectedProfile) ? "hybrid" : _selectedProfile;
            string mode = tweak.profiles.GetModeForProfile(profileKey);
            return string.Equals(mode, "on", StringComparison.OrdinalIgnoreCase);
        }

        private bool IsTweakCaution(DebloatTweakDefinition tweak)
        {
            if (tweak == null) return false;
            if (tweak.warnings != null && tweak.warnings.Count > 0) return true;
            string r = (tweak.risk ?? "low").Trim().ToLowerInvariant();
            return (r == "medium" || r == "high" || r == "irreversible");
        }

        private Border CreateDebloatSummaryTile(string label, string countText, string viewMode, string valueColorKey)
        {
            Border tile = new Border()
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1.5),
                Padding = new Thickness(12, 8, 12, 8),
                Cursor = Cursors.Hand
            };
            tile.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
            tile.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

            StackPanel sp = new StackPanel();
            TextBlock lbl = new TextBlock()
            {
                Text = label,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold
            };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");

            TextBlock val = new TextBlock()
            {
                Text = countText,
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 2, 0, 0)
            };
            val.SetResourceReference(TextBlock.ForegroundProperty, valueColorKey);

            sp.Children.Add(lbl);
            sp.Children.Add(val);
            tile.Child = sp;

            string capturedMode = viewMode;
            tile.MouseLeftButtonUp += (s, e) =>
            {
                _debloatViewMode = string.Equals(_debloatViewMode, capturedMode, StringComparison.OrdinalIgnoreCase) ? "all" : capturedMode;
                UpdateDebloatSummaryTileStyles();
                ApplyDebloatFilters();
            };
            return tile;
        }

        private void UpdateDebloatSummaryTileStyles()
        {
            if (_tileDebloatRecommended != null)
            {
                _tileDebloatRecommended.SetResourceReference(Border.BorderBrushProperty,
                    string.Equals(_debloatViewMode, "recommended", StringComparison.OrdinalIgnoreCase) ? "BrushAccent" : "BrushBorderCard");
            }
            if (_tileDebloatAll != null)
            {
                _tileDebloatAll.SetResourceReference(Border.BorderBrushProperty,
                    string.Equals(_debloatViewMode, "all", StringComparison.OrdinalIgnoreCase) ? "BrushAccent" : "BrushBorderCard");
            }
            if (_tileDebloatCaution != null)
            {
                _tileDebloatCaution.SetResourceReference(Border.BorderBrushProperty,
                    string.Equals(_debloatViewMode, "caution", StringComparison.OrdinalIgnoreCase) ? "BrushWarning" : "BrushBorderCard");
            }
        }

        private void UpdateDebloatRiskCounter()
        {
            if (_txtDebloatRiskCounter == null) return;
            int total = 0;
            int low = 0;
            int med = 0;
            int high = 0;

            for (int i = 0; i < _debloatChecks.Count; i++)
            {
                if (_debloatChecks[i].Key.IsChecked == true && _debloatChecks[i].Value != null)
                {
                    total++;
                    string r = (_debloatChecks[i].Value.risk ?? "low").Trim().ToLowerInvariant();
                    if (r == "high" || r == "irreversible") high++;
                    else if (r == "medium") med++;
                    else low++;
                }
            }

            _txtDebloatRiskCounter.Text = string.Format(
                T("Debloater_RiskCounter_Fmt", "Selected: {0}  (Low: {1} | Med: {2} | High: {3})"),
                total, low, med, high);

            if (_debloatCautionBanner != null)
            {
                bool hasSelectedWarnings = false;
                for (int i = 0; i < _debloatChecks.Count; i++)
                {
                    if (_debloatChecks[i].Key.IsChecked == true &&
                        _debloatChecks[i].Value != null &&
                        _debloatChecks[i].Value.warnings != null &&
                        _debloatChecks[i].Value.warnings.Count > 0)
                    {
                        hasSelectedWarnings = true;
                        break;
                    }
                }
                _debloatCautionBanner.Visibility = hasSelectedWarnings ? Visibility.Visible : Visibility.Collapsed;
            }

            if (_chkDebloatRestorePoint != null && !_userToggledRestorePoint)
            {
                _chkDebloatRestorePoint.IsChecked = (med > 0 || high > 0);
            }
        }

        private Border CreateStateBadge(DebloatTweakState state)
        {
            string text;
            Color bgCol;
            Color fgCol;

            if (state == DebloatTweakState.Applied)
            {
                text = T("Debloater_State_Applied", "✔ Applied");
                bgCol = Color.FromArgb(35, 16, 185, 129);
                fgCol = Color.FromRgb(16, 185, 129);
            }
            else if (state == DebloatTweakState.Partial)
            {
                text = T("Debloater_State_Partial", "⚠ Partial");
                bgCol = Color.FromArgb(35, 245, 158, 11);
                fgCol = Color.FromRgb(245, 158, 11);
            }
            else
            {
                text = T("Debloater_State_Pending", "○ Pending");
                bgCol = Color.FromArgb(25, 148, 163, 184);
                fgCol = Color.FromRgb(148, 163, 184);
            }

            Border b = new Border()
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(bgCol),
                BorderBrush = new SolidColorBrush(fgCol),
                BorderThickness = new Thickness(1)
            };
            b.Child = new TextBlock()
            {
                Text = text,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(fgCol)
            };
            return b;
        }

        private Border CreateRiskBadge(string risk)
        {
            string r = (risk ?? "low").Trim().ToLowerInvariant();
            string text = (r == "high" || r == "irreversible")
                ? T("Debloater_Risk_High", "High Risk")
                : T("Debloater_Risk_Medium", "Medium Risk");
            Color fgCol = (r == "high" || r == "irreversible")
                ? Color.FromRgb(239, 68, 68)
                : Color.FromRgb(245, 158, 11);
            Color bgCol = Color.FromArgb(30, fgCol.R, fgCol.G, fgCol.B);

            Border b = new Border()
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(bgCol)
            };
            b.Child = new TextBlock()
            {
                Text = "⚠ " + text,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(fgCol)
            };
            return b;
        }

        private Border CreateHardwareConditionBadge(string badgeText, string tooltipReason, bool isWarningStyle)
        {
            Color fgCol = isWarningStyle
                ? Color.FromRgb(245, 158, 11)
                : Color.FromRgb(14, 165, 233);
            Color bgCol = Color.FromArgb(28, fgCol.R, fgCol.G, fgCol.B);

            Border b = new Border()
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(bgCol),
                BorderBrush = new SolidColorBrush(fgCol),
                BorderThickness = new Thickness(1),
                ToolTip = string.IsNullOrEmpty(tooltipReason) ? badgeText : tooltipReason
            };
            b.Child = new TextBlock()
            {
                Text = "🔧 " + badgeText,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(fgCol)
            };
            return b;
        }

        private List<DebloatTweakDefinition> GetSelectedDebloatDefinitions()
        {
            List<DebloatTweakDefinition> selected = new List<DebloatTweakDefinition>();
            for (int i = 0; i < _debloatChecks.Count; i++)
            {
                if (_debloatChecks[i].Key.IsChecked == true && _debloatChecks[i].Value != null)
                {
                    selected.Add(_debloatChecks[i].Value);
                }
            }
            return selected;
        }

        private List<DebloatTweakDefinition> FilterAndConfirmDebloatDefinitions(List<DebloatTweakDefinition> input)
        {
            List<DebloatTweakDefinition> result = new List<DebloatTweakDefinition>();
            if (input == null || input.Count == 0) return result;
            if (_debloatEngine == null) _debloatEngine = new DebloaterEngine(_host);

            bool hasWpbt = false;
            bool hasEdge = false;
            bool hasBrave = false;

            for (int i = 0; i < input.Count; i++)
            {
                DebloatTweakDefinition item = input[i];
                if (item == null) continue;
                if (string.Equals(item.id, "dll-debloat-wpbt", StringComparison.OrdinalIgnoreCase)) hasWpbt = true;
                if (string.Equals(item.id, "dll-debloat-edge", StringComparison.OrdinalIgnoreCase)) hasEdge = true;
                if (string.Equals(item.id, "dll-debloat-brave", StringComparison.OrdinalIgnoreCase)) hasBrave = true;
            }

            bool allowWpbt = true;
            if (hasWpbt)
            {
                string oem = _debloatEngine.GetSystemOemManufacturer();
                string ff = _debloatEngine.IsLaptopSystem() ? "Laptop / Portable" : "Desktop";
                string wpbtMsg = string.Format(
                    T("Debloat_Wpbt_ConfirmPrompt",
                      "Medium Risk Warning — WPBT Execution\n\nDetected OEM: {0}\nForm Factor: {1}\n\nOn some OEM computers, disabling WPBT may block legitimate firmware utilities.\n\nDo you want to apply DisableWpbtExecution=1?"),
                    oem, ff);
                allowWpbt = (OptiDialog.Show(wpbtMsg, "OptiAssist - OptiBoost", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes);
            }

            bool allowBrowserPolicies = true;
            if (hasEdge || hasBrave)
            {
                string browsers = (hasEdge && hasBrave) ? "Microsoft Edge & Brave Browser" : (hasEdge ? "Microsoft Edge" : "Brave Browser");
                string browserMsg = string.Format(
                    T("Debloat_BrowserPolicy_ConfirmPrompt",
                      "Browser Enterprise Policy Notice\n\nApplying debloat policies to {0} writes corporate policy keys under HKLM\\SOFTWARE\\Policies. As a result, the browser menu will show 'Managed by your organization'.\n\nDo you want to continue?"),
                    browsers);
                allowBrowserPolicies = (OptiDialog.Show(browserMsg, "OptiAssist - OptiBoost", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes);
            }

            for (int i = 0; i < input.Count; i++)
            {
                DebloatTweakDefinition item = input[i];
                if (item == null) continue;
                if (string.Equals(item.id, "dll-debloat-wpbt", StringComparison.OrdinalIgnoreCase) && !allowWpbt) continue;
                if ((string.Equals(item.id, "dll-debloat-edge", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(item.id, "dll-debloat-brave", StringComparison.OrdinalIgnoreCase)) && !allowBrowserPolicies) continue;

                if (item.doubleConfirm)
                {
                    string tTitle = T(item.titleKey, item.titleFallback);
                    string warnBody = (item.warnings != null && item.warnings.Count > 0)
                        ? string.Join("\n", item.warnings.ToArray())
                        : T(item.descKey, item.descFallback);
                    MessageBoxResult step1 = OptiDialog.Show(
                        string.Format(T("Debloat_DoubleConfirm_Step1", "HIGH RISK CONFIRMATION (1/2)\n\n{0}\n\n{1}\n\nDo you want to proceed?"), tTitle, warnBody),
                        "OptiAssist - OptiBoost",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);
                    if (step1 != MessageBoxResult.Yes) continue;

                    MessageBoxResult step2 = OptiDialog.Show(
                        string.Format(T("Debloat_DoubleConfirm_Step2", "FINAL CONFIRMATION (2/2)\n\nAre you completely sure you want to apply '{0}'?\nThis action may be irreversible or long-running."), tTitle),
                        "OptiAssist - OptiBoost",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Exclamation);
                    if (step2 != MessageBoxResult.Yes) continue;
                }

                result.Add(item);
            }

            return result;
        }

        private void ShowDryRunDialog(List<DebloatTweakDefinition> selected)
        {
            string report = _debloatEngine.GenerateDryRunReport(selected, T);
            string title = T("Debloater_DryRun_WindowTitle", "OptiBoost — Dry-Run Preview");
            OptiDialog.ShowTextViewer(title, report, null, 780, 540);
        }

        private void RunDeclarativeDebloatAsync(List<DebloatTweakDefinition> tweaksToApply, Button triggerBtn)
        {
            if (tweaksToApply == null || tweaksToApply.Count == 0) return;

            object origContent = triggerBtn != null ? triggerBtn.Content : null;
            if (triggerBtn != null)
            {
                triggerBtn.IsEnabled = false;
                triggerBtn.Content = "⏳...";
            }

            if (_debloatCardsHost != null) _debloatCardsHost.Visibility = Visibility.Collapsed;
            if (_debloatProgressOverlay != null) _debloatProgressOverlay.Visibility = Visibility.Visible;
            if (_txtDebloatProgressTitle != null) _txtDebloatProgressTitle.Text = T("OptiBoost_Overlay_Title", "⏳ Applying selected optimizations...");
            if (_btnDebloatProgressTerminal != null) _btnDebloatProgressTerminal.Content = ">_ " + T("Btn_CheckStatusTerminal", "Check Status via Terminal");

            bool shouldCreateRestorePoint = (_chkDebloatRestorePoint != null && _chkDebloatRestorePoint.IsChecked == true);
            string activeProfile = _selectedProfile ?? "";

            if (_txtDebloatProgressItem != null)
            {
                string firstTitle = T(tweaksToApply[0].titleKey, tweaksToApply[0].titleFallback);
                _txtDebloatProgressItem.Text = shouldCreateRestorePoint
                    ? T("OptiBoost_Overlay_RestorePoint", "🛡️ Creating Windows System Restore Point...")
                    : string.Format("✨ (1/{0}) {1}", tweaksToApply.Count, firstTitle);
            }
            if (_pbDebloatProgress != null)
            {
                _pbDebloatProgress.Value = shouldCreateRestorePoint ? 5 : (100.0 / Math.Max(1, tweaksToApply.Count));
            }

            List<string> appliedTitles = new List<string>();
            bool anyNeedsReboot = false;
            for (int ti = 0; ti < tweaksToApply.Count; ti++)
            {
                DebloatTweakDefinition td = tweaksToApply[ti];
                if (td == null) continue;
                appliedTitles.Add("• " + T(td.titleKey, td.titleFallback));
                if (td.needsReboot) anyNeedsReboot = true;
            }

            System.Threading.ThreadPool.QueueUserWorkItem(state =>
            {
                if (shouldCreateRestorePoint)
                {
                    SystemRestoreHelper.CreateRestorePoint("OptiAssist Debloater (" + (string.IsNullOrEmpty(activeProfile) ? "Custom" : activeProfile) + ")", HostLog);
                }

                DebloatBackupSession session = _debloatEngine.ApplyTweaksWithSnapshot(
                    tweaksToApply,
                    HostLog,
                    T,
                    activeProfile,
                    (idx, total, tTitle) =>
                    {
                        if (Application.Current != null)
                        {
                            Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (_txtDebloatProgressItem != null)
                                    _txtDebloatProgressItem.Text = string.Format("✨ ({0}/{1}) {2}", idx, total, tTitle);
                                if (_pbDebloatProgress != null && total > 0)
                                    _pbDebloatProgress.Value = Math.Min(100.0, (idx * 100.0) / total);
                            }));
                        }
                    });
                _lastDebloatSessionId = session != null ? session.sessionId : "";

                Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (triggerBtn != null)
                    {
                        triggerBtn.IsEnabled = true;
                        triggerBtn.Content = origContent;
                    }
                    if (_debloatProgressOverlay != null) _debloatProgressOverlay.Visibility = Visibility.Collapsed;
                    if (_debloatCardsHost != null) _debloatCardsHost.Visibility = Visibility.Visible;
                    HostLog("[DEBLOATER] ✔️ Declarative execution & snapshot completed.");
                    RebuildDebloaterView();
                    if (_securityHost != null) RebuildSecurityView();
                    if (_onQuickFixApplied != null) _onQuickFixApplied();

                    string summaryHeader = T("OptiBoost_Msg_ApplySummaryTitle", "The following optimizations were applied:");
                    string rebootAdvice = anyNeedsReboot
                        ? T("OptiBoost_Msg_RebootRecommended", "Some changes require a system restart to take full effect. You can continue using your PC or restart now.\n\nWould you like to restart your computer now?")
                        : T("OptiBoost_Msg_ContinueOrReboot", "All selected optimizations have been applied. You may continue using your PC or restart to ensure all changes take effect.\n\nWould you like to restart your computer now?");
                    string fullSummary = summaryHeader + "\n\n" + string.Join("\n", appliedTitles.ToArray()) + "\n\n" + rebootAdvice;
                    MessageBoxResult res = OptiDialog.Show(fullSummary, "OptiAssist - OptiBoost", MessageBoxButton.YesNo, MessageBoxImage.Information);
                    if (res == MessageBoxResult.Yes)
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo("shutdown", "/r /t 5") { UseShellExecute = false, CreateNoWindow = true });
                        }
                        catch { }
                    }
                }));
            });
        }

        #endregion

        #region TAB 3: WINDOWS COMPATIBILITY CHECKER

        public void RebuildCompatibilityView(bool forceRefresh)
        {
            if (_compatHost == null) return;
            string ov = (_host != null && _host.Settings != null) ? _host.Settings.DebloaterProfileOverride : null;
            PlatformDiagnosticSnapshot snap = PlatformDiagnosticService.Instance.GetSnapshot(forceRefresh, ov, HostLog);
            UIElement compatView = BuildCompatibilityContent(snap);
            FluentIcons.UpgradeVisualTree(compatView);
            _compatHost.Content = compatView;
        }

        private UIElement BuildCompatibilityContent(PlatformDiagnosticSnapshot snap)
        {
            StackPanel root = new StackPanel() { Margin = new Thickness(0, 0, 0, 12) };
            PlatformInfo plat = snap != null ? snap.Platform : null;
            Win11CompatReport compat = snap != null ? snap.Win11Compat : null;

            // 1. Verdict Banner Card
            Border verdictCard = new Border()
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16),
                Margin = new Thickness(0, 0, 0, 10)
            };
            verdictCard.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");

            string verdictBrushKey = "BrushSuccess";
            string verdictIcon = "✅";
            string verdictTierExplain = "This hardware meets modern requirements (Core 3rd Gen+ / AMD Zen+, UEFI, SSD, modern GPU) and is ready for Windows 11 24H2 or Windows 11 IoT Enterprise LTSC 2024.";

            if (compat != null)
            {
                if (compat.Tier == Win11CompatTier.LayerC || !compat.HardGatesPassed)
                {
                    verdictBrushKey = "BrushDanger";
                    verdictIcon = "🛑";
                    verdictTierExplain = "Legacy hardware or missing mandatory Windows 11 24H2 requirements (SSE4.2 / CMPXCHG16B / UEFI / legacy chipset). Staying on Windows 10 IoT Enterprise LTSC 2021 (supported until Jan 2032) is strongly recommended.";
                }
                else if (compat.Tier == Win11CompatTier.LayerB)
                {
                    verdictBrushKey = "BrushWarning";
                    verdictIcon = "⚠️";
                    verdictTierExplain = "Intermediate hardware (Sandy Bridge / Bulldozer with UEFI & SSD). Functional on Windows 11 with bypass, but review the warnings below (e.g. Intel HD 2000/3000 stuttering at 1080p).";
                }
            }
            verdictCard.SetResourceReference(Border.BorderBrushProperty, verdictBrushKey);

            Grid verdictGrid = new Grid();
            verdictGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
            verdictGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });

            StackPanel verdictText = new StackPanel();
            TextBlock lblVerdict = new TextBlock()
            {
                Text = verdictIcon + "  " + (compat != null ? compat.Title : "Windows Compatibility Check"),
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                TextWrapping = TextWrapping.Wrap
            };
            lblVerdict.SetResourceReference(TextBlock.ForegroundProperty, verdictBrushKey);
            verdictText.Children.Add(lblVerdict);

            TextBlock lblVerdictDesc = new TextBlock()
            {
                Text = verdictTierExplain,
                FontSize = 11.5,
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            lblVerdictDesc.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
            verdictText.Children.Add(lblVerdictDesc);

            if (compat != null && compat.HardGateFailures.Count > 0)
            {
                TextBlock lblFail = new TextBlock()
                {
                    Text = "❌ Blockers: " + string.Join(" • ", compat.HardGateFailures.ToArray()),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 6, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                };
                lblFail.SetResourceReference(TextBlock.ForegroundProperty, "BrushDanger");
                verdictText.Children.Add(lblFail);
            }

            if (compat != null && compat.Warnings.Count > 0)
            {
                TextBlock lblWarn = new TextBlock()
                {
                    Text = "⚠️ Warnings: " + string.Join(" • ", compat.Warnings.ToArray()),
                    FontSize = 11,
                    Margin = new Thickness(0, 4, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                };
                lblWarn.SetResourceReference(TextBlock.ForegroundProperty, "BrushWarning");
                verdictText.Children.Add(lblWarn);
            }

            Grid.SetColumn(verdictText, 0);
            verdictGrid.Children.Add(verdictText);

            Button btnRefresh = new Button()
            {
                Content = "🔄 " + T("Btn_Refresh", "Refresh"),
                Height = 30,
                Padding = new Thickness(12, 0, 12, 0),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(12, 0, 0, 0)
            };
            btnRefresh.SetResourceReference(Button.StyleProperty, "BtnDefault");
            btnRefresh.Click += (s, e) => RebuildCompatibilityView(true);
            Grid.SetColumn(btnRefresh, 1);
            verdictGrid.Children.Add(btnRefresh);

            verdictCard.Child = verdictGrid;

            // Hide Windows 11 Compatibility banner when hardware is officially compatible (Layer A)
            bool showWin11CompatCard = (compat != null && (compat.Tier != Win11CompatTier.LayerA || !compat.HardGatesPassed));
            if (showWin11CompatCard)
            {
                root.Children.Add(verdictCard);
            }

            // 2. Simplified Hardware Specs Card (CPU, GPU, RAM, Storage Type, Firmware + right-aligned badges)
            Border specsCard = new Border()
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 0, 10)
            };
            specsCard.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
            specsCard.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

            StackPanel spSpecs = new StackPanel();
            Grid specsHdr = new Grid() { Margin = new Thickness(0, 0, 0, 10) };
            specsHdr.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
            specsHdr.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });

            TextBlock lblSpecsTitle = new TextBlock()
            {
                Text = "🖥️ " + T("Compat_HwSpecs_Title", "Hardware Specs"),
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            };
            lblSpecsTitle.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
            Grid.SetColumn(lblSpecsTitle, 0);
            specsHdr.Children.Add(lblSpecsTitle);

            StackPanel specsActions = new StackPanel() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            Button btnSupportLifecycle = new Button()
            {
                Content = "📅 " + T("Compat_Btn_SupportLifecycle", "Windows Support Lifecycle"),
                Height = 26,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 11,
                Margin = new Thickness(0, 0, 6, 0)
            };
            btnSupportLifecycle.SetResourceReference(Button.StyleProperty, "BtnDefault");
            btnSupportLifecycle.Click += (s, e) =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo("https://learn.microsoft.com/pt-br/lifecycle/products/?products=windows") { UseShellExecute = true });
                }
                catch { }
            };
            specsActions.Children.Add(btnSupportLifecycle);

            if (!showWin11CompatCard)
            {
                Button btnRefreshSpecs = new Button()
                {
                    Content = "🔄 " + T("Btn_Refresh", "Refresh"),
                    Height = 26,
                    Padding = new Thickness(10, 0, 10, 0),
                    FontSize = 11
                };
                btnRefreshSpecs.SetResourceReference(Button.StyleProperty, "BtnDefault");
                btnRefreshSpecs.Click += (s, e) => RebuildCompatibilityView(true);
                specsActions.Children.Add(btnRefreshSpecs);
            }
            Grid.SetColumn(specsActions, 1);
            specsHdr.Children.Add(specsActions);
            spSpecs.Children.Add(specsHdr);

            // 1) CPU
            string cpuVal = (plat != null && plat.Cpu != null && !string.IsNullOrEmpty(plat.Cpu.ProcessorNameString))
                ? plat.Cpu.ProcessorNameString
                : "Unknown";
            int cpuStatus = 1; // 0 = Not Compatible, 1 = Unknown/Not Tested, 2 = Compatible
            if (plat != null && plat.Cpu != null)
            {
                string cn = (plat.Cpu.ProcessorNameString ?? "").ToLowerInvariant();
                bool inferredModernCpu = plat.Cpu.ReleaseYear >= 2017 ||
                    (plat.Cpu.ReleaseYear == 0 && plat.Cpu.HasSse42 && plat.Cpu.HasCmpxchg16b && !plat.Cpu.IsArm64Emulated &&
                     ((plat.Oem != null && plat.Oem.BiosReleaseYear >= 2017) ||
                      cn.Contains("ryzen") || cn.Contains("core ultra") || cn.Contains("epyc") ||
                      cn.Contains("i3-1") || cn.Contains("i5-1") || cn.Contains("i7-1") || cn.Contains("i9-1") ||
                      cn.Contains("i3-8") || cn.Contains("i5-8") || cn.Contains("i7-8") ||
                      cn.Contains("i3-9") || cn.Contains("i5-9") || cn.Contains("i7-9") || cn.Contains("i9-9") ||
                      cn.Contains("n100") || cn.Contains("n200")));
                if (!plat.Cpu.HasSse42 || !plat.Cpu.HasCmpxchg16b || plat.Cpu.IsArm64Emulated) cpuStatus = 0;
                else if (inferredModernCpu) cpuStatus = 2;
                else cpuStatus = 1;
            }
            spSpecs.Children.Add(CreateHardwareSpecRow("CPU:", cpuVal, cpuStatus));

            // 2) GPU
            string gpuVal = "Unknown";
            int gpuStatus = 1;
            if (plat != null && plat.Gpus != null && plat.Gpus.Count > 0)
            {
                List<string> gNames = new List<string>();
                bool hasLegacyUnsupportedGpu = false;
                bool hasModernGpu = false;
                for (int i = 0; i < plat.Gpus.Count; i++)
                {
                    GpuDeviceInfo g = plat.Gpus[i];
                    if (g == null) continue;
                    gNames.Add(g.Name);
                    string gn = (g.Name ?? "").ToLowerInvariant();
                    string arch = (g.ArchitectureFamily ?? "").ToLowerInvariant();
                    if (gn.Contains("gma") || gn.Contains("hd graphics 2000") || gn.Contains("hd graphics 3000") ||
                        gn.Contains("nforce") || gn.Contains("sis ") || gn.Contains("via ") || arch.Contains("terascale"))
                    {
                        hasLegacyUnsupportedGpu = true;
                    }
                    else if (g.IsDiscrete || gn.Contains("uhd") || gn.Contains("iris") || gn.Contains("radeon") ||
                             gn.Contains("rtx") || gn.Contains("gtx") || gn.Contains("arc") ||
                             gn.Contains("hd graphics 4") || gn.Contains("hd graphics 5") || gn.Contains("hd graphics 6") ||
                             gn.Contains("intel(r) graphics") || gn.Contains("intel graphics"))
                    {
                        hasModernGpu = true;
                    }
                }
                gpuVal = string.Join(" / ", gNames.ToArray());
                if (hasModernGpu) gpuStatus = 2;
                else if (hasLegacyUnsupportedGpu) gpuStatus = 0;
                else gpuStatus = 1;
            }
            spSpecs.Children.Add(CreateHardwareSpecRow("GPU:", gpuVal, gpuStatus));

            // 3) RAM
            double ramGb = (plat != null && plat.Memory != null) ? plat.Memory.TotalPhysicalGb : 0;
            string ramVal = (plat != null && plat.Memory != null && ramGb > 0)
                ? string.Format("{0:F0} GB {1}", ramGb, string.IsNullOrEmpty(plat.Memory.SmbiosMemoryType) ? "" : plat.Memory.SmbiosMemoryType).Trim()
                : "Unknown";
            int ramStatus = (ramGb >= 4.0) ? 2 : (ramGb > 0 ? 0 : 1);
            spSpecs.Children.Add(CreateHardwareSpecRow("RAM:", ramVal, ramStatus));

            // 4) Storage Type
            string stVal = "Unknown";
            int stStatus = 1;
            if (plat != null && plat.Storage != null)
            {
                string mediaType = (plat.Storage.SystemDiskMediaType ?? "").Trim();
                string busType = (plat.Storage.SystemDiskBusType ?? "").Trim();
                bool isNvmeBus = string.Equals(busType, "NVMe", StringComparison.OrdinalIgnoreCase);
                if (isNvmeBus && !string.Equals(mediaType, "SSD", StringComparison.OrdinalIgnoreCase))
                {
                    mediaType = "SSD";
                }
                if (!string.IsNullOrEmpty(mediaType) && !string.IsNullOrEmpty(busType))
                {
                    stVal = string.Format("{0} ({1})", mediaType, busType);
                }
                else if (!string.IsNullOrEmpty(mediaType))
                {
                    stVal = mediaType;
                }
                else if (!string.IsNullOrEmpty(busType))
                {
                    stVal = busType;
                }

                if ((string.Equals(mediaType, "SSD", StringComparison.OrdinalIgnoreCase) || isNvmeBus) && !plat.Storage.IsSystemEmmcOrSd)
                {
                    stStatus = 2;
                }
                else if (plat.Storage.IsSystemEmmcOrSd || string.Equals(mediaType, "HDD", StringComparison.OrdinalIgnoreCase))
                {
                    stStatus = 1;
                }
            }
            spSpecs.Children.Add(CreateHardwareSpecRow(T("Compat_Label_StorageType", "Storage Type:"), stVal, stStatus));

            // 5) Firmware
            string fwVal = "Unknown";
            int fwStatus = 1;
            if (plat != null && plat.OsFirmware != null)
            {
                string fwName = (plat.OsFirmware.Firmware == SystemFirmwareType.Uefi) ? "UEFI"
                    : ((plat.OsFirmware.Firmware == SystemFirmwareType.Bios) ? "Legacy BIOS" : plat.OsFirmware.Firmware.ToString());
                fwVal = fwName + (plat.OsFirmware.IsBayTrail32BitUefi ? " (32-bit Bay Trail)" : "");
                if (plat.OsFirmware.Firmware == SystemFirmwareType.Uefi && !plat.OsFirmware.IsBayTrail32BitUefi) fwStatus = 2;
                else if (plat.OsFirmware.Firmware == SystemFirmwareType.Bios || plat.OsFirmware.IsBayTrail32BitUefi) fwStatus = 0;
            }
            spSpecs.Children.Add(CreateHardwareSpecRow("Firmware:", fwVal, fwStatus));

            specsCard.Child = spSpecs;
            root.Children.Add(specsCard);

            // 3. Hardware Quirks & Known Issues Section
            Border quirksCard = new Border()
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14)
            };
            quirksCard.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
            quirksCard.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

            StackPanel spQuirks = new StackPanel();
            TextBlock lblQuirksTitle = new TextBlock()
            {
                Text = "🔍 " + T("Compat_Quirks_Title", "Detected Hardware Quirks & Known Driver Issues"),
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 8)
            };
            lblQuirksTitle.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
            spQuirks.Children.Add(lblQuirksTitle);

            int quirkCount = 0;
            if (snap != null && snap.Recommendations != null)
            {
                for (int i = 0; i < snap.Recommendations.Count; i++)
                {
                    DiagnosticRecommendationItem item = snap.Recommendations[i];
                    if (item == null || !string.Equals(item.Category, "HardwareQuirk", StringComparison.OrdinalIgnoreCase)) continue;
                    quirkCount++;

                    Border qRow = new Border()
                    {
                        CornerRadius = new CornerRadius(6),
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(10),
                        Margin = new Thickness(0, 0, 0, 6)
                    };
                    qRow.SetResourceReference(Border.BackgroundProperty, "BrushBgSidebar");
                    qRow.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

                    Grid qg = new Grid();
                    qg.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
                    qg.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });

                    StackPanel ql = new StackPanel();
                    TextBlock qt = new TextBlock()
                    {
                        Text = "⚠️ " + item.Title,
                        FontSize = 11.5,
                        FontWeight = FontWeights.Bold
                    };
                    qt.SetResourceReference(TextBlock.ForegroundProperty, item.Severity == RecommendationSeverity.Critical ? "BrushDanger" : "BrushWarning");
                    TextBlock qd = new TextBlock()
                    {
                        Text = item.Description + (string.IsNullOrEmpty(item.Notes) ? "" : " — " + item.Notes),
                        FontSize = 10.5,
                        Margin = new Thickness(0, 2, 0, 0),
                        TextWrapping = TextWrapping.Wrap
                    };
                    qd.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
                    ql.Children.Add(qt);
                    ql.Children.Add(qd);
                    Grid.SetColumn(ql, 0);
                    qg.Children.Add(ql);

                    if (!string.IsNullOrEmpty(item.TargetRegistryPath) && !string.IsNullOrEmpty(item.TargetValueName))
                    {
                        DiagnosticRecommendationItem capturedItem = item;
                        Button btnFix = new Button()
                        {
                            Content = string.IsNullOrEmpty(item.ActionLabel) ? "Apply Fix" : item.ActionLabel,
                            Height = 28,
                            Padding = new Thickness(12, 0, 12, 0),
                            FontSize = 11,
                            Margin = new Thickness(10, 0, 0, 0),
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        btnFix.SetResourceReference(Button.StyleProperty, "BtnAccent");
                        btnFix.Click += (s, e) =>
                        {
                            bool ok = PlatformDiagnosticService.Instance.ApplyQuickRegistryFix(capturedItem, HostLog);
                            if (ok)
                            {
                                OptiDialog.Show("Fix applied successfully! Rollback snapshot saved in Config\\Debloater\\backups.", "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Information);
                                if (_onQuickFixApplied != null) _onQuickFixApplied();
                            }
                        };
                        Grid.SetColumn(btnFix, 1);
                        qg.Children.Add(btnFix);
                    }

                    qRow.Child = qg;
                    spQuirks.Children.Add(qRow);
                }
            }

            if (quirkCount == 0)
            {
                TextBlock noQuirks = new TextBlock()
                {
                    Text = "✔️ " + T("Compat_NoQuirks", "No known hardware or driver quirks (out of 13 documented scenarios) were detected on this machine."),
                    FontSize = 11
                };
                noQuirks.SetResourceReference(TextBlock.ForegroundProperty, "BrushSuccess");
                spQuirks.Children.Add(noQuirks);
            }

            quirksCard.Child = spQuirks;
            root.Children.Add(quirksCard);

            return root;
        }

        private Border CreateHardwareSpecRow(string label, string value, int status)
        {
            // status: 2 = Compatible (green), 1 = Unknown or Not Tested (amber), 0 = Not Compatible (red)
            Border rowBorder = new Border()
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 8, 0, 8)
            };
            rowBorder.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(110) });
            g.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });

            TextBlock tbLabel = new TextBlock()
            {
                Text = label,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            tbLabel.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
            Grid.SetColumn(tbLabel, 0);
            g.Children.Add(tbLabel);

            TextBlock tbVal = new TextBlock()
            {
                Text = value ?? "Unknown",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 12, 0)
            };
            tbVal.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
            Grid.SetColumn(tbVal, 1);
            g.Children.Add(tbVal);

            Color fg;
            string badgeText;
            if (status == 2)
            {
                fg = Color.FromRgb(16, 185, 129);
                badgeText = T("Compat_Badge_Compatible", "Compatible");
            }
            else if (status == 0)
            {
                fg = Color.FromRgb(239, 68, 68);
                badgeText = T("Compat_Badge_NotCompatible", "Not Compatible");
            }
            else
            {
                fg = Color.FromRgb(245, 158, 11);
                badgeText = T("Compat_Badge_Unknown", "Unknown or Not Tested");
            }

            Border badge = new Border()
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 2, 8, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.FromArgb(30, fg.R, fg.G, fg.B))
            };
            badge.Child = new TextBlock()
            {
                Text = badgeText,
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(fg)
            };
            Grid.SetColumn(badge, 2);
            g.Children.Add(badge);

            rowBorder.Child = g;
            return rowBorder;
        }

        #endregion

        #region TAB 4: WINDOWS SECURITY DASHBOARD

        public void RebuildSecurityView()
        {
            if (_securityHost == null) return;
            HardwareSummary hw = (_host != null) ? _host.Hardware : null;
            WindowsSecuritySnapshot snap = WindowsSecurityInspector.Inspect(hw);
            UIElement view = BuildSecurityDashboardContent(snap);
            FluentIcons.UpgradeVisualTree(view);
            _securityHost.Content = view;
        }

        private UIElement BuildSecurityDashboardContent(WindowsSecuritySnapshot snap)
        {
            StackPanel root = new StackPanel() { Margin = new Thickness(0, 0, 0, 12) };
            if (snap == null) return root;

            int countProtected = 0;
            int countWarning = 0;
            int countDisabled = 0;
            for (int i = 0; i < snap.Features.Count; i++)
            {
                SecurityFeatureItem f = snap.Features[i];
                if (f == null) continue;
                if (f.Level == SecurityFeatureLevel.Protected) countProtected++;
                else if (f.Level == SecurityFeatureLevel.Warning) countWarning++;
                else if (f.Level == SecurityFeatureLevel.Disabled) countDisabled++;
            }

            // 1. Hero Summary Card (Dashboard style)
            Border heroCard = new Border()
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(18, 16, 18, 16),
                Margin = new Thickness(0, 0, 0, 12)
            };
            heroCard.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
            heroCard.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

            Color heroColor = Color.FromRgb(34, 197, 94);
            string heroPathData = "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20Zm0 1.5a8.5 8.5 0 1 1 0 17 8.5 8.5 0 0 1 0-17Zm4.28 5.72a.75.75 0 0 1 0 1.06l-5.25 5.25a.75.75 0 0 1-1.06 0L7.72 13.28a.75.75 0 0 1 1.06-1.06l1.72 1.72 4.72-4.72a.75.75 0 0 1 1.06 0Z";
            if (snap.OverallLevel == SecurityFeatureLevel.Disabled)
            {
                heroColor = Color.FromRgb(239, 68, 68);
                heroPathData = "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20Zm3.54 12.46a.75.75 0 0 1-1.06 1.06L12 13.06l-2.48 2.46a.75.75 0 1 1-1.06-1.06L10.94 12 8.46 9.54a.75.75 0 1 1 1.06-1.06L12 10.94l2.48-2.46a.75.75 0 1 1 1.06 1.06L13.06 12l2.48 2.46Z";
            }
            else if (snap.OverallLevel == SecurityFeatureLevel.Warning)
            {
                heroColor = Color.FromRgb(245, 158, 11);
                heroPathData = "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20Zm0 5a.9.9 0 0 1 .9.9v5.2a.9.9 0 0 1-1.8 0V7.9A.9.9 0 0 1 12 7Zm0 10.5a1.1 1.1 0 1 1 0-2.2 1.1 1.1 0 0 1 0 2.2Z";
            }

            Grid heroGrid = new Grid();
            heroGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });
            heroGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });

            Border secIconCircle = CreateHeroIconCircle(heroPathData, heroColor);
            Grid.SetColumn(secIconCircle, 0);
            heroGrid.Children.Add(secIconCircle);

            StackPanel heroRight = new StackPanel() { VerticalAlignment = VerticalAlignment.Center };

            Grid heroTopRow = new Grid();
            heroTopRow.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
            heroTopRow.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });

            StackPanel heroInfo = new StackPanel() { VerticalAlignment = VerticalAlignment.Center };
            TextBlock lblHeroTitle = new TextBlock()
            {
                Text = snap.OverallHeadline,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            lblHeroTitle.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
            heroInfo.Children.Add(lblHeroTitle);

            TextBlock lblHeroSub = new TextBlock()
            {
                Text = snap.OverallSubtitle,
                FontSize = 11.5,
                Margin = new Thickness(0, 3, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            lblHeroSub.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
            heroInfo.Children.Add(lblHeroSub);

            Grid.SetColumn(heroInfo, 0);
            heroTopRow.Children.Add(heroInfo);

            StackPanel heroActions = new StackPanel()
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0)
            };

            Button btnOpenWinSec = new Button()
            {
                Content = "🛡️ " + T("Sec_Btn_OpenWindowsSecurity", "Open Windows Security"),
                Height = 28,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 11,
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand
            };
            btnOpenWinSec.SetResourceReference(Button.StyleProperty, "BtnAccent");
            btnOpenWinSec.Click += (s, e) => WindowsSecurityInspector.LaunchSecurityTarget("windowsdefender:", HostLog);
            heroActions.Children.Add(btnOpenWinSec);

            Button btnRefreshSec = new Button()
            {
                Content = "🔄 " + T("Btn_Refresh", "Refresh"),
                Height = 28,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 11,
                Cursor = Cursors.Hand
            };
            btnRefreshSec.SetResourceReference(Button.StyleProperty, "BtnDefault");
            btnRefreshSec.Click += (s, e) =>
            {
                RebuildSecurityView();
                if (_onQuickFixApplied != null) _onQuickFixApplied();
            };
            heroActions.Children.Add(btnRefreshSec);

            Grid.SetColumn(heroActions, 1);
            heroTopRow.Children.Add(heroActions);
            heroRight.Children.Add(heroTopRow);

            Grid.SetColumn(heroRight, 1);
            heroGrid.Children.Add(heroRight);

            heroCard.Child = heroGrid;
            root.Children.Add(heroCard);

            // 2. Security Status Summary Cards (Active / Attention / Inactive — clickable filters)
            string secFilterMode = "all";
            Grid secSummaryGrid = new Grid() { Margin = new Thickness(0, 0, 0, 10) };
            secSummaryGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
            secSummaryGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(10) });
            secSummaryGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
            secSummaryGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(10) });
            secSummaryGrid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });

            Border cardActive = CreateSecuritySummaryCard(
                "✔ " + T("Sec_Card_Active", "Active"),
                countProtected.ToString(),
                "BrushSuccess");
            Grid.SetColumn(cardActive, 0);
            secSummaryGrid.Children.Add(cardActive);

            Border cardAttention = CreateSecuritySummaryCard(
                "⚠ " + T("Sec_Card_Attention", "Attention"),
                countWarning.ToString(),
                "BrushWarning");
            Grid.SetColumn(cardAttention, 2);
            secSummaryGrid.Children.Add(cardAttention);

            Border cardInactive = CreateSecuritySummaryCard(
                "✕ " + T("Sec_Card_Inactive", "Inactive"),
                countDisabled.ToString(),
                "BrushDanger");
            Grid.SetColumn(cardInactive, 4);
            secSummaryGrid.Children.Add(cardInactive);

            root.Children.Add(secSummaryGrid);

            // 3. Security Controls List Card
            Border listCard = new Border()
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14)
            };
            listCard.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
            listCard.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

            StackPanel spList = new StackPanel();
            TextBlock lblSection = new TextBlock()
            {
                Text = "🔒 " + T("Sec_Section_FeaturesTitle", "Windows Security & Platform Protection Controls"),
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 10)
            };
            lblSection.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
            spList.Children.Add(lblSection);

            List<KeyValuePair<Border, SecurityFeatureLevel>> secRows = new List<KeyValuePair<Border, SecurityFeatureLevel>>();
            for (int i = 0; i < snap.Features.Count; i++)
            {
                SecurityFeatureItem item = snap.Features[i];
                if (item == null) continue;
                Border rowEl = CreateSecurityFeatureRow(item, i == snap.Features.Count - 1);
                spList.Children.Add(rowEl);
                secRows.Add(new KeyValuePair<Border, SecurityFeatureLevel>(rowEl, item.Level));
            }

            Action applySecFilter = () =>
            {
                cardActive.SetResourceReference(Border.BorderBrushProperty, secFilterMode == "active" ? "BrushSuccess" : "BrushBorderCard");
                cardAttention.SetResourceReference(Border.BorderBrushProperty, secFilterMode == "attention" ? "BrushWarning" : "BrushBorderCard");
                cardInactive.SetResourceReference(Border.BorderBrushProperty, secFilterMode == "inactive" ? "BrushDanger" : "BrushBorderCard");

                for (int r = 0; r < secRows.Count; r++)
                {
                    bool visible = (secFilterMode == "all") ||
                        (secFilterMode == "active" && secRows[r].Value == SecurityFeatureLevel.Protected) ||
                        (secFilterMode == "attention" && secRows[r].Value == SecurityFeatureLevel.Warning) ||
                        (secFilterMode == "inactive" && secRows[r].Value == SecurityFeatureLevel.Disabled);
                    secRows[r].Key.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                }
            };

            cardActive.Cursor = Cursors.Hand;
            cardActive.MouseLeftButtonUp += (s, e) => { secFilterMode = (secFilterMode == "active") ? "all" : "active"; applySecFilter(); };
            cardAttention.Cursor = Cursors.Hand;
            cardAttention.MouseLeftButtonUp += (s, e) => { secFilterMode = (secFilterMode == "attention") ? "all" : "attention"; applySecFilter(); };
            cardInactive.Cursor = Cursors.Hand;
            cardInactive.MouseLeftButtonUp += (s, e) => { secFilterMode = (secFilterMode == "inactive") ? "all" : "inactive"; applySecFilter(); };

            listCard.Child = spList;
            root.Children.Add(listCard);

            return root;
        }

        private Border CreateSecuritySummaryCard(string label, string countText, string valueColorKey)
        {
            Border tile = new Border()
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8, 12, 8)
            };
            tile.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
            tile.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

            StackPanel sp = new StackPanel();
            TextBlock lbl = new TextBlock()
            {
                Text = label,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold
            };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");

            TextBlock val = new TextBlock()
            {
                Text = countText,
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 2, 0, 0)
            };
            val.SetResourceReference(TextBlock.ForegroundProperty, valueColorKey);

            sp.Children.Add(lbl);
            sp.Children.Add(val);
            tile.Child = sp;
            return tile;
        }

        private Border CreateHeroIconCircle(string pathData, Color accentColor)
        {
            Border circle = new Border()
            {
                Width = 64,
                Height = 64,
                CornerRadius = new CornerRadius(32),
                Background = new SolidColorBrush(Color.FromArgb(0x1A, accentColor.R, accentColor.G, accentColor.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, accentColor.R, accentColor.G, accentColor.B)),
                BorderThickness = new Thickness(1.5),
                Margin = new Thickness(0, 0, 18, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            System.Windows.Shapes.Path icon = new System.Windows.Shapes.Path()
            {
                Width = 34,
                Height = 34,
                Stretch = Stretch.Uniform,
                Fill = new SolidColorBrush(accentColor),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Data = Geometry.Parse(pathData)
            };
            circle.Child = icon;
            return circle;
        }

        private Border CreateSummaryCountPill(string text, Color fg)
        {
            Border pill = new Border()
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(Color.FromArgb(28, fg.R, fg.G, fg.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(90, fg.R, fg.G, fg.B)),
                BorderThickness = new Thickness(1)
            };
            pill.Child = new TextBlock()
            {
                Text = text,
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(fg)
            };
            return pill;
        }

        private Border CreateSecurityFeatureRow(SecurityFeatureItem item, bool isLast)
        {
            Border row = new Border()
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, isLast ? 0 : 7)
            };
            row.SetResourceReference(Border.BackgroundProperty, "BrushBgMain");
            row.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });

            StackPanel textCol = new StackPanel() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            TextBlock tbTitle = new TextBlock()
            {
                Text = item.Title ?? "",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            tbTitle.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
            textCol.Children.Add(tbTitle);

            if (!string.IsNullOrEmpty(item.Description))
            {
                TextBlock tbDesc = new TextBlock()
                {
                    Text = item.Description,
                    FontSize = 11,
                    Margin = new Thickness(0, 2, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                };
                tbDesc.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
                textCol.Children.Add(tbDesc);
            }

            Grid.SetColumn(textCol, 0);
            g.Children.Add(textCol);

            Color fg;
            if (item.Level == SecurityFeatureLevel.Protected) fg = Color.FromRgb(16, 185, 129);
            else if (item.Level == SecurityFeatureLevel.Warning) fg = Color.FromRgb(245, 158, 11);
            else if (item.Level == SecurityFeatureLevel.Disabled) fg = Color.FromRgb(239, 68, 68);
            else fg = Color.FromRgb(148, 163, 184);

            Border statusBadge = new Border()
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3, 8, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, string.IsNullOrEmpty(item.ActionTarget) ? 0 : 8, 0),
                Background = new SolidColorBrush(Color.FromArgb(28, fg.R, fg.G, fg.B))
            };
            statusBadge.Child = new TextBlock()
            {
                Text = item.StatusText ?? "",
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(fg)
            };
            Grid.SetColumn(statusBadge, 1);
            g.Children.Add(statusBadge);

            if (!string.IsNullOrEmpty(item.ActionTarget) && !string.IsNullOrEmpty(item.ActionLabel))
            {
                string capturedTarget = item.ActionTarget;
                Button btnAction = new Button()
                {
                    Content = item.ActionLabel,
                    Height = 24,
                    Padding = new Thickness(9, 0, 9, 0),
                    FontSize = 10.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Cursor = Cursors.Hand
                };
                btnAction.SetResourceReference(Button.StyleProperty, "BtnDefault");
                btnAction.Click += (s, e) => WindowsSecurityInspector.LaunchSecurityTarget(capturedTarget, HostLog);
                Grid.SetColumn(btnAction, 2);
                g.Children.Add(btnAction);
            }

            row.Child = g;
            return row;
        }

        #endregion
    }
}
