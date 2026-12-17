using System;
using System.Drawing;
using System.Windows.Forms;

namespace WebTabScreenShare
{
    internal sealed class UninstallForm : Form
    {
        private Label _lblStatus;
        private RoundedButton _btnUninstall;
        private RoundedButton _btnClose;
        private bool _scheduleCleanupOnExit;
        private float _scale = 1f;

        public UninstallForm()
        {
            using (Graphics g = CreateGraphics())
            {
                _scale = Math.Max(1f, g.DpiX / 96f);
            }

            Text = "Uninstall WebTab Screen Share";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = UiColors.BgWindow;
            ForeColor = UiColors.TextPrimary;
            DoubleBuffered = true;
            Size = new Size(S(410), S(300));
            Icon = IconHelper.CreateAppIcon(32);

            BuildUi();
            Load += delegate
            {
                NativeMethods.ApplyModernWindowChrome(Handle);
                RefreshState();
            };
            FormClosed += delegate
            {
                if (_scheduleCleanupOnExit)
                {
                    InstallerCore.ScheduleSilentSelfCleanup();
                }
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

            Panel header = new Panel();
            header.SetBounds(0, 0, Width, S(64));
            header.BackColor = UiColors.BgWindow;
            header.MouseDown += DragMouseDown;

            PictureBox pic = new PictureBox();
            pic.SetBounds(pad, S(16), S(34), S(34));
            pic.Image = IconHelper.RenderAppBitmap(S(34));
            pic.SizeMode = PictureBoxSizeMode.StretchImage;
            pic.MouseDown += DragMouseDown;
            header.Controls.Add(pic);

            Label title = new Label();
            title.Text = "Uninstall WebTab Screen Share";
            title.Font = new Font("Segoe UI", 11.5f, FontStyle.Bold);
            title.ForeColor = UiColors.TextPrimary;
            title.AutoSize = true;
            title.Location = new Point(pad + S(44), S(16));
            title.MouseDown += DragMouseDown;
            header.Controls.Add(title);

            Label sub = new Label();
            sub.Text = "Clean removal · No terminal required";
            sub.Font = new Font("Segoe UI", 8.6f);
            sub.ForeColor = UiColors.TextSecondary;
            sub.AutoSize = true;
            sub.Location = new Point(pad + S(45), S(38));
            sub.MouseDown += DragMouseDown;
            header.Controls.Add(sub);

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

            RoundedCardPanel card = new RoundedCardPanel();
            card.SetBounds(pad, S(70), contentW, S(116));

            Label details = new Label();
            details.Text =
                "Clicking Uninstall will:\n" +
                "  • Immediately stop any running WebTab Screen Share instance\n" +
                "  • Remove Start Menu & Desktop shortcuts\n" +
                "  • Remove installed app files & Windows Apps entry";
            details.Font = new Font("Segoe UI", 9f);
            details.ForeColor = UiColors.TextSecondary;
            details.AutoSize = false;
            details.SetBounds(S(14), S(14), contentW - S(28), S(88));
            card.Controls.Add(details);

            Controls.Add(card);

            _lblStatus = new Label();
            _lblStatus.Text = "";
            _lblStatus.Font = new Font("Segoe UI", 9f);
            _lblStatus.ForeColor = UiColors.TextSecondary;
            _lblStatus.AutoSize = false;
            _lblStatus.SetBounds(pad, S(196), contentW, S(34));
            Controls.Add(_lblStatus);

            int btnY = S(238);
            int btnH = S(40);
            int gap = S(10);
            int halfW = (contentW - gap) / 2;

            _btnUninstall = new RoundedButton();
            _btnUninstall.Text = "Uninstall Now";
            _btnUninstall.NormalColor = UiColors.DangerRed;
            _btnUninstall.HoverColor = UiColors.DangerRedHover;
            _btnUninstall.SetBounds(pad, btnY, halfW, btnH);
            _btnUninstall.Click += OnUninstallClick;
            Controls.Add(_btnUninstall);

            _btnClose = new RoundedButton();
            _btnClose.Text = "Cancel";
            _btnClose.NormalColor = UiColors.NeutralBtn;
            _btnClose.HoverColor = UiColors.NeutralBtnHover;
            _btnClose.SetBounds(pad + halfW + gap, btnY, halfW, btnH);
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

        private void RefreshState()
        {
            if (InstallerCore.IsInstalled())
            {
                _lblStatus.Text = "Installed at: " + InstallerCore.InstallDir;
                _lblStatus.ForeColor = UiColors.TextSecondary;
                _btnUninstall.Enabled = true;
            }
            else
            {
                _lblStatus.Text = "WebTab Screen Share is not currently installed.";
                _lblStatus.ForeColor = UiColors.TextMuted;
                _btnUninstall.Enabled = false;
                _btnClose.Text = "Close";
            }
        }

        private void OnUninstallClick(object sender, EventArgs e)
        {
            try
            {
                bool delayed;
                InstallerCore.Uninstall(out delayed);
                _scheduleCleanupOnExit = delayed;

                _lblStatus.Text = "✓ Uninstalled cleanly! All shortcuts and installed files removed.";
                _lblStatus.ForeColor = UiColors.LiveGreen;
                _btnUninstall.Enabled = false;
                _btnUninstall.Text = "Uninstalled";
                _btnClose.Text = "Done";
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "Error: " + ex.Message;
                _lblStatus.ForeColor = UiColors.DangerRedHover;
            }
        }
    }

    internal static class UninstallProgram
    {
        [STAThread]
        private static void Main()
        {
            NativeMethods.EnablePerMonitorDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new UninstallForm());
        }
    }
}
