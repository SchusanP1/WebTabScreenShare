using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace WebTabScreenShare
{
    internal sealed class MainForm : Form
    {
        private readonly LocalStreamServer _server;
        private readonly NotifyIcon _trayIcon;
        private readonly System.Windows.Forms.Timer _statusTimer;
        private readonly System.Windows.Forms.Timer _copyResetTimer;

        private Label _statusBadgeLabel;
        private Panel _statusDot;
        private Label _urlLabel;
        private RoundedButton _btnOpenChrome;
        private RoundedButton _btnCopyLink;
        private ComboBox _cmbSource;
        private RoundedButton _btnRefreshSources;
        private ComboBox _cmbAntiLoop;
        private ComboBox _cmbQuality;
        private ComboBox _cmbAutoRefresh;
        private CheckBox _chkPhoneAccess;
        private Label _phoneUrlLabel;
        private RoundedButton _btnCopyPhone;
        private Label _shieldStateLabel;
        private RoundedButton _btnToggleShare;
        private RoundedButton _btnQuit;

        private bool _isQuitting;
        private float _scale = 1f;

        public MainForm()
        {
            _server = new LocalStreamServer();

            // Determine DPI scale factor
            using (Graphics g = CreateGraphics())
            {
                _scale = Math.Max(1f, g.DpiX / 96f);
            }

            Text = "WebTab Screen Share";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = UiColors.BgWindow;
            ForeColor = UiColors.TextPrimary;
            DoubleBuffered = true;
            ShowInTaskbar = true;
            Size = new Size(S(406), S(548));
            Icon = IconHelper.CreateAppIcon(32);

            BuildMinimalUi();

            // System tray icon for quick access / quit
            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = Icon;
            _trayIcon.Text = "WebTab Screen Share (Local)";
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate { RestoreFromTray(); };

            ContextMenuStrip trayMenu = new ContextMenuStrip();
            trayMenu.Items.Add("Show Window", null, delegate { RestoreFromTray(); });
            trayMenu.Items.Add("Open in Chrome", null, delegate { OpenInChrome(); });
            trayMenu.Items.Add("Copy Local Link", null, delegate { CopyLinkToClipboard(); });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Quit Immediately", null, delegate { QuitImmediately(); });
            _trayIcon.ContextMenuStrip = trayMenu;

            _statusTimer = new System.Windows.Forms.Timer();
            _statusTimer.Interval = 600;
            _statusTimer.Tick += delegate { RefreshLiveIndicators(); };

            _copyResetTimer = new System.Windows.Forms.Timer();
            _copyResetTimer.Interval = 1600;
            _copyResetTimer.Tick += delegate
            {
                _copyResetTimer.Stop();
                _btnCopyLink.Text = "Copy Link";
                if (_btnCopyPhone != null) _btnCopyPhone.Text = "Copy";
            };

            Load += OnFormLoaded;
            FormClosing += OnFormClosing;
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _scale);
        }

        private void OnFormLoaded(object sender, EventArgs e)
        {
            // Modern rounded corners & exclude THIS control window from screen captures!
            NativeMethods.ApplyModernWindowChrome(Handle);
            NativeMethods.ExcludeFromScreenCapture(Handle);

            PopulateSources(true);

            CaptureSourceItem initial = _cmbSource.SelectedItem as CaptureSourceItem;
            _server.AntiLoopMode = AntiLoopMode.SmartAuto;
            _server.TargetFps = 15;
            _server.JpegQuality = 86L;
            _server.MaxWidth = 1920;
            _server.Start(initial, true);

            _urlLabel.Text = _server.Url;
            _statusTimer.Start();
            RefreshLiveIndicators();
        }

        private void BuildMinimalUi()
        {
            int pad = S(18);
            int contentW = Width - pad * 2;

            // ---- Top Header (Draggable) ----
            Panel header = new Panel();
            header.SetBounds(0, 0, Width, S(54));
            header.BackColor = UiColors.BgWindow;
            header.MouseDown += DragWindowMouseDown;

            _statusDot = new Panel();
            _statusDot.SetBounds(pad, S(22), S(10), S(10));
            _statusDot.BackColor = Color.Transparent;
            _statusDot.Paint += delegate(object s, PaintEventArgs pe)
            {
                pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Color dotColor = _server.IsSharing ? UiColors.LiveGreen : UiColors.WarnAmber;
                using (SolidBrush br = new SolidBrush(dotColor))
                {
                    pe.Graphics.FillEllipse(br, 0, 0, _statusDot.Width - 1, _statusDot.Height - 1);
                }
            };
            header.Controls.Add(_statusDot);

            Label titleLbl = new Label();
            titleLbl.Text = "WebTab Screen Share";
            titleLbl.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            titleLbl.ForeColor = UiColors.TextPrimary;
            titleLbl.AutoSize = true;
            titleLbl.Location = new Point(pad + S(18), S(16));
            titleLbl.MouseDown += DragWindowMouseDown;
            header.Controls.Add(titleLbl);

            _statusBadgeLabel = new Label();
            _statusBadgeLabel.Text = "LIVE · LOCAL";
            _statusBadgeLabel.Font = new Font("Segoe UI", 7.5f, FontStyle.Bold);
            _statusBadgeLabel.ForeColor = UiColors.LiveGreen;
            _statusBadgeLabel.AutoSize = true;
            _statusBadgeLabel.Location = new Point(pad + S(194), S(20));
            _statusBadgeLabel.MouseDown += DragWindowMouseDown;
            header.Controls.Add(_statusBadgeLabel);

            RoundedButton btnMin = new RoundedButton();
            btnMin.Text = "—";
            btnMin.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            btnMin.SetBounds(Width - pad - S(62), S(14), S(28), S(26));
            btnMin.NormalColor = Color.Transparent;
            btnMin.HoverColor = UiColors.NeutralBtn;
            btnMin.CornerRadius = 6;
            btnMin.Click += delegate { WindowState = FormWindowState.Minimized; };
            header.Controls.Add(btnMin);

            RoundedButton btnClose = new RoundedButton();
            btnClose.Text = "×";
            btnClose.Font = new Font("Segoe UI", 12f, FontStyle.Regular);
            btnClose.SetBounds(Width - pad - S(28), S(14), S(28), S(26));
            btnClose.NormalColor = Color.Transparent;
            btnClose.HoverColor = UiColors.DangerRed;
            btnClose.CornerRadius = 6;
            btnClose.Click += delegate { QuitImmediately(); };
            header.Controls.Add(btnClose);

            Controls.Add(header);

            // ---- Card 1: Local Chrome Tab Link ----
            RoundedCardPanel linkCard = new RoundedCardPanel();
            linkCard.SetBounds(pad, S(58), contentW, S(112));

            Label linkHeader = new Label();
            linkHeader.Text = "OPEN THIS LOCAL LINK IN CHROME";
            linkHeader.Font = new Font("Segoe UI", 7.8f, FontStyle.Bold);
            linkHeader.ForeColor = UiColors.TextMuted;
            linkHeader.AutoSize = true;
            linkHeader.Location = new Point(S(14), S(12));
            linkCard.Controls.Add(linkHeader);

            _urlLabel = new Label();
            _urlLabel.Text = "http://localhost:47832";
            _urlLabel.Font = new Font("Consolas", 11f, FontStyle.Bold);
            _urlLabel.ForeColor = Color.FromArgb(147, 197, 253);
            _urlLabel.AutoSize = true;
            _urlLabel.Cursor = Cursors.Hand;
            _urlLabel.Location = new Point(S(14), S(32));
            _urlLabel.Click += delegate { OpenInChrome(); };
            linkCard.Controls.Add(_urlLabel);

            int halfBtnW = (contentW - S(28) - S(10)) / 2;

            _btnOpenChrome = new RoundedButton();
            _btnOpenChrome.Text = "Open in Chrome";
            _btnOpenChrome.NormalColor = UiColors.AccentBlue;
            _btnOpenChrome.HoverColor = UiColors.AccentBlueHover;
            _btnOpenChrome.SetBounds(S(14), S(62), halfBtnW, S(36));
            _btnOpenChrome.Click += delegate { OpenInChrome(); };
            linkCard.Controls.Add(_btnOpenChrome);

            _btnCopyLink = new RoundedButton();
            _btnCopyLink.Text = "Copy Link";
            _btnCopyLink.NormalColor = UiColors.NeutralBtn;
            _btnCopyLink.HoverColor = UiColors.NeutralBtnHover;
            _btnCopyLink.SetBounds(S(14) + halfBtnW + S(10), S(62), halfBtnW, S(36));
            _btnCopyLink.Click += delegate { CopyLinkToClipboard(); };
            linkCard.Controls.Add(_btnCopyLink);

            Controls.Add(linkCard);

            // ---- Card 2: Screen & Anti-Loop Controls ----
            RoundedCardPanel srcCard = new RoundedCardPanel();
            srcCard.SetBounds(pad, S(182), contentW, S(286));

            Label srcLabel = new Label();
            srcLabel.Text = "SCREEN OR APP WINDOW TO SHARE";
            srcLabel.Font = new Font("Segoe UI", 7.8f, FontStyle.Bold);
            srcLabel.ForeColor = UiColors.TextMuted;
            srcLabel.AutoSize = true;
            srcLabel.Location = new Point(S(14), S(12));
            srcCard.Controls.Add(srcLabel);

            _cmbSource = new ComboBox();
            _cmbSource.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbSource.FlatStyle = FlatStyle.Flat;
            _cmbSource.BackColor = UiColors.BgInput;
            _cmbSource.ForeColor = UiColors.TextPrimary;
            _cmbSource.Font = new Font("Segoe UI", 9.5f);
            _cmbSource.SetBounds(S(14), S(34), contentW - S(28) - S(40), S(28));
            _cmbSource.SelectedIndexChanged += delegate
            {
                CaptureSourceItem sel = _cmbSource.SelectedItem as CaptureSourceItem;
                if (sel != null)
                {
                    _server.CurrentSource = sel;
                }
            };
            srcCard.Controls.Add(_cmbSource);

            _btnRefreshSources = new RoundedButton();
            _btnRefreshSources.Text = "↻";
            _btnRefreshSources.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            _btnRefreshSources.SetBounds(contentW - S(14) - S(32), S(33), S(32), S(28));
            _btnRefreshSources.CornerRadius = 7;
            _btnRefreshSources.Click += delegate { PopulateSources(false); };
            srcCard.Controls.Add(_btnRefreshSources);

            int colW = (contentW - S(28) - S(10)) / 2;

            Label loopLbl = new Label();
            loopLbl.Text = "ANTI-LOOP SHIELD";
            loopLbl.Font = new Font("Segoe UI", 7.8f, FontStyle.Bold);
            loopLbl.ForeColor = UiColors.TextMuted;
            loopLbl.AutoSize = true;
            loopLbl.Location = new Point(S(14), S(76));
            srcCard.Controls.Add(loopLbl);

            _cmbAntiLoop = new ComboBox();
            _cmbAntiLoop.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbAntiLoop.FlatStyle = FlatStyle.Flat;
            _cmbAntiLoop.BackColor = UiColors.BgInput;
            _cmbAntiLoop.ForeColor = UiColors.TextPrimary;
            _cmbAntiLoop.Font = new Font("Segoe UI", 9f);
            _cmbAntiLoop.Items.AddRange(new object[]
            {
                "Smart Auto (Recommended)",
                "Hold Last Clean Frame",
                "Smart Mask Only",
                "Off"
            });
            _cmbAntiLoop.SelectedIndex = 0;
            _cmbAntiLoop.SetBounds(S(14), S(98), colW, S(28));
            _cmbAntiLoop.SelectedIndexChanged += delegate
            {
                if (_cmbAntiLoop.SelectedIndex == 0) _server.AntiLoopMode = AntiLoopMode.SmartAuto;
                else if (_cmbAntiLoop.SelectedIndex == 1) _server.AntiLoopMode = AntiLoopMode.HoldLastFrame;
                else if (_cmbAntiLoop.SelectedIndex == 2) _server.AntiLoopMode = AntiLoopMode.SmartMask;
                else _server.AntiLoopMode = AntiLoopMode.Off;
            };
            srcCard.Controls.Add(_cmbAntiLoop);

            Label qualLbl = new Label();
            qualLbl.Text = "STREAM QUALITY";
            qualLbl.Font = new Font("Segoe UI", 7.8f, FontStyle.Bold);
            qualLbl.ForeColor = UiColors.TextMuted;
            qualLbl.AutoSize = true;
            qualLbl.Location = new Point(S(14) + colW + S(10), S(76));
            srcCard.Controls.Add(qualLbl);

            _cmbQuality = new ComboBox();
            _cmbQuality.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbQuality.FlatStyle = FlatStyle.Flat;
            _cmbQuality.BackColor = UiColors.BgInput;
            _cmbQuality.ForeColor = UiColors.TextPrimary;
            _cmbQuality.Font = new Font("Segoe UI", 9f);
            _cmbQuality.Items.AddRange(new object[]
            {
                "Sharp IDE (15 FPS)",
                "Smooth (24 FPS)",
                "Light (10 FPS)"
            });
            _cmbQuality.SelectedIndex = 0;
            _cmbQuality.SetBounds(S(14) + colW + S(10), S(98), colW, S(28));
            _cmbQuality.SelectedIndexChanged += delegate
            {
                if (_cmbQuality.SelectedIndex == 0)
                {
                    _server.TargetFps = 15;
                    _server.JpegQuality = 86L;
                    _server.MaxWidth = 1920;
                }
                else if (_cmbQuality.SelectedIndex == 1)
                {
                    _server.TargetFps = 24;
                    _server.JpegQuality = 78L;
                    _server.MaxWidth = 1600;
                }
                else
                {
                    _server.TargetFps = 10;
                    _server.JpegQuality = 75L;
                    _server.MaxWidth = 1440;
                }
            };
            srcCard.Controls.Add(_cmbQuality);

            Label refreshLbl = new Label();
            refreshLbl.Text = "AUTO-REFRESH CHROME TAB (FOR GEMINI LIVE)";
            refreshLbl.Font = new Font("Segoe UI", 7.8f, FontStyle.Bold);
            refreshLbl.ForeColor = UiColors.TextMuted;
            refreshLbl.AutoSize = true;
            refreshLbl.Location = new Point(S(14), S(136));
            srcCard.Controls.Add(refreshLbl);

            _cmbAutoRefresh = new ComboBox();
            _cmbAutoRefresh.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbAutoRefresh.FlatStyle = FlatStyle.Flat;
            _cmbAutoRefresh.BackColor = UiColors.BgInput;
            _cmbAutoRefresh.ForeColor = UiColors.TextPrimary;
            _cmbAutoRefresh.Font = new Font("Segoe UI", 9f);
            _cmbAutoRefresh.Items.AddRange(new object[]
            {
                "Every 3 sec (Recommended)",
                "Every 2 sec (Fast)",
                "Every 1 sec (Ultra Fast)",
                "Every 5 sec (Calm)",
                "Off (Live WebSocket Only)"
            });
            _cmbAutoRefresh.SelectedIndex = 0;
            _cmbAutoRefresh.SetBounds(S(14), S(156), contentW - S(28), S(28));
            _cmbAutoRefresh.SelectedIndexChanged += delegate
            {
                if (_cmbAutoRefresh.SelectedIndex == 0) _server.AutoRefreshSeconds = 3;
                else if (_cmbAutoRefresh.SelectedIndex == 1) _server.AutoRefreshSeconds = 2;
                else if (_cmbAutoRefresh.SelectedIndex == 2) _server.AutoRefreshSeconds = 1;
                else if (_cmbAutoRefresh.SelectedIndex == 3) _server.AutoRefreshSeconds = 5;
                else _server.AutoRefreshSeconds = 0;
            };
            srcCard.Controls.Add(_cmbAutoRefresh);

            _chkPhoneAccess = new CheckBox();
            _chkPhoneAccess.Text = "Allow Phone / Hotspot Access (Wi-Fi / LAN)";
            _chkPhoneAccess.Checked = false;
            _chkPhoneAccess.ForeColor = UiColors.TextPrimary;
            _chkPhoneAccess.BackColor = UiColors.BgCard;
            _chkPhoneAccess.Font = new Font("Segoe UI", 8.8f);
            _chkPhoneAccess.AutoSize = true;
            _chkPhoneAccess.Location = new Point(S(14), S(194));
            _chkPhoneAccess.CheckedChanged += OnPhoneAccessChanged;
            srcCard.Controls.Add(_chkPhoneAccess);

            _phoneUrlLabel = new Label();
            _phoneUrlLabel.Text = "Off · Local PC only (127.0.0.1)";
            _phoneUrlLabel.Font = new Font("Consolas", 8.6f);
            _phoneUrlLabel.ForeColor = UiColors.TextMuted;
            _phoneUrlLabel.AutoSize = false;
            _phoneUrlLabel.SetBounds(S(14), S(220), contentW - S(28) - S(64), S(24));
            srcCard.Controls.Add(_phoneUrlLabel);

            _btnCopyPhone = new RoundedButton();
            _btnCopyPhone.Text = "Copy";
            _btnCopyPhone.Font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Regular);
            _btnCopyPhone.NormalColor = UiColors.NeutralBtn;
            _btnCopyPhone.HoverColor = UiColors.NeutralBtnHover;
            _btnCopyPhone.CornerRadius = 6;
            _btnCopyPhone.Visible = false;
            _btnCopyPhone.SetBounds(contentW - S(14) - S(58), S(216), S(58), S(24));
            _btnCopyPhone.Click += delegate { CopyPhoneLinkToClipboard(); };
            srcCard.Controls.Add(_btnCopyPhone);

            _shieldStateLabel = new Label();
            _shieldStateLabel.Text = "Shield ready · Local only (localhost) · 0 tabs connected";
            _shieldStateLabel.Font = new Font("Segoe UI", 8.2f);
            _shieldStateLabel.ForeColor = UiColors.TextSecondary;
            _shieldStateLabel.AutoSize = false;
            _shieldStateLabel.SetBounds(S(14), S(250), contentW - S(28), S(24));
            srcCard.Controls.Add(_shieldStateLabel);

            Controls.Add(srcCard);

            // ---- Bottom Controls: Pause/Resume | Quit ----
            int bottomY = S(484);
            int btnH = S(40);
            int gap = S(10);
            int quitW = S(124);
            int pauseW = contentW - quitW - gap;

            _btnToggleShare = new RoundedButton();
            _btnToggleShare.Text = "Pause Sharing";
            _btnToggleShare.NormalColor = UiColors.NeutralBtn;
            _btnToggleShare.HoverColor = UiColors.NeutralBtnHover;
            _btnToggleShare.SetBounds(pad, bottomY, pauseW, btnH);
            _btnToggleShare.Click += delegate
            {
                _server.IsSharing = !_server.IsSharing;
                RefreshLiveIndicators();
            };
            Controls.Add(_btnToggleShare);

            _btnQuit = new RoundedButton();
            _btnQuit.Text = "Quit";
            _btnQuit.NormalColor = UiColors.DangerRed;
            _btnQuit.HoverColor = UiColors.DangerRedHover;
            _btnQuit.SetBounds(pad + pauseW + gap, bottomY, quitW, btnH);
            _btnQuit.Click += delegate { QuitImmediately(); };
            Controls.Add(_btnQuit);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            // Crisp 1px outer frame border
            using (Pen borderPen = new Pen(UiColors.BorderSubtle, 1f))
            {
                e.Graphics.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
            }
        }

        private void DragWindowMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, NativeMethods.WM_NCLBUTTONDOWN, NativeMethods.HT_CAPTION, 0);
            }
        }

        private void PopulateSources(bool selectPrimary)
        {
            CaptureSourceItem previous = _cmbSource.SelectedItem as CaptureSourceItem;
            List<CaptureSourceItem> sources = ScreenCapturer.EnumerateSources();

            _cmbSource.BeginUpdate();
            _cmbSource.Items.Clear();
            for (int i = 0; i < sources.Count; i++)
            {
                _cmbSource.Items.Add(sources[i]);
            }

            int chosenIndex = 0;
            if (!selectPrimary && previous != null)
            {
                for (int i = 0; i < sources.Count; i++)
                {
                    if (sources[i].Kind == previous.Kind &&
                        sources[i].MonitorIndex == previous.MonitorIndex &&
                        sources[i].WindowHandle == previous.WindowHandle)
                    {
                        chosenIndex = i;
                        break;
                    }
                }
            }
            else
            {
                // EnumerateSources places the Primary display first at index 0
                chosenIndex = 0;
            }

            if (_cmbSource.Items.Count > 0)
            {
                _cmbSource.SelectedIndex = chosenIndex;
                _server.CurrentSource = _cmbSource.SelectedItem as CaptureSourceItem;
            }
            _cmbSource.EndUpdate();
        }

        private void RefreshLiveIndicators()
        {
            if (_isQuitting || IsDisposed) return;

            bool sharing = _server.IsSharing;
            _statusDot.Invalidate();
            _statusBadgeLabel.Text = sharing
                ? (_server.AllowLanAccess ? "LIVE · WI-FI / LOCAL" : "LIVE · LOCAL")
                : "PAUSED";
            _statusBadgeLabel.ForeColor = sharing ? UiColors.LiveGreen : UiColors.WarnAmber;
            _btnToggleShare.Text = sharing ? "Pause Sharing" : "Resume Sharing";

            int viewers = _server.ConnectedViewers;
            string viewerWord = viewers == 1 ? "1 viewer connected" : string.Format("{0} viewers connected", viewers);

            if (!sharing)
            {
                _shieldStateLabel.Text = "Sharing paused · Click Resume to continue";
                _shieldStateLabel.ForeColor = UiColors.WarnAmber;
            }
            else if (_server.IsShieldActive)
            {
                _shieldStateLabel.Text = "Anti-Loop Shield active (loop prevented) · " + viewerWord;
                _shieldStateLabel.ForeColor = Color.FromArgb(96, 165, 250);
            }
            else if (_server.AntiLoopMode == AntiLoopMode.Off)
            {
                _shieldStateLabel.Text = "Anti-Loop Shield off · " + viewerWord;
                _shieldStateLabel.ForeColor = UiColors.TextSecondary;
            }
            else
            {
                _shieldStateLabel.Text = "Shield ready · Local only · " + viewerWord;
                _shieldStateLabel.ForeColor = UiColors.TextSecondary;
            }
        }

        private void OpenInChrome()
        {
            string url = _server.Url;
            try
            {
                string chromePath = FindChromeExecutable();
                if (!string.IsNullOrEmpty(chromePath))
                {
                    // Open in its own dedicated Chrome window without overriding Z-order so Gemini's Live pop-up works normally
                    string args = "--new-window --disable-backgrounding-occluded-windows --disable-features=CalculateNativeWinOcclusion \"" + url + "\"";
                    ProcessStartInfo psi = new ProcessStartInfo(chromePath, args);
                    psi.UseShellExecute = false;
                    Process.Start(psi);
                    return;
                }

                ProcessStartInfo fallback = new ProcessStartInfo(url);
                fallback.UseShellExecute = true;
                Process.Start(fallback);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not open Chrome automatically.\nCopy this link manually: " + url + "\n\n" + ex.Message,
                    "WebTab Screen Share", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private static string FindChromeExecutable()
        {
            string[] candidates = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                if (!string.IsNullOrEmpty(candidates[i]) && File.Exists(candidates[i]))
                    return candidates[i];
            }
            return null;
        }

        private void CopyLinkToClipboard()
        {
            try
            {
                Clipboard.SetText(_server.Url);
                _btnCopyLink.Text = "✓ Copied!";
                _copyResetTimer.Stop();
                _copyResetTimer.Start();
            }
            catch { }
        }

        private void OnPhoneAccessChanged(object sender, EventArgs e)
        {
            bool enable = _chkPhoneAccess.Checked;
            try
            {
                _server.SetAllowLanAccess(enable);
                _urlLabel.Text = _server.Url;

                if (enable)
                {
                    string lanUrl = _server.LanUrl;
                    if (!string.IsNullOrEmpty(lanUrl))
                    {
                        _phoneUrlLabel.Text = "Phone: " + lanUrl;
                        _phoneUrlLabel.ForeColor = Color.FromArgb(134, 239, 172);
                        _btnCopyPhone.Visible = true;
                    }
                    else
                    {
                        _phoneUrlLabel.Text = "Connect Wi-Fi or turn on Hotspot, then toggle again";
                        _phoneUrlLabel.ForeColor = UiColors.WarnAmber;
                        _btnCopyPhone.Visible = false;
                    }
                }
                else
                {
                    _phoneUrlLabel.Text = "Off · Local PC only (127.0.0.1)";
                    _phoneUrlLabel.ForeColor = UiColors.TextMuted;
                    _btnCopyPhone.Visible = false;
                }
                RefreshLiveIndicators();
            }
            catch (Exception ex)
            {
                _chkPhoneAccess.Checked = false;
                _phoneUrlLabel.Text = "Could not enable LAN: " + ex.Message;
                _phoneUrlLabel.ForeColor = UiColors.DangerRedHover;
                _btnCopyPhone.Visible = false;
            }
        }

        private void CopyPhoneLinkToClipboard()
        {
            try
            {
                string lanUrl = _server.LanUrl;
                if (!string.IsNullOrEmpty(lanUrl))
                {
                    Clipboard.SetText(lanUrl);
                    _btnCopyPhone.Text = "✓";
                    _copyResetTimer.Stop();
                    _copyResetTimer.Start();
                }
            }
            catch { }
        }

        private void RestoreFromTray()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            QuitImmediately();
        }

        private void QuitImmediately()
        {
            if (_isQuitting) return;
            _isQuitting = true;

            try { _statusTimer.Stop(); } catch { }
            try { _copyResetTimer.Stop(); } catch { }
            try { _server.Stop(); } catch { }
            try
            {
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                }
            }
            catch { }

            Environment.Exit(0);
        }
    }
}
