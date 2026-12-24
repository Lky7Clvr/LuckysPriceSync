using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Media;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LuckysPriceSync
{
    public sealed class MainForm : Form
    {
        private static readonly Color BgWindow = Color.FromArgb(14, 16, 20);
        private static readonly Color BgCard = Color.FromArgb(20, 23, 29);
        private static readonly Color BgInput = Color.FromArgb(10, 12, 16);
        private static readonly Color BorderSubtle = Color.FromArgb(42, 47, 56);
        private static readonly Color TextPrimary = Color.FromArgb(236, 238, 242);
        private static readonly Color TextMuted = Color.FromArgb(154, 161, 173);
        private static readonly Color AccentGold = Color.FromArgb(201, 154, 69);
        private static readonly Color AccentGoldHover = Color.FromArgb(218, 173, 88);
        private static readonly Color OkGreen = Color.FromArgb(116, 198, 157);
        private static readonly Color WarnAmber = Color.FromArgb(235, 176, 86);

        private const string StartupRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupValueName = "LuckysPriceSync";

        private readonly AppConfig _config;
        private readonly BlizzardApiClient _blizzardClient = new BlizzardApiClient();
        private readonly PublicFeedClient _publicClient = new PublicFeedClient();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly System.Windows.Forms.Timer _syncTimer = new System.Windows.Forms.Timer();
        private readonly Dictionary<string, CheckBox> _houseBoxes = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);

        private NotifyIcon _trayIcon;
        private ToolStripMenuItem _trayMuteItem;
        private Icon _appIcon;

        private RadioButton _rbPublic;
        private RadioButton _rbDirect;
        private Panel _publicPanel;
        private Panel _directPanel;
        private TextBox _txtFeedUrl;
        private TextBox _txtClientId;
        private TextBox _txtClientSecret;
        private Button _btnToggleSecret;

        private ComboBox _cmbRegion;
        private TextBox _txtAddonFolder;
        private Button _btnSync;
        private Button _btnAlerts;
        private Button _btnStartup;
        private Label _lblStatus;
        private TextBox _txtLog;

        private bool _isSyncing;
        private bool _allowClose;
        private readonly bool _startMinimized;

        public MainForm(bool startMinimized)
        {
            _startMinimized = startMinimized;
            _config = AppStorage.LoadConfig();
            _appIcon = BuildGoldMonogramIcon();

            Text = "Lucky's Price Sync";
            Icon = _appIcon;
            BackColor = BgWindow;
            ForeColor = TextPrimary;
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(640, 650);

            BuildLayout();
            BuildTrayIcon();
            ApplyConfigToUi();
            UpdateStartupButtonLabel();

            _syncTimer.Interval = Math.Max(5, _config.SyncIntervalMinutes) * 60 * 1000;
            _syncTimer.Tick += async (_, _) => await RunSyncAsync(isAuto: true);
            _syncTimer.Start();

            FormClosing += OnFormClosingHandler;
            Load += async (_, _) =>
            {
                AppendLog("Ready. Keeps WoW Forever prices fresh in the background.");
                if (_startMinimized)
                {
                    Hide();
                    ShowInTaskbar = false;
                }
                if (HasMinimumSyncSettings())
                {
                    await RunSyncAsync(isAuto: true);
                }
            };
        }

        protected override void SetVisibleCore(bool value)
        {
            if (_startMinimized && !IsHandleCreated)
            {
                CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        private void BuildLayout()
        {
            int pad = 18;
            int contentW = ClientSize.Width - (pad * 2);
            int y = 16;

            // Header
            var lblTitle = new Label
            {
                Text = "Lucky's Price Sync",
                Font = new Font("Segoe UI Semibold", 15f, FontStyle.Bold),
                ForeColor = AccentGold,
                AutoSize = true,
                Location = new Point(pad, y)
            };
            Controls.Add(lblTitle);

            var lblSub = new Label
            {
                Text = "WoW Forever Auction House Companion · Tray App",
                Font = new Font("Segoe UI", 9f),
                ForeColor = TextMuted,
                AutoSize = true,
                Location = new Point(pad, y + 30)
            };
            Controls.Add(lblSub);

            var btnApiGuideTop = CreateSecondaryButton("Get a Free API Key", 150, 32);
            btnApiGuideTop.Location = new Point(pad + contentW - 150, y + 8);
            btnApiGuideTop.ForeColor = AccentGold;
            btnApiGuideTop.Click += (_, _) => OpenApiGuide();
            Controls.Add(btnApiGuideTop);

            y += 62;

            // Source Card
            var sourceCard = CreateCard(pad, y, contentW, 186);
            Controls.Add(sourceCard);

            var lblSourceHeader = new Label
            {
                Text = "PRICE SOURCE",
                Font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Bold),
                ForeColor = TextMuted,
                AutoSize = true,
                Location = new Point(14, 12)
            };
            sourceCard.Controls.Add(lblSourceHeader);

            _rbPublic = new RadioButton
            {
                Text = "Public Feed (no API key needed)",
                AutoSize = true,
                ForeColor = TextPrimary,
                Location = new Point(14, 34),
                Cursor = Cursors.Hand
            };
            _rbPublic.CheckedChanged += (_, _) => ToggleSourcePanels();
            sourceCard.Controls.Add(_rbPublic);

            _rbDirect = new RadioButton
            {
                Text = "Direct Blizzard API (my own key)",
                AutoSize = true,
                ForeColor = TextPrimary,
                Location = new Point(256, 34),
                Cursor = Cursors.Hand
            };
            _rbDirect.CheckedChanged += (_, _) => ToggleSourcePanels();
            sourceCard.Controls.Add(_rbDirect);

            // Public Feed panel
            _publicPanel = new Panel
            {
                Location = new Point(14, 66),
                Size = new Size(contentW - 28, 108),
                BackColor = BgCard
            };
            sourceCard.Controls.Add(_publicPanel);

            var lblFeed = new Label
            {
                Text = "GitHub Raw Feed Folder URL (contains LivePrices-us.lua / LivePrices-eu.lua):",
                ForeColor = TextMuted,
                Font = new Font("Segoe UI", 8.5f),
                AutoSize = true,
                Location = new Point(0, 2)
            };
            _publicPanel.Controls.Add(lblFeed);

            _txtFeedUrl = CreateDarkTextBox(0, 24, _publicPanel.Width);
            _publicPanel.Controls.Add(_txtFeedUrl);

            var lblFeedHint = new Label
            {
                Text = "Public players never need a Battle.net key. Point this to the repo's prices branch,\nor switch to \"Direct Blizzard API\" above to pull straight with your own key.",
                ForeColor = TextMuted,
                Font = new Font("Segoe UI", 8.5f),
                Location = new Point(0, 58),
                Size = new Size(_publicPanel.Width, 44)
            };
            _publicPanel.Controls.Add(lblFeedHint);

            // Direct API panel
            _directPanel = new Panel
            {
                Location = new Point(14, 66),
                Size = new Size(contentW - 28, 108),
                BackColor = BgCard,
                Visible = false
            };
            sourceCard.Controls.Add(_directPanel);

            var lblCid = new Label
            {
                Text = "Battle.net Client ID",
                ForeColor = TextMuted,
                Font = new Font("Segoe UI", 8.5f),
                AutoSize = true,
                Location = new Point(0, 0)
            };
            _directPanel.Controls.Add(lblCid);

            _txtClientId = CreateDarkTextBox(0, 20, _directPanel.Width);
            _directPanel.Controls.Add(_txtClientId);

            var lblSec = new Label
            {
                Text = "Battle.net Client Secret (saved privately in AppData — never inside WoW)",
                ForeColor = TextMuted,
                Font = new Font("Segoe UI", 8.5f),
                AutoSize = true,
                Location = new Point(0, 54)
            };
            _directPanel.Controls.Add(lblSec);

            _txtClientSecret = CreateDarkTextBox(0, 74, _directPanel.Width - 78);
            _txtClientSecret.UseSystemPasswordChar = true;
            _directPanel.Controls.Add(_txtClientSecret);

            _btnToggleSecret = CreateSecondaryButton("Show", 70, 26);
            _btnToggleSecret.Location = new Point(_directPanel.Width - 70, 73);
            _btnToggleSecret.Click += (_, _) =>
            {
                _txtClientSecret.UseSystemPasswordChar = !_txtClientSecret.UseSystemPasswordChar;
                _btnToggleSecret.Text = _txtClientSecret.UseSystemPasswordChar ? "Show" : "Hide";
            };
            _directPanel.Controls.Add(_btnToggleSecret);

            y += 198;

            // Region + Server Houses Card
            var serverCard = CreateCard(pad, y, contentW, 134);
            Controls.Add(serverCard);

            var lblRegion = new Label
            {
                Text = "REGION",
                Font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Bold),
                ForeColor = TextMuted,
                AutoSize = true,
                Location = new Point(14, 14)
            };
            serverCard.Controls.Add(lblRegion);

            _cmbRegion = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = BgInput,
                ForeColor = TextPrimary,
                FlatStyle = FlatStyle.Flat,
                Location = new Point(72, 10),
                Size = new Size(76, 26)
            };
            _cmbRegion.Items.AddRange(new object[] { "US", "EU" });
            serverCard.Controls.Add(_cmbRegion);

            var lblHouses = new Label
            {
                Text = "Direct API servers (Public Feed includes all houses automatically):",
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = TextMuted,
                AutoSize = true,
                Location = new Point(164, 14)
            };
            serverCard.Controls.Add(lblHouses);

            int colWidth = (contentW - 28) / 2;
            for (int i = 0; i < PriceCatalog.AllHouses.Count; i++)
            {
                var h = PriceCatalog.AllHouses[i];
                int col = i % 2;
                int row = i / 2;
                var cb = new CheckBox
                {
                    Text = h.Label,
                    AutoSize = true,
                    ForeColor = TextPrimary,
                    Location = new Point(16 + (col * colWidth), 40 + (row * 18)),
                    Cursor = Cursors.Hand
                };
                _houseBoxes[h.Key] = cb;
                serverCard.Controls.Add(cb);
            }

            y += 146;

            // Addon Folder Card
            var folderCard = CreateCard(pad, y, contentW, 74);
            Controls.Add(folderCard);

            var lblFolder = new Label
            {
                Text = "WOW FOREVER ADDON FOLDER (LuckysTweaks_PriceTooltips)",
                Font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Bold),
                ForeColor = TextMuted,
                AutoSize = true,
                Location = new Point(14, 12)
            };
            folderCard.Controls.Add(lblFolder);

            _txtAddonFolder = CreateDarkTextBox(14, 34, contentW - 114);
            folderCard.Controls.Add(_txtAddonFolder);

            var btnBrowse = CreateSecondaryButton("Browse", 86, 26);
            btnBrowse.Location = new Point(contentW - 92, 33);
            btnBrowse.Click += (_, _) => BrowseAddonFolder();
            folderCard.Controls.Add(btnBrowse);

            y += 86;

            // Action Buttons Row
            _btnSync = new Button
            {
                Text = "Save && Sync Now",
                BackColor = AccentGold,
                ForeColor = Color.FromArgb(14, 16, 20),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
                Size = new Size(146, 36),
                Location = new Point(pad, y),
                Cursor = Cursors.Hand
            };
            _btnSync.FlatAppearance.BorderSize = 0;
            _btnSync.MouseEnter += (_, _) => _btnSync.BackColor = AccentGoldHover;
            _btnSync.MouseLeave += (_, _) => _btnSync.BackColor = AccentGold;
            _btnSync.Click += async (_, _) => await SaveAndSyncAsync();
            Controls.Add(_btnSync);

            var btnDesktop = CreateSecondaryButton("Desktop Icon", 110, 36);
            btnDesktop.Location = new Point(pad + 154, y);
            btnDesktop.Click += (_, _) => CreateDesktopShortcut();
            Controls.Add(btnDesktop);

            _btnStartup = CreateSecondaryButton("Start w/ PC", 112, 36);
            _btnStartup.Location = new Point(pad + 272, y);
            _btnStartup.Click += (_, _) => ToggleStartupRegistration();
            Controls.Add(_btnStartup);

            _btnAlerts = CreateSecondaryButton("Alerts: On", 104, 36);
            _btnAlerts.Location = new Point(pad + 392, y);
            _btnAlerts.Click += (_, _) => ToggleAlerts();
            Controls.Add(_btnAlerts);

            var btnQuit = CreateSecondaryButton("Quit", 96, 36);
            btnQuit.Location = new Point(pad + contentW - 96, y);
            btnQuit.Click += (_, _) => QuitApp();
            Controls.Add(btnQuit);

            y += 46;

            _lblStatus = new Label
            {
                Text = "Idle · Closes to system tray when you click X",
                ForeColor = TextMuted,
                Font = new Font("Segoe UI", 8.8f),
                AutoSize = false,
                Size = new Size(contentW, 20),
                Location = new Point(pad, y)
            };
            Controls.Add(_lblStatus);

            y += 22;

            // Activity Log
            _txtLog = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = BgInput,
                ForeColor = Color.FromArgb(202, 208, 218),
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Consolas", 8.8f),
                Location = new Point(pad, y),
                Size = new Size(contentW, ClientSize.Height - y - 16)
            };
            Controls.Add(_txtLog);
        }

        private void BuildTrayIcon()
        {
            var menu = new ContextMenuStrip
            {
                BackColor = BgCard,
                ForeColor = TextPrimary
            };

            var openItem = new ToolStripMenuItem("Open Window", null, (_, _) => RestoreWindow());
            var syncItem = new ToolStripMenuItem("Sync Now", null, async (_, _) => await RunSyncAsync(isAuto: false));
            _trayMuteItem = new ToolStripMenuItem(_config.AlertsEnabled ? "Mute Alerts" : "Unmute Alerts", null, (_, _) => ToggleAlerts());
            var folderItem = new ToolStripMenuItem("Open Addon Folder", null, (_, _) => OpenAddonFolder());
            var apiItem = new ToolStripMenuItem("How to Get a Free API Key", null, (_, _) => OpenApiGuide());
            var exitItem = new ToolStripMenuItem("Exit", null, (_, _) => QuitApp());

            foreach (var item in new[] { openItem, syncItem, _trayMuteItem, folderItem, apiItem, exitItem })
            {
                item.ForeColor = TextPrimary;
            }

            menu.Items.Add(openItem);
            menu.Items.Add(syncItem);
            menu.Items.Add(_trayMuteItem);
            menu.Items.Add(folderItem);
            menu.Items.Add(apiItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            _trayIcon = new NotifyIcon
            {
                Icon = _appIcon,
                Text = "Lucky's Price Sync",
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += (_, _) => RestoreWindow();
        }

        private void ApplyConfigToUi()
        {
            _rbDirect.Checked = string.Equals(_config.SourceMode, "direct", StringComparison.OrdinalIgnoreCase);
            _rbPublic.Checked = !_rbDirect.Checked;

            _txtFeedUrl.Text = _config.PublicFeedBaseUrl ?? "";
            _txtClientId.Text = _config.ClientId ?? "";
            _txtClientSecret.Text = _config.ClientSecret ?? "";
            _cmbRegion.SelectedItem = string.Equals(_config.Region, "eu", StringComparison.OrdinalIgnoreCase) ? "EU" : "US";
            _txtAddonFolder.Text = _config.AddonFolder ?? "";

            foreach (var kvp in _houseBoxes)
            {
                kvp.Value.Checked = _config.SelectedHouses.Contains(kvp.Key, StringComparer.OrdinalIgnoreCase);
            }

            UpdateAlertsUi();
            ToggleSourcePanels();
        }

        private void ReadUiIntoConfig()
        {
            _config.SourceMode = _rbDirect.Checked ? "direct" : "public";
            _config.PublicFeedBaseUrl = _txtFeedUrl.Text.Trim();
            _config.ClientId = _txtClientId.Text.Trim();
            _config.ClientSecret = _txtClientSecret.Text.Trim();
            _config.Region = string.Equals(_cmbRegion.SelectedItem?.ToString(), "EU", StringComparison.OrdinalIgnoreCase) ? "eu" : "us";
            _config.AddonFolder = _txtAddonFolder.Text.Trim();
            _config.SelectedHouses = _houseBoxes
                .Where(kvp => kvp.Value.Checked)
                .Select(kvp => kvp.Key)
                .ToList();
        }

        private void ToggleSourcePanels()
        {
            _publicPanel.Visible = _rbPublic.Checked;
            _directPanel.Visible = _rbDirect.Checked;
        }

        private bool HasMinimumSyncSettings()
        {
            if (string.IsNullOrWhiteSpace(_config.AddonFolder) || !Directory.Exists(_config.AddonFolder)) return false;
            if (_config.SourceMode == "direct")
            {
                return !string.IsNullOrWhiteSpace(_config.ClientId) && !string.IsNullOrWhiteSpace(_config.ClientSecret);
            }
            return !string.IsNullOrWhiteSpace(_config.PublicFeedBaseUrl) &&
                   !_config.PublicFeedBaseUrl.Contains("YOUR_USER", StringComparison.OrdinalIgnoreCase);
        }

        private async Task SaveAndSyncAsync()
        {
            ReadUiIntoConfig();
            try
            {
                AppStorage.SaveConfig(_config);
                AppendLog("Settings saved privately to AppData\\Roaming\\LuckysPriceSync\\config.json.");
            }
            catch (Exception ex)
            {
                AppendLog($"Could not save settings: {ex.Message}");
            }
            await RunSyncAsync(isAuto: false);
        }

        private async Task RunSyncAsync(bool isAuto)
        {
            if (_isSyncing) return;

            if (string.IsNullOrWhiteSpace(_config.AddonFolder))
            {
                SetStatus("Pick your LuckysTweaks_PriceTooltips addon folder first.", WarnAmber);
                return;
            }

            _isSyncing = true;
            _btnSync.Enabled = false;
            SetStatus("Syncing prices...", AccentGold);

            try
            {
                SyncResult result = _config.SourceMode == "direct"
                    ? await _blizzardClient.SyncAsync(_config, AppendLog, _cts.Token)
                    : await _publicClient.SyncAsync(_config, AppendLog, _cts.Token);

                if (result.Success)
                {
                    string stamp = DateTime.Now.ToString("h:mm tt");
                    SetStatus($"{result.Summary} (last check {stamp})", OkGreen);
                    if (result.HasNewerData && _config.AlertsEnabled && (!isAuto || AppStorage.IsWowRunning()))
                    {
                        PlayNotificationAlert(result.Summary);
                    }
                }
                else
                {
                    SetStatus(result.Summary, WarnAmber);
                }
            }
            catch (Exception ex)
            {
                SetStatus($"Sync error: {ex.Message}", WarnAmber);
                AppendLog($"Unexpected error: {ex.Message}");
            }
            finally
            {
                _isSyncing = false;
                _btnSync.Enabled = true;
            }
        }

        private void PlayNotificationAlert(string summary)
        {
            try
            {
                string wavPath = Path.Combine(_config.AddonFolder ?? "", "alert.wav");
                if (File.Exists(wavPath))
                {
                    using var player = new SoundPlayer(wavPath);
                    player.Play();
                }
                else
                {
                    SystemSounds.Asterisk.Play();
                }
            }
            catch
            {
                // Ignore sound device errors
            }

            try
            {
                _trayIcon?.ShowBalloonTip(4000, "Lucky's Price Sync", summary + " Type /reload in WoW.", ToolTipIcon.Info);
            }
            catch
            {
                // Ignore tray notification errors
            }
        }

        private void BrowseAddonFolder()
        {
            using var dlg = new FolderBrowserDialog
            {
                Description = "Select your _forever_\\Interface\\AddOns\\LuckysTweaks_PriceTooltips folder",
                ShowNewFolderButton = true
            };
            if (Directory.Exists(_txtAddonFolder.Text))
            {
                dlg.SelectedPath = _txtAddonFolder.Text;
            }
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                _txtAddonFolder.Text = dlg.SelectedPath;
            }
        }

        private void OpenAddonFolder()
        {
            if (Directory.Exists(_config.AddonFolder))
            {
                Process.Start(new ProcessStartInfo(_config.AddonFolder) { UseShellExecute = true });
            }
        }

        private void ToggleAlerts()
        {
            _config.AlertsEnabled = !_config.AlertsEnabled;
            UpdateAlertsUi();
            try { AppStorage.SaveConfig(_config); } catch { }
        }

        private void UpdateAlertsUi()
        {
            _btnAlerts.Text = _config.AlertsEnabled ? "Alerts: On" : "Alerts: Off";
            _btnAlerts.ForeColor = _config.AlertsEnabled ? OkGreen : TextMuted;
            if (_trayMuteItem != null)
            {
                _trayMuteItem.Text = _config.AlertsEnabled ? "Mute Alerts" : "Unmute Alerts";
            }
        }

        private void CreateDesktopShortcut()
        {
            try
            {
                string exePath = Environment.ProcessPath ?? Application.ExecutablePath;
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string shortcutPath = Path.Combine(desktop, "Lucky's Price Sync.lnk");

                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) throw new InvalidOperationException("Windows Shell unavailable.");
                object shell = Activator.CreateInstance(shellType);
                object link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { shortcutPath });
                Type linkType = link.GetType();
                linkType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { exePath });
                linkType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Path.GetDirectoryName(exePath) });
                linkType.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "Lucky's Price Sync" });
                linkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);

                AppendLog("Desktop icon created.");
                SetStatus("Desktop icon created.", OkGreen);
            }
            catch (Exception ex)
            {
                AppendLog($"Could not create Desktop icon: {ex.Message}");
            }
        }

        private bool IsStartupEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(StartupRunKey, false);
                return key?.GetValue(StartupValueName) != null;
            }
            catch
            {
                return false;
            }
        }

        private void ToggleStartupRegistration()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(StartupRunKey, true);
                if (key == null) return;

                if (IsStartupEnabled())
                {
                    key.DeleteValue(StartupValueName, false);
                    AppendLog("Removed from Windows startup.");
                }
                else
                {
                    string exePath = Environment.ProcessPath ?? Application.ExecutablePath;
                    key.SetValue(StartupValueName, $"\"{exePath}\" --minimized");
                    AppendLog("Added to Windows startup (starts minimized in tray).");
                }
                UpdateStartupButtonLabel();
            }
            catch (Exception ex)
            {
                AppendLog($"Startup setting error: {ex.Message}");
            }
        }

        private void UpdateStartupButtonLabel()
        {
            bool enabled = IsStartupEnabled();
            _btnStartup.Text = enabled ? "Startup: On" : "Start w/ PC";
            _btnStartup.ForeColor = enabled ? OkGreen : TextPrimary;
        }

        private void OpenApiGuide()
        {
            using var guide = new ApiGuideForm(_appIcon);
            guide.ShowDialog(this);
        }

        private void RestoreWindow()
        {
            ShowInTaskbar = true;
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }

        private void OnFormClosingHandler(object sender, FormClosingEventArgs e)
        {
            if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                ShowInTaskbar = false;
                _trayIcon?.ShowBalloonTip(2500, "Lucky's Price Sync", "Still running in the system tray. Right-click the icon to Exit.", ToolTipIcon.Info);
            }
        }

        private void QuitApp()
        {
            _allowClose = true;
            _syncTimer.Stop();
            _cts.Cancel();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
            Application.Exit();
        }

        private void SetStatus(string text, Color color)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => SetStatus(text, color)));
                return;
            }
            _lblStatus.Text = text;
            _lblStatus.ForeColor = color;
        }

        private void AppendLog(string message)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => AppendLog(message)));
                return;
            }
            string line = $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
            _txtLog.AppendText(line);
        }

        private static Panel CreateCard(int x, int y, int width, int height)
        {
            var p = new Panel
            {
                Location = new Point(x, y),
                Size = new Size(width, height),
                BackColor = BgCard
            };
            p.Paint += (_, e) =>
            {
                using var pen = new Pen(BorderSubtle);
                e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
            };
            return p;
        }

        private static TextBox CreateDarkTextBox(int x, int y, int width)
        {
            return new TextBox
            {
                Location = new Point(x, y),
                Size = new Size(width, 25),
                BackColor = BgInput,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle
            };
        }

        private static Button CreateSecondaryButton(string text, int width, int height)
        {
            var btn = new Button
            {
                Text = text,
                BackColor = BgCard,
                ForeColor = TextPrimary,
                FlatStyle = FlatStyle.Flat,
                Size = new Size(width, height),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderColor = BorderSubtle;
            return btn;
        }

        private static Icon BuildGoldMonogramIcon()
        {
            using var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using var bgBrush = new SolidBrush(Color.FromArgb(20, 23, 29));
                using var goldPen = new Pen(Color.FromArgb(201, 154, 69), 2.5f);
                using var goldBrush = new SolidBrush(Color.FromArgb(201, 154, 69));
                using var font = new Font("Segoe UI", 16f, FontStyle.Bold, GraphicsUnit.Pixel);

                g.FillEllipse(bgBrush, 2, 2, 28, 28);
                g.DrawEllipse(goldPen, 2, 2, 28, 28);

                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString("L", font, goldBrush, new RectangleF(0, 1, 32, 32), sf);
            }
            IntPtr hIcon = bmp.GetHicon();
            return Icon.FromHandle(hIcon);
        }
    }

    internal sealed class ApiGuideForm : Form
    {
        private const string PortalUrl = "https://develop.battle.net/access/clients";
        private const string SampleIntendedUse = "Personal World of Warcraft: Forever desktop helper that reads public Auction House prices for my own addon tooltips.";

        public ApiGuideForm(Icon appIcon)
        {
            Text = "How to Get a Free Battle.net API Key";
            Icon = appIcon;
            BackColor = Color.FromArgb(14, 16, 20);
            ForeColor = Color.FromArgb(236, 238, 242);
            Font = new Font("Segoe UI", 9.5f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(520, 390);

            int pad = 20;
            int w = ClientSize.Width - pad * 2;

            var title = new Label
            {
                Text = "Optional: Get Your Own Free Blizzard API Key",
                Font = new Font("Segoe UI Semibold", 13f, FontStyle.Bold),
                ForeColor = Color.FromArgb(201, 154, 69),
                AutoSize = true,
                Location = new Point(pad, 16)
            };
            Controls.Add(title);

            var intro = new Label
            {
                Text = "Most players can just use Public Feed with zero keys. If you want to fetch prices directly from Blizzard on your own PC, follow these steps:",
                ForeColor = Color.FromArgb(170, 176, 188),
                Location = new Point(pad, 48),
                Size = new Size(w, 40)
            };
            Controls.Add(intro);

            var steps = new Label
            {
                Text =
                    "1. Click \"Open Battle.net Portal\" below and sign in with your Battle.net account.\n\n" +
                    "2. Click \"+ Create Client\" and name it anything unique (e.g. LuckysPriceSync-YourName).\n\n" +
                    "3. Check the box: \"I do not have a service URL for this client.\"\n\n" +
                    "4. Paste the sample Intended Use text below and click Save.\n\n" +
                    "5. New keys can take up to 10 minutes to activate. Refresh the page, copy your\n" +
                    "    Client ID and Client Secret into this app — never share your Secret publicly.",
                ForeColor = Color.FromArgb(230, 233, 238),
                Location = new Point(pad, 96),
                Size = new Size(w, 162)
            };
            Controls.Add(steps);

            var txtSample = new TextBox
            {
                ReadOnly = true,
                Multiline = true,
                BackColor = Color.FromArgb(10, 12, 16),
                ForeColor = Color.FromArgb(202, 208, 218),
                BorderStyle = BorderStyle.FixedSingle,
                Text = SampleIntendedUse,
                Location = new Point(pad, 266),
                Size = new Size(w - 118, 48)
            };
            Controls.Add(txtSample);

            var btnCopy = new Button
            {
                Text = "Copy Text",
                BackColor = Color.FromArgb(24, 28, 35),
                ForeColor = Color.FromArgb(236, 238, 242),
                FlatStyle = FlatStyle.Flat,
                Location = new Point(pad + w - 108, 266),
                Size = new Size(108, 48),
                Cursor = Cursors.Hand
            };
            btnCopy.FlatAppearance.BorderColor = Color.FromArgb(42, 47, 56);
            btnCopy.Click += (_, _) =>
            {
                Clipboard.SetText(SampleIntendedUse);
                btnCopy.Text = "Copied!";
            };
            Controls.Add(btnCopy);

            var btnOpen = new Button
            {
                Text = "Open Battle.net Developer Portal",
                BackColor = Color.FromArgb(201, 154, 69),
                ForeColor = Color.FromArgb(14, 16, 20),
                Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
                FlatStyle = FlatStyle.Flat,
                Location = new Point(pad, 332),
                Size = new Size(256, 38),
                Cursor = Cursors.Hand
            };
            btnOpen.FlatAppearance.BorderSize = 0;
            btnOpen.Click += (_, _) =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo(PortalUrl) { UseShellExecute = true });
                }
                catch
                {
                    MessageBox.Show($"Open this URL in your browser:\n{PortalUrl}", "Battle.net Developer Portal");
                }
            };
            Controls.Add(btnOpen);

            var btnClose = new Button
            {
                Text = "Close",
                BackColor = Color.FromArgb(24, 28, 35),
                ForeColor = Color.FromArgb(236, 238, 242),
                FlatStyle = FlatStyle.Flat,
                Location = new Point(pad + w - 100, 332),
                Size = new Size(100, 38),
                DialogResult = DialogResult.OK,
                Cursor = Cursors.Hand
            };
            btnClose.FlatAppearance.BorderColor = Color.FromArgb(42, 47, 56);
            Controls.Add(btnClose);
        }
    }
}
