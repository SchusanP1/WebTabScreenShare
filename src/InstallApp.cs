using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace WebTabScreenShare
{
    internal sealed class InstallForm : Form
    {
        private CheckBox _chkStartMenu;
        private CheckBox _chkDesktop;
        private CheckBox _chkLaunch;
        private Label _lblStatus;
        private RoundedButton _btnInstall;
        private RoundedButton _btnUninstall;
        private RoundedButton _btnClose;
        private float _scale = 1f;

        public InstallForm()
        {
            using (Graphics g = CreateGraphics())
            {
                _scale = Math.Max(1f, g.DpiX / 96f);
            }

            Text = "Install WebTab Screen Share";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = UiColors.BgWindow;
            ForeColor = UiColors.TextPrimary;
            DoubleBuffered = true;
            Size = new Size(S(420), S(355));
            Icon = IconHelper.CreateAppIcon(32);

            BuildUi();
            Load += delegate
            {
                NativeMethods.ApplyModernWindowChrome(Handle);
                UpdateInstallState();
            };
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _scale);
        }

        private void BuildUi()
        {
            int pad = S(22);
            int contentW = Width - pad * 2;

            // Draggable header
            Panel header = new Panel();
            header.SetBounds(0, 0, Width, S(68));
            header.BackColor = UiColors.BgWindow;
            header.MouseDown += DragMouseDown;

            PictureBox pic = new PictureBox();
            pic.SetBounds(pad, S(18), S(36), S(36));
            pic.Image = IconHelper.RenderAppBitmap(S(36));
            pic.SizeMode = PictureBoxSizeMode.StretchImage;
            pic.MouseDown += DragMouseDown;
            header.Controls.Add(pic);

            Label title = new Label();
            title.Text = "WebTab Screen Share";
            title.Font = new Font("Segoe UI", 12.5f, FontStyle.Bold);
            title.ForeColor = UiColors.TextPrimary;
            title.AutoSize = true;
            title.Location = new Point(pad + S(46), S(16));
            title.MouseDown += DragMouseDown;
            header.Controls.Add(title);

            Label subtitle = new Label();
            subtitle.Text = "Local screen sharing to a Chrome tab · Setup";
            subtitle.Font = new Font("Segoe UI", 8.8f);
            subtitle.ForeColor = UiColors.TextSecondary;
            subtitle.AutoSize = true;
            subtitle.Location = new Point(pad + S(47), S(39));
            subtitle.MouseDown += DragMouseDown;
            header.Controls.Add(subtitle);

            RoundedButton btnX = new RoundedButton();
            btnX.Text = "×";
            btnX.Font = new Font("Segoe UI", 12f);
            btnX.SetBounds(Width - pad - S(28), S(16), S(28), S(26));
            btnX.NormalColor = Color.Transparent;
            btnX.HoverColor = UiColors.NeutralBtn;
            btnX.CornerRadius = 6;
            btnX.Click += delegate { Close(); };
            header.Controls.Add(btnX);

            Controls.Add(header);

            // Options card
            RoundedCardPanel card = new RoundedCardPanel();
            card.SetBounds(pad, S(74), contentW, S(162));

            Label destTitle = new Label();
            destTitle.Text = "INSTALL LOCATION (USER ONLY · NO ADMIN NEEDED)";
            destTitle.Font = new Font("Segoe UI", 7.6f, FontStyle.Bold);
            destTitle.ForeColor = UiColors.TextMuted;
            destTitle.AutoSize = true;
            destTitle.Location = new Point(S(14), S(12));
            card.Controls.Add(destTitle);

            Label destPath = new Label();
            destPath.Text = InstallerCore.InstallDir;
            destPath.Font = new Font("Consolas", 8.5f);
            destPath.ForeColor = UiColors.TextSecondary;
            destPath.AutoSize = false;
            destPath.SetBounds(S(14), S(30), contentW - S(28), S(20));
            card.Controls.Add(destPath);

            _chkStartMenu = new CheckBox();
            _chkStartMenu.Text = "Create Start Menu shortcut";
            _chkStartMenu.Checked = true;
            _chkStartMenu.ForeColor = UiColors.TextPrimary;
            _chkStartMenu.BackColor = UiColors.BgCard;
            _chkStartMenu.Font = new Font("Segoe UI", 9.5f);
            _chkStartMenu.AutoSize = true;
            _chkStartMenu.Location = new Point(S(14), S(62));
            card.Controls.Add(_chkStartMenu);

            _chkDesktop = new CheckBox();
            _chkDesktop.Text = "Create Desktop shortcut";
            _chkDesktop.Checked = true;
            _chkDesktop.ForeColor = UiColors.TextPrimary;
            _chkDesktop.BackColor = UiColors.BgCard;
            _chkDesktop.Font = new Font("Segoe UI", 9.5f);
            _chkDesktop.AutoSize = true;
            _chkDesktop.Location = new Point(S(14), S(90));
            card.Controls.Add(_chkDesktop);

            _chkLaunch = new CheckBox();
            _chkLaunch.Text = "Launch WebTab Screen Share after installing";
            _chkLaunch.Checked = true;
            _chkLaunch.ForeColor = UiColors.TextPrimary;
            _chkLaunch.BackColor = UiColors.BgCard;
            _chkLaunch.Font = new Font("Segoe UI", 9.5f);
            _chkLaunch.AutoSize = true;
            _chkLaunch.Location = new Point(S(14), S(118));
            card.Controls.Add(_chkLaunch);

            Controls.Add(card);

            _lblStatus = new Label();
            _lblStatus.Text = "Ready to install locally.";
            _lblStatus.Font = new Font("Segoe UI", 9f);
            _lblStatus.ForeColor = UiColors.TextSecondary;
            _lblStatus.AutoSize = false;
            _lblStatus.SetBounds(pad, S(248), contentW, S(36));
            Controls.Add(_lblStatus);

            // Buttons row
            int btnY = S(292);
            int btnH = S(40);
            int gap = S(8);
            int closeW = S(82);
            int uninstW = S(106);
            int instW = contentW - closeW - uninstW - gap * 2;

            _btnInstall = new RoundedButton();
            _btnInstall.Text = "Install";
            _btnInstall.NormalColor = UiColors.AccentBlue;
            _btnInstall.HoverColor = UiColors.AccentBlueHover;
            _btnInstall.SetBounds(pad, btnY, instW, btnH);
            _btnInstall.Click += OnInstallClick;
            Controls.Add(_btnInstall);

            _btnUninstall = new RoundedButton();
            _btnUninstall.Text = "Uninstall";
            _btnUninstall.NormalColor = UiColors.DangerRed;
            _btnUninstall.HoverColor = UiColors.DangerRedHover;
            _btnUninstall.SetBounds(pad + instW + gap, btnY, uninstW, btnH);
            _btnUninstall.Click += OnUninstallClick;
            Controls.Add(_btnUninstall);

            _btnClose = new RoundedButton();
            _btnClose.Text = "Close";
            _btnClose.NormalColor = UiColors.NeutralBtn;
            _btnClose.HoverColor = UiColors.NeutralBtnHover;
            _btnClose.SetBounds(pad + instW + gap + uninstW + gap, btnY, closeW, btnH);
            _btnClose.Click += delegate { Close(); };
            Controls.Add(_btnClose);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen pen = new Pen(UiColors.BorderSubtle, 1f))
            {
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            }
        }

        private void DragMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, NativeMethods.WM_NCLBUTTONDOWN, NativeMethods.HT_CAPTION, 0);
            }
        }

        private void UpdateInstallState()
        {
            bool installed = InstallerCore.IsInstalled();
            _btnInstall.Text = installed ? "Reinstall / Update" : "Install";
            _btnUninstall.Enabled = installed;
            if (installed)
            {
                _lblStatus.Text = "Currently installed. You can update shortcuts or uninstall cleanly.";
                _lblStatus.ForeColor = UiColors.TextSecondary;
            }
            else
            {
                _lblStatus.Text = "Ready to install. Runs 100% locally — no terminal or admin needed.";
                _lblStatus.ForeColor = UiColors.TextSecondary;
            }
        }

        private void OnInstallClick(object sender, EventArgs e)
        {
            try
            {
                string sourceDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                InstallerCore.Install(sourceDir, _chkStartMenu.Checked, _chkDesktop.Checked);

                _lblStatus.Text = "✓ Installed cleanly! Shortcuts and Windows Apps entry created.";
                _lblStatus.ForeColor = UiColors.LiveGreen;
                _btnInstall.Text = "Reinstall / Update";
                _btnUninstall.Enabled = true;

                if (_chkLaunch.Checked)
                {
                    InstallerCore.LaunchInstalledApp();
                    Close();
                }
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "Install failed: " + ex.Message;
                _lblStatus.ForeColor = UiColors.DangerRedHover;
            }
        }

        private void OnUninstallClick(object sender, EventArgs e)
        {
            try
            {
                bool delayed;
                InstallerCore.Uninstall(out delayed);
                if (delayed)
                {
                    InstallerCore.ScheduleSilentSelfCleanup();
                }

                _lblStatus.Text = "✓ Uninstalled cleanly. Shortcuts and app files removed.";
                _lblStatus.ForeColor = UiColors.LiveGreen;
                _btnInstall.Text = "Install";
                _btnUninstall.Enabled = false;
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "Uninstall failed: " + ex.Message;
                _lblStatus.ForeColor = UiColors.DangerRedHover;
            }
        }
    }

    internal static class InstallProgram
    {
        [STAThread]
        private static void Main()
        {
            NativeMethods.EnablePerMonitorDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new InstallForm());
        }
    }
}
