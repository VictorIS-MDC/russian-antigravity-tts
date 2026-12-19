using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace TTSControl
{
    public static class AppPaths
    {
        public static readonly string UserHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        public static readonly string GeminiConfigDir = Path.Combine(UserHome, @".gemini\config");
        public static readonly string TtsDir = Path.Combine(GeminiConfigDir, "tts");
        public static readonly string ModelsDir = Path.Combine(TtsDir, "models");
        public static readonly string ConfigPath = Path.Combine(TtsDir, "config.json");
        public static readonly string HooksJsonPath = Path.Combine(GeminiConfigDir, "hooks.json");
        public static readonly string PidPath = Path.Combine(TtsDir, "speaker.pid");
        public static readonly string PauseFlag = Path.Combine(TtsDir, "paused.flag");
        public static readonly string LastTextPath = Path.Combine(TtsDir, "last_text.txt");
        public static readonly string OpenRouterKeyPath = Path.Combine(TtsDir, "openrouter_key.txt");
        public static readonly string GeminiKeyPath = Path.Combine(TtsDir, "gemini_key.txt");
        public static readonly string VenvPython = Path.Combine(TtsDir, @"venv\Scripts\python.exe");
        public static readonly string SpeakScript = Path.Combine(TtsDir, "speak.py");
        public static readonly string HookScript = Path.Combine(TtsDir, "hook_stop.py");
        public static readonly string AppBaseDir = AppDomain.CurrentDomain.BaseDirectory;

        public static string FindBundledSource(string fileName)
        {
            string p1 = Path.Combine(AppBaseDir, Path.Combine("src", fileName));
            if (File.Exists(p1)) return p1;
            string p2 = Path.Combine(AppBaseDir, fileName);
            if (File.Exists(p2)) return p2;
            string p3 = Path.Combine(AppBaseDir, Path.Combine("Work Files", fileName));
            if (File.Exists(p3)) return p3;
            return null;
        }
    }

    public enum IconKind
    {
        Auto,
        PlayPause,
        Resume,
        Stop,
        Restart
    }

    public class DarkColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Color.FromArgb(26, 29, 36); } }
        public override Color ImageMarginGradientBegin { get { return Color.FromArgb(26, 29, 36); } }
        public override Color ImageMarginGradientMiddle { get { return Color.FromArgb(26, 29, 36); } }
        public override Color ImageMarginGradientEnd { get { return Color.FromArgb(26, 29, 36); } }
        public override Color MenuBorder { get { return Color.FromArgb(56, 63, 78); } }
        public override Color MenuItemBorder { get { return Color.FromArgb(72, 92, 130); } }
        public override Color MenuItemSelected { get { return Color.FromArgb(42, 54, 76); } }
        public override Color MenuItemSelectedGradientBegin { get { return Color.FromArgb(42, 54, 76); } }
        public override Color MenuItemSelectedGradientEnd { get { return Color.FromArgb(42, 54, 76); } }
        public override Color SeparatorDark { get { return Color.FromArgb(48, 54, 68); } }
        public override Color SeparatorLight { get { return Color.FromArgb(48, 54, 68); } }
        public override Color CheckBackground { get { return Color.FromArgb(30, 58, 95); } }
        public override Color CheckSelectedBackground { get { return Color.FromArgb(42, 74, 118); } }
        public override Color CheckPressedBackground { get { return Color.FromArgb(42, 74, 118); } }
    }

    public class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColorTable()) { }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Selected ? Color.FromArgb(245, 248, 255) : Color.FromArgb(214, 220, 232);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = e.ImageRectangle;
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(30, 58, 95)))
            using (Pen pen = new Pen(Color.FromArgb(96, 165, 250), 1.8f))
            {
                g.FillEllipse(bg, r.X + 2, r.Y + 2, r.Width - 4, r.Height - 4);
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                int cx = r.X + r.Width / 2;
                int cy = r.Y + r.Height / 2;
                g.DrawLines(pen, new PointF[]
                {
                    new PointF(cx - 4, cy),
                    new PointF(cx - 1, cy + 3),
                    new PointF(cx + 4, cy - 3)
                });
            }
        }
    }

    public class IconButton : Control
    {
        public IconKind Kind { get; set; }
        public bool IsActive { get; set; }
        public bool IsPaused { get; set; }

        private bool isHovered = false;
        private bool isPressed = false;

        public IconButton(IconKind kind)
        {
            this.Kind = kind;
            this.Size = new Size(34, 34);
            this.DoubleBuffered = true;
            this.Cursor = Cursors.Hand;

            this.MouseEnter += (s, e) => { isHovered = true; this.Invalidate(); };
            this.MouseLeave += (s, e) => { isHovered = false; isPressed = false; this.Invalidate(); };
            this.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { isPressed = true; this.Invalidate(); } };
            this.MouseUp += (s, e) => { isPressed = false; this.Invalidate(); };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(this.Parent != null ? this.Parent.BackColor : Color.FromArgb(24, 27, 34));

            Rectangle rect = new Rectangle(1, 1, this.Width - 3, this.Height - 3);
            int radius = 9;

            Color bg = Color.FromArgb(36, 41, 51);
            Color border = Color.FromArgb(54, 61, 76);
            Color fg = Color.FromArgb(203, 213, 225);

            if (this.Kind == IconKind.Auto)
            {
                if (this.IsActive)
                {
                    bg = isHovered ? Color.FromArgb(24, 68, 52) : Color.FromArgb(20, 56, 44);
                    border = Color.FromArgb(38, 118, 86);
                    fg = Color.FromArgb(52, 211, 153);
                }
                else
                {
                    bg = isHovered ? Color.FromArgb(40, 45, 56) : Color.FromArgb(30, 34, 43);
                    border = Color.FromArgb(48, 54, 67);
                    fg = Color.FromArgb(100, 112, 132);
                }
            }
            else if (this.Kind == IconKind.PlayPause)
            {
                if (this.IsActive && !this.IsPaused)
                {
                    bg = isHovered ? Color.FromArgb(32, 58, 96) : Color.FromArgb(25, 48, 82);
                    border = Color.FromArgb(52, 98, 168);
                    fg = Color.FromArgb(96, 165, 250);
                }
                else if (this.IsActive && this.IsPaused)
                {
                    bg = isHovered ? Color.FromArgb(74, 54, 22) : Color.FromArgb(62, 45, 18);
                    border = Color.FromArgb(132, 94, 32);
                    fg = Color.FromArgb(251, 191, 36);
                }
                else if (isHovered)
                {
                    bg = Color.FromArgb(44, 52, 68);
                    border = Color.FromArgb(72, 94, 132);
                    fg = Color.FromArgb(147, 197, 253);
                }
            }
            else if (this.Kind == IconKind.Resume)
            {
                if (isHovered)
                {
                    bg = Color.FromArgb(22, 56, 62);
                    border = Color.FromArgb(38, 108, 116);
                    fg = Color.FromArgb(45, 212, 191);
                }
                else
                {
                    fg = Color.FromArgb(94, 214, 198);
                }
            }
            else if (this.Kind == IconKind.Stop)
            {
                if (isHovered)
                {
                    bg = Color.FromArgb(68, 28, 34);
                    border = Color.FromArgb(136, 46, 58);
                    fg = Color.FromArgb(252, 129, 129);
                }
                else
                {
                    fg = Color.FromArgb(232, 102, 102);
                }
            }
            else if (this.Kind == IconKind.Restart)
            {
                if (isHovered)
                {
                    bg = Color.FromArgb(46, 52, 66);
                    border = Color.FromArgb(78, 88, 108);
                    fg = Color.FromArgb(241, 245, 249);
                }
            }

            if (isPressed) rect.Offset(0, 1);

            using (GraphicsPath path = RoundedRect(rect, radius))
            using (SolidBrush br = new SolidBrush(bg))
            using (Pen pen = new Pen(border, 1f))
            {
                g.FillPath(br, path);
                g.DrawPath(pen, path);
            }

            DrawIcon(g, fg, rect);
        }

        private void DrawIcon(Graphics g, Color fg, Rectangle r)
        {
            int cx = r.X + r.Width / 2;
            int cy = r.Y + r.Height / 2;

            using (SolidBrush br = new SolidBrush(fg))
            using (Pen pen = new Pen(fg, 1.8f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                if (this.Kind == IconKind.Auto)
                {
                    PointF[] speaker = new PointF[]
                    {
                        new PointF(cx - 7, cy - 3),
                        new PointF(cx - 4, cy - 3),
                        new PointF(cx, cy - 7),
                        new PointF(cx, cy + 7),
                        new PointF(cx - 4, cy + 3),
                        new PointF(cx - 7, cy + 3)
                    };
                    g.FillPolygon(br, speaker);

                    if (this.IsActive)
                    {
                        g.DrawArc(pen, cx - 1, cy - 4, 6, 8, -55, 110);
                        g.DrawArc(pen, cx + 1, cy - 7, 9, 14, -55, 110);
                    }
                    else
                    {
                        g.DrawLine(pen, cx + 3, cy - 3, cx + 8, cy + 3);
                        g.DrawLine(pen, cx + 8, cy - 3, cx + 3, cy + 3);
                    }
                }
                else if (this.Kind == IconKind.PlayPause)
                {
                    if (this.IsActive && !this.IsPaused)
                    {
                        g.FillRectangle(br, cx - 5, cy - 6, 3.5f, 12);
                        g.FillRectangle(br, cx + 1.5f, cy - 6, 3.5f, 12);
                    }
                    else
                    {
                        PointF[] tri = new PointF[]
                        {
                            new PointF(cx - 4, cy - 6.5f),
                            new PointF(cx + 6.5f, cy),
                            new PointF(cx - 4, cy + 6.5f)
                        };
                        g.FillPolygon(br, tri);
                    }
                }
                else if (this.Kind == IconKind.Resume)
                {
                    g.FillRectangle(br, cx - 6.5f, cy - 5.5f, 2.4f, 11f);
                    PointF[] tri = new PointF[]
                    {
                        new PointF(cx - 1.5f, cy - 5.8f),
                        new PointF(cx + 7f, cy),
                        new PointF(cx - 1.5f, cy + 5.8f)
                    };
                    g.FillPolygon(br, tri);
                }
                else if (this.Kind == IconKind.Stop)
                {
                    Rectangle sRect = new Rectangle(cx - 5, cy - 5, 10, 10);
                    using (GraphicsPath sp = RoundedRect(sRect, 2))
                    {
                        g.FillPath(br, sp);
                    }
                }
                else if (this.Kind == IconKind.Restart)
                {
                    g.FillRectangle(br, cx - 6, cy - 5.5f, 2.3f, 11f);
                    PointF[] tri = new PointF[]
                    {
                        new PointF(cx + 5.5f, cy - 5.5f),
                        new PointF(cx - 2.5f, cy),
                        new PointF(cx + 5.5f, cy + 5.5f)
                    };
                    g.FillPolygon(br, tri);
                }
            }
        }

        public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    // ---------------- MODEL DOWNLOAD DIALOG ----------------

    public class ModelDownloadForm : Form
    {
        private Label lblStatus;
        private ProgressBar bar;
        public bool Succeeded { get; private set; }

        public ModelDownloadForm(string title, Action<Action<string, int>> workerAction)
        {
            this.Text = title;
            this.Size = new Size(420, 145);
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.TopMost = true;
            this.BackColor = Color.FromArgb(24, 27, 34);
            this.ForeColor = Color.FromArgb(226, 232, 240);

            lblStatus = new Label();
            lblStatus.Text = "Подготовка загрузки...";
            lblStatus.Font = new Font("Segoe UI", 9.5f);
            lblStatus.ForeColor = Color.FromArgb(214, 220, 232);
            lblStatus.Location = new Point(18, 18);
            lblStatus.Size = new Size(375, 38);
            this.Controls.Add(lblStatus);

            bar = new ProgressBar();
            bar.Location = new Point(18, 62);
            bar.Size = new Size(370, 22);
            bar.Minimum = 0;
            bar.Maximum = 100;
            this.Controls.Add(bar);

            this.Shown += (s, e) =>
            {
                Thread t = new Thread(() =>
                {
                    try
                    {
                        workerAction((msg, pct) =>
                        {
                            try
                            {
                                this.BeginInvoke((Action)(() =>
                                {
                                    lblStatus.Text = msg;
                                    if (pct >= 0 && pct <= 100)
                                    {
                                        bar.Style = ProgressBarStyle.Continuous;
                                        bar.Value = pct;
                                    }
                                    else
                                    {
                                        bar.Style = ProgressBarStyle.Marquee;
                                    }
                                }));
                            }
                            catch { }
                        });
                        Succeeded = true;
                    }
                    catch (Exception ex)
                    {
                        Succeeded = false;
                        try
                        {
                            this.BeginInvoke((Action)(() =>
                            {
                                MessageBox.Show(this, "Ошибка загрузки: " + ex.Message, "Antigravity TTS", MessageBoxButtons.OK, MessageBoxIcon.Error);
                            }));
                        }
                        catch { }
                    }
                    finally
                    {
                        try { this.BeginInvoke((Action)(() => this.Close())); } catch { }
                    }
                });
                t.IsBackground = true;
                t.Start();
            };
        }

        public static void DownloadFileWithProgress(string url, string destPath, string label, Action<string, int> report)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destPath));
            string tmpPath = destPath + ".part";
            if (File.Exists(tmpPath)) File.Delete(tmpPath);

            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "Antigravity-TTS/1.0";
            req.AllowAutoRedirect = true;
            req.Timeout = 30000;

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream rs = resp.GetResponseStream())
            using (FileStream fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                long total = resp.ContentLength;
                byte[] buf = new byte[65536];
                long readTotal = 0;
                int n;
                int lastPct = -1;
                while ((n = rs.Read(buf, 0, buf.Length)) > 0)
                {
                    fs.Write(buf, 0, n);
                    readTotal += n;
                    if (total > 0)
                    {
                        int pct = (int)((readTotal * 100L) / total);
                        if (pct != lastPct)
                        {
                            lastPct = pct;
                            double mbDone = readTotal / 1048576.0;
                            double mbAll = total / 1048576.0;
                            report(string.Format("{0}: {1:0.0} / {2:0.0} МБ ({3}%)", label, mbDone, mbAll, pct), pct);
                        }
                    }
                    else
                    {
                        report(string.Format("{0}: {1:0.0} МБ...", label, readTotal / 1048576.0), -1);
                    }
                }
            }
            if (File.Exists(destPath)) File.Delete(destPath);
            File.Move(tmpPath, destPath);
        }
    }

    // ---------------- SETTINGS, WIZARD & OAUTH PKCE DIALOG ----------------

    public class SetupForm : Form
    {
        private MainForm parentForm;
        private Label lblEnvStatus;
        private Button btnSetupEnv;
        private Button btnOAuthOpenRouter;
        private TextBox txtOpenRouterKey;
        private TextBox txtGeminiKey;
        private CheckBox chkShowKeys;
        private Label lblLog;
        private volatile TcpListener oauthListener;

        public SetupForm(MainForm owner)
        {
            this.parentForm = owner;
            this.Text = "Antigravity TTS — Настройка и API-ключи (Pre-release v1.0)";
            this.Size = new Size(520, 455);
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.TopMost = true;
            this.BackColor = Color.FromArgb(24, 27, 34);
            this.ForeColor = Color.FromArgb(226, 232, 240);
            this.Font = new Font("Segoe UI", 9f);

            int x = 20;
            int w = 465;

            // Section 1: Antigravity Environment & Hook
            Label l1 = MakeHeader("1. Связка с Antigravity (Python venv + хук авто-озвучки)", x, 16, w);
            this.Controls.Add(l1);

            lblEnvStatus = new Label();
            lblEnvStatus.Location = new Point(x, 40);
            lblEnvStatus.Size = new Size(w, 20);
            this.Controls.Add(lblEnvStatus);

            btnSetupEnv = MakeButton("⚡ Подключить к Antigravity / Обновить окружение", x, 64, w, 32, Color.FromArgb(28, 64, 52), Color.FromArgb(52, 211, 153));
            btnSetupEnv.Click += (s, e) => RunEnvironmentSetupAsync();
            this.Controls.Add(btnSetupEnv);

            // Section 2: OpenRouter (OAuth PKCE 1-click + manual)
            Label l2 = MakeHeader("2. OpenRouter — Бесплатные нейро-голоса Fish Audio S3 Pro", x, 112, w);
            this.Controls.Add(l2);

            btnOAuthOpenRouter = MakeButton("🔗 Подключить OpenRouter в 1 клик через браузер (OAuth PKCE)", x, 136, w, 32, Color.FromArgb(25, 52, 84), Color.FromArgb(96, 165, 250));
            btnOAuthOpenRouter.Click += (s, e) => StartOpenRouterOAuth();
            this.Controls.Add(btnOAuthOpenRouter);

            Label lOrManual = new Label();
            lOrManual.Text = "Или вставьте ключ OpenRouter вручную (sk-or-v1-...):";
            lOrManual.ForeColor = Color.FromArgb(160, 174, 192);
            lOrManual.Location = new Point(x, 174);
            lOrManual.Size = new Size(310, 18);
            this.Controls.Add(lOrManual);

            LinkLabel lnkOr = new LinkLabel();
            lnkOr.Text = "openrouter.ai/settings/keys";
            lnkOr.LinkColor = Color.FromArgb(56, 189, 248);
            lnkOr.ActiveLinkColor = Color.FromArgb(125, 211, 252);
            lnkOr.Location = new Point(x + 312, 174);
            lnkOr.Size = new Size(155, 18);
            lnkOr.TextAlign = ContentAlignment.TopRight;
            lnkOr.Click += (s, e) => SafeOpenUrl("https://openrouter.ai/settings/keys");
            this.Controls.Add(lnkOr);

            txtOpenRouterKey = MakeTextBox(x, 195, w);
            txtOpenRouterKey.UseSystemPasswordChar = true;
            if (File.Exists(AppPaths.OpenRouterKeyPath))
                txtOpenRouterKey.Text = File.ReadAllText(AppPaths.OpenRouterKeyPath, Encoding.UTF8).Trim();
            this.Controls.Add(txtOpenRouterKey);

            // Section 3: Google Gemini 3.8 TTS
            Label l3 = MakeHeader("3. Google Gemini 3.8 Flash Lite TTS (опционально)", x, 234, w);
            this.Controls.Add(l3);

            Label lGem = new Label();
            lGem.Text = "Ключ Google AI Studio (AIza...):";
            lGem.ForeColor = Color.FromArgb(160, 174, 192);
            lGem.Location = new Point(x, 256);
            lGem.Size = new Size(280, 18);
            this.Controls.Add(lGem);

            LinkLabel lnkGem = new LinkLabel();
            lnkGem.Text = "aistudio.google.com/apikey";
            lnkGem.LinkColor = Color.FromArgb(251, 191, 36);
            lnkGem.Location = new Point(x + 305, 256);
            lnkGem.Size = new Size(160, 18);
            lnkGem.TextAlign = ContentAlignment.TopRight;
            lnkGem.Click += (s, e) => SafeOpenUrl("https://aistudio.google.com/apikey");
            this.Controls.Add(lnkGem);

            txtGeminiKey = MakeTextBox(x, 277, w);
            txtGeminiKey.UseSystemPasswordChar = true;
            if (File.Exists(AppPaths.GeminiKeyPath))
                txtGeminiKey.Text = File.ReadAllText(AppPaths.GeminiKeyPath, Encoding.UTF8).Trim();
            this.Controls.Add(txtGeminiKey);

            chkShowKeys = new CheckBox();
            chkShowKeys.Text = "Показать символы ключей";
            chkShowKeys.ForeColor = Color.FromArgb(160, 174, 192);
            chkShowKeys.Location = new Point(x, 307);
            chkShowKeys.Size = new Size(220, 22);
            chkShowKeys.CheckedChanged += (s, e) =>
            {
                bool hide = !chkShowKeys.Checked;
                txtOpenRouterKey.UseSystemPasswordChar = hide;
                txtGeminiKey.UseSystemPasswordChar = hide;
            };
            this.Controls.Add(chkShowKeys);

            lblLog = new Label();
            lblLog.Text = "Без ключей сразу из коробки работают Google Translate (gTTS) и Edge Neural.";
            lblLog.ForeColor = Color.FromArgb(148, 163, 184);
            lblLog.Location = new Point(x, 335);
            lblLog.Size = new Size(w, 34);
            this.Controls.Add(lblLog);

            Button btnTest = MakeButton("🔊 Тест звука", x, 374, 140, 32, Color.FromArgb(38, 44, 56), Color.FromArgb(226, 232, 240));
            btnTest.Click += (s, e) =>
            {
                SaveKeysInternal();
                parentForm.SpeakTestPhrase();
            };
            this.Controls.Add(btnTest);

            Button btnSave = MakeButton("💾 Сохранить и закрыть", x + 155, 374, w - 155, 32, Color.FromArgb(32, 74, 118), Color.FromArgb(241, 245, 249));
            btnSave.Click += (s, e) =>
            {
                SaveKeysInternal();
                this.Close();
            };
            this.Controls.Add(btnSave);

            this.FormClosing += (s, e) => StopOAuthListener();
            RefreshEnvStatus();
        }

        private Label MakeHeader(string text, int x, int y, int w)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            l.ForeColor = Color.FromArgb(241, 245, 249);
            l.Location = new Point(x, y);
            l.Size = new Size(w, 20);
            return l;
        }

        private TextBox MakeTextBox(int x, int y, int w)
        {
            TextBox tb = new TextBox();
            tb.Location = new Point(x, y);
            tb.Size = new Size(w, 24);
            tb.BackColor = Color.FromArgb(36, 41, 51);
            tb.ForeColor = Color.FromArgb(241, 245, 249);
            tb.BorderStyle = BorderStyle.FixedSingle;
            return tb;
        }

        private Button MakeButton(string text, int x, int y, int w, int h, Color bg, Color fg)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Size = new Size(w, h);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Color.FromArgb(64, 74, 94);
            b.BackColor = bg;
            b.ForeColor = fg;
            b.Cursor = Cursors.Hand;
            return b;
        }

        private void SafeOpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        private void RefreshEnvStatus()
        {
            bool hasVenv = File.Exists(AppPaths.VenvPython);
            bool hasScripts = File.Exists(AppPaths.SpeakScript) && File.Exists(AppPaths.HookScript);
            bool hasHook = File.Exists(AppPaths.HooksJsonPath) && File.ReadAllText(AppPaths.HooksJsonPath, Encoding.UTF8).Contains("hook_stop.py");

            if (hasVenv && hasScripts && hasHook)
            {
                lblEnvStatus.Text = "✓ Подключено к Antigravity (Python venv, скрипты и hooks.json готовы)";
                lblEnvStatus.ForeColor = Color.FromArgb(52, 211, 153);
            }
            else
            {
                lblEnvStatus.Text = "⚡ Нажмите кнопку ниже для автонастройки Python-окружения и хука Antigravity";
                lblEnvStatus.ForeColor = Color.FromArgb(251, 191, 36);
            }
        }

        private void SaveKeysInternal()
        {
            try
            {
                Directory.CreateDirectory(AppPaths.TtsDir);
                parentForm.EnsureDefaultConfigAndScripts();

                string orKey = txtOpenRouterKey.Text.Trim();
                if (!string.IsNullOrEmpty(orKey))
                {
                    File.WriteAllText(AppPaths.OpenRouterKeyPath, orKey, new UTF8Encoding(false));
                }
                else if (File.Exists(AppPaths.OpenRouterKeyPath))
                {
                    File.Delete(AppPaths.OpenRouterKeyPath);
                }

                string gemKey = txtGeminiKey.Text.Trim();
                if (!string.IsNullOrEmpty(gemKey))
                {
                    File.WriteAllText(AppPaths.GeminiKeyPath, gemKey, new UTF8Encoding(false));
                }
                else if (File.Exists(AppPaths.GeminiKeyPath))
                {
                    File.Delete(AppPaths.GeminiKeyPath);
                }
            }
            catch { }
        }

        private static string FindSystemPython()
        {
            string[] candidates = new string[] { "python", "py" };
            foreach (string cmd in candidates)
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(cmd, "--version");
                    psi.UseShellExecute = false;
                    psi.RedirectStandardOutput = true;
                    psi.RedirectStandardError = true;
                    psi.CreateNoWindow = true;
                    using (Process p = Process.Start(psi))
                    {
                        string outp = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                        p.WaitForExit(4000);
                        if (p.ExitCode == 0 && outp.Contains("Python 3.")) return cmd;
                    }
                }
                catch { }
            }

            string localProgs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Python");
            if (Directory.Exists(localProgs))
            {
                string[] dirs = Directory.GetDirectories(localProgs, "Python3*");
                Array.Sort(dirs);
                for (int i = dirs.Length - 1; i >= 0; i--)
                {
                    string exe = Path.Combine(dirs[i], "python.exe");
                    if (File.Exists(exe)) return exe;
                }
            }
            return null;
        }

        private void RunEnvironmentSetupAsync()
        {
            btnSetupEnv.Enabled = false;
            lblLog.ForeColor = Color.FromArgb(147, 197, 253);
            lblLog.Text = "Копирование скриптов и проверка Python...";

            Thread t = new Thread(() =>
            {
                try
                {
                    parentForm.EnsureDefaultConfigAndScripts();

                    if (!File.Exists(AppPaths.VenvPython))
                    {
                        string sysPy = FindSystemPython();
                        if (sysPy == null)
                        {
                            UpdateLog("Не найден Python 3.10+! Установите Python с python.org (с галочкой Add to PATH).", true);
                            return;
                        }
                        UpdateLog("Создание виртуального окружения Python (venv)...", false);
                        string venvArgs = (sysPy == "py" ? "-3 " : "") + "-m venv \"" + Path.Combine(AppPaths.TtsDir, "venv") + "\"";
                        if (RunHiddenCmd(sysPy, venvArgs, 120000) != 0)
                        {
                            UpdateLog("Ошибка создания venv.", true);
                            return;
                        }
                    }

                    UpdateLog("Установка пакетов озвучки (edge-tts, gTTS, google-genai)...", false);
                    RunHiddenCmd(AppPaths.VenvPython, "-m pip install -U edge-tts gTTS google-genai --quiet", 240000);

                    UpdateLog("Регистрация хука авто-озвучки в hooks.json...", false);
                    RegisterAntigravityHook();

                    this.BeginInvoke((Action)(() =>
                    {
                        RefreshEnvStatus();
                        lblLog.ForeColor = Color.FromArgb(52, 211, 153);
                        lblLog.Text = "✓ Готово! Связка с Antigravity настроена.";
                        btnSetupEnv.Enabled = true;
                    }));
                }
                catch (Exception ex)
                {
                    UpdateLog("Ошибка настройки: " + ex.Message, true);
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void UpdateLog(string msg, bool isErr)
        {
            try
            {
                this.BeginInvoke((Action)(() =>
                {
                    lblLog.ForeColor = isErr ? Color.FromArgb(248, 113, 113) : Color.FromArgb(147, 197, 253);
                    lblLog.Text = msg;
                    if (isErr) btnSetupEnv.Enabled = true;
                }));
            }
            catch { }
        }

        public static int RunHiddenCmd(string exe, string args, int timeoutMs)
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            using (Process p = Process.Start(psi))
            {
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    return -1;
                }
                return p.ExitCode;
            }
        }

        public static void RegisterAntigravityHook()
        {
            Directory.CreateDirectory(AppPaths.GeminiConfigDir);
            string pyEsc = AppPaths.VenvPython.Replace(@"\", @"\\");
            string hkEsc = AppPaths.HookScript.Replace(@"\", @"\\");

            string hookEntry =
                "  \"edge-tts-speaker\": {\n" +
                "    \"enabled\": true,\n" +
                "    \"Stop\": [\n" +
                "      {\n" +
                "        \"type\": \"command\",\n" +
                "        \"command\": \"" + pyEsc + " " + hkEsc + " stop\",\n" +
                "        \"timeout\": 10\n" +
                "      }\n" +
                "    ],\n" +
                "    \"PreInvocation\": [\n" +
                "      {\n" +
                "        \"type\": \"command\",\n" +
                "        \"command\": \"" + pyEsc + " " + hkEsc + " pre\",\n" +
                "        \"timeout\": 5\n" +
                "      }\n" +
                "    ]\n" +
                "  }";

            if (!File.Exists(AppPaths.HooksJsonPath))
            {
                File.WriteAllText(AppPaths.HooksJsonPath, "{\n" + hookEntry + "\n}\n", new UTF8Encoding(false));
                return;
            }

            string existing = File.ReadAllText(AppPaths.HooksJsonPath, Encoding.UTF8);
            if (existing.Contains("hook_stop.py"))
            {
                // Update paths in case user folder changed
                string updated = Regex.Replace(
                    existing,
                    "\"command\"\\s*:\\s*\"[^\"]*hook_stop\\.py\\s+stop\"",
                    "\"command\": \"" + pyEsc + " " + hkEsc + " stop\""
                );
                updated = Regex.Replace(
                    updated,
                    "\"command\"\\s*:\\s*\"[^\"]*hook_stop\\.py\\s+pre\"",
                    "\"command\": \"" + pyEsc + " " + hkEsc + " pre\""
                );
                File.WriteAllText(AppPaths.HooksJsonPath, updated, new UTF8Encoding(false));
                return;
            }

            int lastBrace = existing.LastIndexOf('}');
            if (lastBrace > 0)
            {
                string before = existing.Substring(0, lastBrace).TrimEnd();
                string comma = before.EndsWith("{") ? "\n" : ",\n";
                File.WriteAllText(AppPaths.HooksJsonPath, before + comma + hookEntry + "\n}\n", new UTF8Encoding(false));
            }
        }

        // ---------------- OPENROUTER 1-CLICK OAUTH PKCE ----------------

        private static string Base64UrlEncode(byte[] bytes)
        {
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private void StopOAuthListener()
        {
            try
            {
                if (oauthListener != null)
                {
                    oauthListener.Stop();
                    oauthListener = null;
                }
            }
            catch { }
        }

        private void StartOpenRouterOAuth()
        {
            StopOAuthListener();

            byte[] rnd = new byte[32];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(rnd);
            }
            string verifier = Base64UrlEncode(rnd);
            string challenge;
            using (SHA256 sha = SHA256.Create())
            {
                challenge = Base64UrlEncode(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            }

            int port = 38457;
            try
            {
                oauthListener = new TcpListener(IPAddress.Loopback, port);
                oauthListener.Start();
            }
            catch
            {
                oauthListener = new TcpListener(IPAddress.Loopback, 0);
                oauthListener.Start();
                port = ((IPEndPoint)oauthListener.LocalEndpoint).Port;
            }

            string callbackUrl = "http://127.0.0.1:" + port + "/callback";
            string authUrl = "https://openrouter.ai/auth?callback_url=" + Uri.EscapeDataString(callbackUrl) +
                             "&code_challenge=" + Uri.EscapeDataString(challenge) +
                             "&code_challenge_method=S256";

            lblLog.ForeColor = Color.FromArgb(147, 197, 253);
            lblLog.Text = "Открыт браузер — задайте лимит (например $0.5 или $0 для Free) и нажмите Allow...";

            SafeOpenUrl(authUrl);

            Thread t = new Thread(() =>
            {
                try
                {
                    using (TcpClient client = oauthListener.AcceptTcpClient())
                    using (NetworkStream ns = client.GetStream())
                    {
                        byte[] buf = new byte[4096];
                        int read = ns.Read(buf, 0, buf.Length);
                        string reqText = Encoding.UTF8.GetString(buf, 0, Math.Max(0, read));

                        Match m = Regex.Match(reqText, @"GET\s+/callback\?[^\s]*code=([^&\s]+)");
                        string code = m.Success ? Uri.UnescapeDataString(m.Groups[1].Value) : null;

                        string html = "<html><head><meta charset='utf-8'><title>Antigravity TTS</title></head>" +
                            "<body style='background:#181B22;color:#E2E8F0;font-family:Segoe UI,sans-serif;display:flex;align-items:center;justify-content:center;height:90vh;'>" +
                            "<div style='background:#242933;padding:32px;border-radius:14px;border:1px solid #384152;text-align:center;'>" +
                            "<h2 style='color:#34D399;margin-top:0;'>✓ Ключ передан в Antigravity TTS!</h2>" +
                            "<p>Можете закрыть эту вкладку и вернуться к пульту.</p></div></body></html>";
                        byte[] bodyBytes = Encoding.UTF8.GetBytes(html);
                        string respHdr = "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + bodyBytes.Length + "\r\nConnection: close\r\n\r\n";
                        byte[] hdrBytes = Encoding.ASCII.GetBytes(respHdr);
                        ns.Write(hdrBytes, 0, hdrBytes.Length);
                        ns.Write(bodyBytes, 0, bodyBytes.Length);
                        ns.Flush();

                        StopOAuthListener();

                        if (string.IsNullOrEmpty(code))
                        {
                            UpdateLog("Не получен код авторизации от OpenRouter.", true);
                            return;
                        }

                        string apiKey = ExchangeOpenRouterCode(code, verifier);
                        if (!string.IsNullOrEmpty(apiKey))
                        {
                            Directory.CreateDirectory(AppPaths.TtsDir);
                            parentForm.EnsureDefaultConfigAndScripts();
                            File.WriteAllText(AppPaths.OpenRouterKeyPath, apiKey, new UTF8Encoding(false));
                            parentForm.SetConfigString("engine", "openrouter");

                            this.BeginInvoke((Action)(() =>
                            {
                                txtOpenRouterKey.Text = apiKey;
                                lblLog.ForeColor = Color.FromArgb(52, 211, 153);
                                lblLog.Text = "✓ OpenRouter успешно подключён в 1 клик! Бесплатные голоса Fish Audio активированы.";
                            }));
                        }
                        else
                        {
                            UpdateLog("Не удалось обменять код на API-ключ OpenRouter.", true);
                        }
                    }
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private static string ExchangeOpenRouterCode(string code, string verifier)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://openrouter.ai/api/v1/auth/keys");
            req.Method = "POST";
            req.ContentType = "application/json";
            req.Timeout = 15000;

            string jsonPayload = "{\"code\":\"" + code + "\",\"code_verifier\":\"" + verifier + "\",\"code_challenge_method\":\"S256\"}";
            byte[] payloadBytes = Encoding.UTF8.GetBytes(jsonPayload);
            using (Stream rs = req.GetRequestStream())
            {
                rs.Write(payloadBytes, 0, payloadBytes.Length);
            }

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                string respJson = sr.ReadToEnd();
                Match m = Regex.Match(respJson, "\"key\"\\s*:\\s*\"([^\"]+)\"");
                return m.Success ? m.Groups[1].Value : null;
            }
        }
    }

    // ---------------- MAIN FLOATING CONTROLLER ----------------

    public class MainForm : Form
    {
        private IconButton btnAuto;
        private IconButton btnPlay;
        private IconButton btnResume;
        private IconButton btnStop;
        private IconButton btnRestart;
        private Label lblClose;
        private System.Windows.Forms.Timer statusTimer;
        private ContextMenuStrip menu;

        private bool isDragging = false;
        private Point dragStart;

        public MainForm()
        {
            EnsureDefaultConfigAndScripts();

            this.Text = "Antigravity TTS";
            this.FormBorderStyle = FormBorderStyle.None;
            this.TopMost = true;
            this.StartPosition = FormStartPosition.Manual;
            this.Size = new Size(48, 222);
            this.BackColor = Color.FromArgb(24, 27, 34);
            this.DoubleBuffered = true;
            this.ShowInTaskbar = false;

            UpdateFormRegion();

            Rectangle screen = Screen.PrimaryScreen.WorkingArea;
            this.Location = new Point(screen.Right - this.Width - 16, screen.Bottom - this.Height - 24);

            BuildContextMenu();
            this.ContextMenuStrip = menu;

            lblClose = new Label();
            lblClose.Text = "×";
            lblClose.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            lblClose.ForeColor = Color.FromArgb(130, 140, 158);
            lblClose.Location = new Point(31, 3);
            lblClose.Size = new Size(14, 14);
            lblClose.TextAlign = ContentAlignment.MiddleCenter;
            lblClose.Cursor = Cursors.Hand;
            lblClose.MouseEnter += (s, e) => lblClose.ForeColor = Color.FromArgb(248, 113, 113);
            lblClose.MouseLeave += (s, e) => lblClose.ForeColor = Color.FromArgb(130, 140, 158);
            lblClose.Click += (s, e) => this.Close();
            this.Controls.Add(lblClose);

            btnAuto = new IconButton(IconKind.Auto);
            btnAuto.Location = new Point(7, 20);
            btnAuto.Click += (s, e) => ToggleAuto();
            btnAuto.ContextMenuStrip = menu;
            this.Controls.Add(btnAuto);

            btnPlay = new IconButton(IconKind.PlayPause);
            btnPlay.Location = new Point(7, 58);
            btnPlay.Click += (s, e) => OnPlayPause();
            btnPlay.ContextMenuStrip = menu;
            this.Controls.Add(btnPlay);

            btnResume = new IconButton(IconKind.Resume);
            btnResume.Location = new Point(7, 96);
            btnResume.Click += (s, e) => OnResume();
            btnResume.ContextMenuStrip = menu;
            this.Controls.Add(btnResume);

            btnStop = new IconButton(IconKind.Stop);
            btnStop.Location = new Point(7, 134);
            btnStop.Click += (s, e) => OnStop();
            btnStop.ContextMenuStrip = menu;
            this.Controls.Add(btnStop);

            btnRestart = new IconButton(IconKind.Restart);
            btnRestart.Location = new Point(7, 172);
            btnRestart.Click += (s, e) => OnRestart();
            btnRestart.ContextMenuStrip = menu;
            this.Controls.Add(btnRestart);

            AttachDrag(this);

            ToolTip tt = new ToolTip();
            tt.SetToolTip(btnAuto, "Авто-озвучка (Вкл / Выкл) • ПКМ — выбор модели, голоса и API-ключей");
            tt.SetToolTip(btnPlay, "Play / Пауза • ПКМ — выбор модели, голоса и API-ключей");
            tt.SetToolTip(btnResume, "Продолжить с последнего предложения (-1 предл.) • ПКМ — меню");
            tt.SetToolTip(btnStop, "Стоп • ПКМ — выбор модели, голоса и API-ключей");
            tt.SetToolTip(btnRestart, "Сначала • ПКМ — выбор модели, голоса и API-ключей");
            tt.SetToolTip(lblClose, "Закрыть пульт");

            statusTimer = new System.Windows.Forms.Timer();
            statusTimer.Interval = 150;
            statusTimer.Tick += (s, e) => RefreshUiState();
            statusTimer.Start();

            RefreshUiState();

            // First-run onboarding wizard if Python venv is not set up yet
            this.Shown += (s, e) =>
            {
                if (!File.Exists(AppPaths.VenvPython))
                {
                    OpenSetupDialog();
                }
            };
        }

        public void EnsureDefaultConfigAndScripts()
        {
            try
            {
                Directory.CreateDirectory(AppPaths.TtsDir);

                string srcSpeak = AppPaths.FindBundledSource("speak.py");
                if (srcSpeak != null && (!File.Exists(AppPaths.SpeakScript) || File.GetLastWriteTimeUtc(srcSpeak) > File.GetLastWriteTimeUtc(AppPaths.SpeakScript)))
                {
                    File.Copy(srcSpeak, AppPaths.SpeakScript, true);
                }

                string srcHook = AppPaths.FindBundledSource("hook_stop.py");
                if (srcHook != null && (!File.Exists(AppPaths.HookScript) || File.GetLastWriteTimeUtc(srcHook) > File.GetLastWriteTimeUtc(AppPaths.HookScript)))
                {
                    File.Copy(srcHook, AppPaths.HookScript, true);
                }

                if (!File.Exists(AppPaths.ConfigPath))
                {
                    string defSilero = Path.Combine(AppPaths.ModelsDir, @"silero\v4_ru.pt").Replace(@"\", @"\\");
                    string defPiperExe = Path.Combine(AppPaths.ModelsDir, @"piper\piper\piper.exe").Replace(@"\", @"\\");
                    string defPiperMdl = Path.Combine(AppPaths.ModelsDir, @"piper\ru_RU-ruslan-medium.onnx").Replace(@"\", @"\\");
                    string defEngine = File.Exists(AppPaths.OpenRouterKeyPath) ? "openrouter" : (File.Exists(AppPaths.GeminiKeyPath) ? "gemini" : "gtts");

                    string json =
                        "{\n" +
                        "  \"enabled\": true,\n" +
                        "  \"engine\": \"" + defEngine + "\",\n" +
                        "  \"voice\": \"ru-RU-DmitryNeural\",\n" +
                        "  \"rate\": \"+0%\",\n" +
                        "  \"volume\": \"+0%\",\n" +
                        "  \"silero_model\": \"" + defSilero + "\",\n" +
                        "  \"silero_voice\": \"aidar\",\n" +
                        "  \"gemini_voice\": \"Puck\",\n" +
                        "  \"openrouter_model\": \"fish-audio/s3-pro:free\",\n" +
                        "  \"openrouter_voice\": \"2a1036d645634680b3cc69aeeb60375b\",\n" +
                        "  \"piper_exe\": \"" + defPiperExe + "\",\n" +
                        "  \"piper_model\": \"" + defPiperMdl + "\",\n" +
                        "  \"piper_length_scale\": 1.0,\n" +
                        "  \"max_chars\": 6000\n" +
                        "}\n";
                    File.WriteAllText(AppPaths.ConfigPath, json, new UTF8Encoding(false));
                }
            }
            catch { }
        }

        private void OpenSetupDialog()
        {
            using (SetupForm f = new SetupForm(this))
            {
                f.ShowDialog(this);
            }
            RefreshUiState();
            this.Invalidate();
        }

        public void SpeakTestPhrase()
        {
            try
            {
                Directory.CreateDirectory(AppPaths.TtsDir);
                File.WriteAllText(AppPaths.LastTextPath, "Привет! Озвучка Антигравити настроена и готова к работе.", new UTF8Encoding(false));
                OnRestart();
            }
            catch { }
        }

        // ---------------- ON-DEMAND LOCAL MODEL RESOLUTION & DOWNLOAD ----------------

        private string GetSileroModelPath()
        {
            string cfgPath = GetConfigString("silero_model", "").Replace(@"\\", @"\");
            if (!string.IsNullOrEmpty(cfgPath) && File.Exists(cfgPath)) return cfgPath;
            string defPath = Path.Combine(AppPaths.ModelsDir, @"silero\v4_ru.pt");
            return defPath;
        }

        private bool IsSileroInstalled()
        {
            return File.Exists(GetSileroModelPath());
        }

        private string GetPiperBaseDir()
        {
            string curModel = GetConfigString("piper_model", "").Replace(@"\\", @"\");
            if (!string.IsNullOrEmpty(curModel))
            {
                string dir = Path.GetDirectoryName(curModel);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir;
            }
            return Path.Combine(AppPaths.ModelsDir, "piper");
        }

        private string GetPiperExePath()
        {
            string cfgExe = GetConfigString("piper_exe", "").Replace(@"\\", @"\");
            if (!string.IsNullOrEmpty(cfgExe) && File.Exists(cfgExe)) return cfgExe;
            string p1 = Path.Combine(GetPiperBaseDir(), @"piper\piper.exe");
            if (File.Exists(p1)) return p1;
            return Path.Combine(AppPaths.ModelsDir, @"piper\piper\piper.exe");
        }

        private string GetPiperVoicePath(string voiceShort)
        {
            string fileName = "ru_RU-" + voiceShort + "-medium.onnx";
            string p1 = Path.Combine(GetPiperBaseDir(), fileName);
            if (File.Exists(p1)) return p1;
            return Path.Combine(AppPaths.ModelsDir, Path.Combine("piper", fileName));
        }

        private bool IsPiperVoiceInstalled(string voiceShort)
        {
            return File.Exists(GetPiperExePath()) && File.Exists(GetPiperVoicePath(voiceShort));
        }

        private void SelectSileroVoice(string speaker)
        {
            if (!IsSileroInstalled())
            {
                DialogResult dr = MessageBox.Show(
                    this,
                    "Локальная модель Silero v4 48kHz (~38 МБ) ещё не загружена.\nСкачать её сейчас с официального сервера Silero (и при необходимости установить CPU PyTorch в venv)?",
                    "Скачивание Silero v4",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question
                );
                if (dr != DialogResult.Yes) return;

                string targetPt = Path.Combine(AppPaths.ModelsDir, @"silero\v4_ru.pt");
                using (ModelDownloadForm dlg = new ModelDownloadForm("Загрузка Silero v4 (48 kHz)", report =>
                {
                    ModelDownloadForm.DownloadFileWithProgress("https://models.silero.ai/models/tts/ru/v4_ru.pt", targetPt, "Silero v4_ru.pt", report);
                    if (File.Exists(AppPaths.VenvPython))
                    {
                        int hasTorch = SetupForm.RunHiddenCmd(AppPaths.VenvPython, "-c \"import torch\"", 10000);
                        if (hasTorch != 0)
                        {
                            report("Установка PyTorch CPU в venv (один раз, ~1–2 мин)...", -1);
                            SetupForm.RunHiddenCmd(AppPaths.VenvPython, "-m pip install torch --index-url https://download.pytorch.org/whl/cpu --quiet", 600000);
                        }
                    }
                }))
                {
                    dlg.ShowDialog(this);
                    if (!dlg.Succeeded || !File.Exists(targetPt)) return;
                }
                SetConfigString("silero_model", targetPt.Replace(@"\", @"\\"));
            }

            SetConfigString("engine", "silero");
            SetConfigString("silero_voice", speaker);
            ResumeIfPlaying();
        }

        private void SelectPiperVoice(string voiceShort)
        {
            string exePath = GetPiperExePath();
            string onnxPath = GetPiperVoicePath(voiceShort);

            if (!File.Exists(exePath) || !File.Exists(onnxPath))
            {
                bool needExe = !File.Exists(exePath);
                string sizeHint = needExe ? "~82 МБ (движок Piper + голос)" : "~60 МБ (голос)";
                DialogResult dr = MessageBox.Show(
                    this,
                    "Локальный голос Piper (" + voiceShort + ") ещё не установлен.\nСкачать " + sizeHint + " с официальных репозиториев GitHub / HuggingFace?",
                    "Скачивание Piper TTS",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question
                );
                if (dr != DialogResult.Yes) return;

                string piperRoot = Path.Combine(AppPaths.ModelsDir, "piper");
                string targetExe = needExe ? Path.Combine(piperRoot, @"piper\piper.exe") : exePath;
                string targetOnnx = Path.Combine(piperRoot, "ru_RU-" + voiceShort + "-medium.onnx");
                string targetJson = targetOnnx + ".json";

                using (ModelDownloadForm dlg = new ModelDownloadForm("Загрузка Piper TTS (" + voiceShort + ")", report =>
                {
                    Directory.CreateDirectory(piperRoot);
                    if (needExe)
                    {
                        string zipTmp = Path.Combine(piperRoot, "piper_windows_amd64.zip");
                        ModelDownloadForm.DownloadFileWithProgress(
                            "https://github.com/rhasspy/piper/releases/latest/download/piper_windows_amd64.zip",
                            zipTmp,
                            "Движок Piper",
                            report
                        );
                        report("Распаковка Piper...", -1);
                        string subDir = Path.Combine(piperRoot, "piper");
                        if (Directory.Exists(subDir)) Directory.Delete(subDir, true);
                        ZipFile.ExtractToDirectory(zipTmp, piperRoot);
                        File.Delete(zipTmp);
                    }

                    string hfBase = "https://huggingface.co/rhasspy/piper-voices/resolve/main/ru/ru_RU/" + voiceShort + "/medium/ru_RU-" + voiceShort + "-medium.onnx";
                    ModelDownloadForm.DownloadFileWithProgress(hfBase, targetOnnx, "Голос " + voiceShort, report);
                    ModelDownloadForm.DownloadFileWithProgress(hfBase + ".json", targetJson, "Конфиг голоса", report);
                }))
                {
                    dlg.ShowDialog(this);
                    if (!dlg.Succeeded || !File.Exists(targetOnnx)) return;
                }

                SetConfigString("piper_exe", targetExe.Replace(@"\", @"\\"));
                onnxPath = targetOnnx;
            }

            SetConfigString("engine", "piper");
            SetConfigString("piper_model", onnxPath.Replace(@"\", @"\\"));
            ResumeIfPlaying();
        }

        private void RequireKeyOrSelect(string engineName, string keyFilePath, Action applySelection)
        {
            if (!File.Exists(keyFilePath) || string.IsNullOrEmpty(File.ReadAllText(keyFilePath, Encoding.UTF8).Trim()))
            {
                DialogResult dr = MessageBox.Show(
                    this,
                    "Для движка " + engineName + " ещё не подключён API-ключ.\nОткрыть окно настройки ключей (подключение в 1 клик)?",
                    "Antigravity TTS",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information
                );
                if (dr == DialogResult.Yes) OpenSetupDialog();
                if (!File.Exists(keyFilePath) || string.IsNullOrEmpty(File.ReadAllText(keyFilePath, Encoding.UTF8).Trim()))
                    return;
            }
            applySelection();
        }

        private void UpdateFormRegion()
        {
            using (GraphicsPath path = IconButton.RoundedRect(new Rectangle(0, 0, this.Width, this.Height), 14))
            {
                this.Region = new Region(path);
            }
        }

        private void ResumeIfPlaying()
        {
            if (IsSpeakerRunning())
            {
                OnResume();
            }
        }

        private void BuildContextMenu()
        {
            menu = new ContextMenuStrip();
            menu.Renderer = new DarkMenuRenderer();
            menu.BackColor = Color.FromArgb(26, 29, 36);
            menu.ForeColor = Color.FromArgb(214, 220, 232);
            menu.ShowImageMargin = true;

            ToolStripMenuItem mSettings = new ToolStripMenuItem("⚙ Настройки и API-ключи...");
            mSettings.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            mSettings.Click += (s, e) => OpenSetupDialog();

            // 1. Gemini 3.8 TTS
            ToolStripMenuItem gPuck = new ToolStripMenuItem("Gemini TTS: Puck (мужской живой)");
            gPuck.Click += (s, e) => RequireKeyOrSelect("Gemini TTS", AppPaths.GeminiKeyPath, () => { SetConfigString("engine", "gemini"); SetConfigString("gemini_voice", "Puck"); ResumeIfPlaying(); });

            ToolStripMenuItem gCharon = new ToolStripMenuItem("Gemini TTS: Charon (мужской спокойный)");
            gCharon.Click += (s, e) => RequireKeyOrSelect("Gemini TTS", AppPaths.GeminiKeyPath, () => { SetConfigString("engine", "gemini"); SetConfigString("gemini_voice", "Charon"); ResumeIfPlaying(); });

            ToolStripMenuItem gFenrir = new ToolStripMenuItem("Gemini TTS: Fenrir (мужской уверенный)");
            gFenrir.Click += (s, e) => RequireKeyOrSelect("Gemini TTS", AppPaths.GeminiKeyPath, () => { SetConfigString("engine", "gemini"); SetConfigString("gemini_voice", "Fenrir"); ResumeIfPlaying(); });

            ToolStripMenuItem gKore = new ToolStripMenuItem("Gemini TTS: Kore (женский чистый)");
            gKore.Click += (s, e) => RequireKeyOrSelect("Gemini TTS", AppPaths.GeminiKeyPath, () => { SetConfigString("engine", "gemini"); SetConfigString("gemini_voice", "Kore"); ResumeIfPlaying(); });

            ToolStripMenuItem gAoede = new ToolStripMenuItem("Gemini TTS: Aoede (женский мягкий)");
            gAoede.Click += (s, e) => RequireKeyOrSelect("Gemini TTS", AppPaths.GeminiKeyPath, () => { SetConfigString("engine", "gemini"); SetConfigString("gemini_voice", "Aoede"); ResumeIfPlaying(); });

            // 2. OpenRouter Free TTS (Fish Audio S3 Pro — fixed Russian voices)
            ToolStripMenuItem orFemCalm = new ToolStripMenuItem("OpenRouter (Free): Девушка — уютный диктор");
            orFemCalm.Click += (s, e) => RequireKeyOrSelect("OpenRouter", AppPaths.OpenRouterKeyPath, () => { SetConfigString("engine", "openrouter"); SetConfigString("openrouter_model", "fish-audio/s3-pro:free"); SetConfigString("openrouter_voice", "2a1036d645634680b3cc69aeeb60375b"); ResumeIfPlaying(); });

            ToolStripMenuItem orFemClear = new ToolStripMenuItem("OpenRouter (Free): Девушка — чёткий диктор");
            orFemClear.Click += (s, e) => RequireKeyOrSelect("OpenRouter", AppPaths.OpenRouterKeyPath, () => { SetConfigString("engine", "openrouter"); SetConfigString("openrouter_model", "fish-audio/s3-pro:free"); SetConfigString("openrouter_voice", "c2805221e4b544458014d610f82b5aa5"); ResumeIfPlaying(); });

            ToolStripMenuItem orFemYoung = new ToolStripMenuItem("OpenRouter (Free): Девушка — молодой живой");
            orFemYoung.Click += (s, e) => RequireKeyOrSelect("OpenRouter", AppPaths.OpenRouterKeyPath, () => { SetConfigString("engine", "openrouter"); SetConfigString("openrouter_model", "fish-audio/s3-pro:free"); SetConfigString("openrouter_voice", "d567e990d9ad433892ed15ecfd70ce54"); ResumeIfPlaying(); });

            ToolStripMenuItem orMalePro = new ToolStripMenuItem("OpenRouter (Free): Мужской — профи диктор");
            orMalePro.Click += (s, e) => RequireKeyOrSelect("OpenRouter", AppPaths.OpenRouterKeyPath, () => { SetConfigString("engine", "openrouter"); SetConfigString("openrouter_model", "fish-audio/s3-pro:free"); SetConfigString("openrouter_voice", "7312c38557eb4fb384e3874e8e9cea67"); ResumeIfPlaying(); });

            ToolStripMenuItem orMaleAnalyst = new ToolStripMenuItem("OpenRouter (Free): Мужской — аналитик");
            orMaleAnalyst.Click += (s, e) => RequireKeyOrSelect("OpenRouter", AppPaths.OpenRouterKeyPath, () => { SetConfigString("engine", "openrouter"); SetConfigString("openrouter_model", "fish-audio/s3-pro:free"); SetConfigString("openrouter_voice", "868377a7b08f4c0d9acf8c9f059571aa"); ResumeIfPlaying(); });

            ToolStripMenuItem orMaleCasual = new ToolStripMenuItem("OpenRouter (Free): Мужской — свойский");
            orMaleCasual.Click += (s, e) => RequireKeyOrSelect("OpenRouter", AppPaths.OpenRouterKeyPath, () => { SetConfigString("engine", "openrouter"); SetConfigString("openrouter_model", "fish-audio/s3-pro:free"); SetConfigString("openrouter_voice", "6ada82e315e648b6a30a2e2210844cbf"); ResumeIfPlaying(); });

            // 3. Edge Neural & gTTS (Zero-key Cloud)
            ToolStripMenuItem mEdgeDmitry = new ToolStripMenuItem("Edge (без ключа): Дмитрий");
            mEdgeDmitry.Click += (s, e) => { SetConfigString("engine", "edge"); SetConfigString("voice", "ru-RU-DmitryNeural"); ResumeIfPlaying(); };

            ToolStripMenuItem mEdgeSvetlana = new ToolStripMenuItem("Edge (без ключа): Светлана");
            mEdgeSvetlana.Click += (s, e) => { SetConfigString("engine", "edge"); SetConfigString("voice", "ru-RU-SvetlanaNeural"); ResumeIfPlaying(); };

            ToolStripMenuItem mEdgeEmma = new ToolStripMenuItem("Edge (без ключа): Эмма (Multilingual)");
            mEdgeEmma.Click += (s, e) => { SetConfigString("engine", "edge"); SetConfigString("voice", "en-US-EmmaMultilingualNeural"); ResumeIfPlaying(); };

            ToolStripMenuItem mGtts = new ToolStripMenuItem("Google Translate (gTTS — без ключа)");
            mGtts.Click += (s, e) => { SetConfigString("engine", "gtts"); ResumeIfPlaying(); };

            // 4. Silero 48 kHz (Local Offline, on-demand download)
            ToolStripMenuItem sAidar = new ToolStripMenuItem("Silero 48k (оффлайн): Айдар");
            sAidar.Click += (s, e) => SelectSileroVoice("aidar");

            ToolStripMenuItem sEugene = new ToolStripMenuItem("Silero 48k (оффлайн): Евгений");
            sEugene.Click += (s, e) => SelectSileroVoice("eugene");

            ToolStripMenuItem sKseniya = new ToolStripMenuItem("Silero 48k (оффлайн): Ксения");
            sKseniya.Click += (s, e) => SelectSileroVoice("kseniya");

            ToolStripMenuItem sXenia = new ToolStripMenuItem("Silero 48k (оффлайн): Ксюша");
            sXenia.Click += (s, e) => SelectSileroVoice("xenia");

            ToolStripMenuItem sBaya = new ToolStripMenuItem("Silero 48k (оффлайн): Байя");
            sBaya.Click += (s, e) => SelectSileroVoice("baya");

            // 5. Piper (Local Offline, on-demand download)
            ToolStripMenuItem mPiperDenis = new ToolStripMenuItem("Piper (оффлайн): Денис");
            mPiperDenis.Click += (s, e) => SelectPiperVoice("denis");

            ToolStripMenuItem mPiperRuslan = new ToolStripMenuItem("Piper (оффлайн): Руслан");
            mPiperRuslan.Click += (s, e) => SelectPiperVoice("ruslan");

            ToolStripMenuItem mPiperDmitri = new ToolStripMenuItem("Piper (оффлайн): Дмитрий");
            mPiperDmitri.Click += (s, e) => SelectPiperVoice("dmitri");

            ToolStripMenuItem mPiperIrina = new ToolStripMenuItem("Piper (оффлайн): Ирина");
            mPiperIrina.Click += (s, e) => SelectPiperVoice("irina");

            // Speed
            ToolStripMenuItem mSpeedSlow = new ToolStripMenuItem("Скорость: Размеренная (-10%)");
            mSpeedSlow.Click += (s, e) => { SetConfigString("rate", "-10%"); SetConfigNumber("piper_length_scale", "1.12"); ResumeIfPlaying(); };

            ToolStripMenuItem mSpeedNorm = new ToolStripMenuItem("Скорость: Нормальная");
            mSpeedNorm.Click += (s, e) => { SetConfigString("rate", "+0%"); SetConfigNumber("piper_length_scale", "1.0"); ResumeIfPlaying(); };

            ToolStripMenuItem mSpeedFast = new ToolStripMenuItem("Скорость: Бодрая (+10%)");
            mSpeedFast.Click += (s, e) => { SetConfigString("rate", "+10%"); SetConfigNumber("piper_length_scale", "0.90"); ResumeIfPlaying(); };

            ToolStripMenuItem mSpeedTurbo = new ToolStripMenuItem("Скорость: Быстрая (+20%)");
            mSpeedTurbo.Click += (s, e) => { SetConfigString("rate", "+20%"); SetConfigNumber("piper_length_scale", "0.82"); ResumeIfPlaying(); };

            ToolStripMenuItem mClose = new ToolStripMenuItem("Закрыть пульт");
            mClose.Click += (s, e) => this.Close();

            menu.Items.Add(mSettings);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(orFemCalm);
            menu.Items.Add(orFemClear);
            menu.Items.Add(orFemYoung);
            menu.Items.Add(orMalePro);
            menu.Items.Add(orMaleAnalyst);
            menu.Items.Add(orMaleCasual);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(gPuck);
            menu.Items.Add(gCharon);
            menu.Items.Add(gFenrir);
            menu.Items.Add(gKore);
            menu.Items.Add(gAoede);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(mEdgeDmitry);
            menu.Items.Add(mEdgeSvetlana);
            menu.Items.Add(mEdgeEmma);
            menu.Items.Add(mGtts);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(sAidar);
            menu.Items.Add(sEugene);
            menu.Items.Add(sKseniya);
            menu.Items.Add(sXenia);
            menu.Items.Add(sBaya);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(mPiperDenis);
            menu.Items.Add(mPiperRuslan);
            menu.Items.Add(mPiperDmitri);
            menu.Items.Add(mPiperIrina);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(mSpeedSlow);
            menu.Items.Add(mSpeedNorm);
            menu.Items.Add(mSpeedFast);
            menu.Items.Add(mSpeedTurbo);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(mClose);

            menu.Opening += (s, e) =>
            {
                string eng = GetConfigString("engine", "gtts").ToLower();
                string sVoice = GetConfigString("silero_voice", "aidar").ToLower();
                string gVoice = GetConfigString("gemini_voice", "Puck");
                string orVoice = GetConfigString("openrouter_voice", "2a1036d645634680b3cc69aeeb60375b");
                string eVoice = GetConfigString("voice", "ru-RU-DmitryNeural");
                string pModel = GetConfigString("piper_model", "").ToLower();
                string rate = GetConfigString("rate", "+0%");

                bool silOk = IsSileroInstalled();
                string silTag = silOk ? "" : " [Скачать]";
                sAidar.Text = "Silero 48k (оффлайн): Айдар" + silTag;
                sEugene.Text = "Silero 48k (оффлайн): Евгений" + silTag;
                sKseniya.Text = "Silero 48k (оффлайн): Ксения" + silTag;
                sXenia.Text = "Silero 48k (оффлайн): Ксюша" + silTag;
                sBaya.Text = "Silero 48k (оффлайн): Байя" + silTag;

                mPiperDenis.Text = "Piper (оффлайн): Денис" + (IsPiperVoiceInstalled("denis") ? "" : " [Скачать]");
                mPiperRuslan.Text = "Piper (оффлайн): Руслан" + (IsPiperVoiceInstalled("ruslan") ? "" : " [Скачать]");
                mPiperDmitri.Text = "Piper (оффлайн): Дмитрий" + (IsPiperVoiceInstalled("dmitri") ? "" : " [Скачать]");
                mPiperIrina.Text = "Piper (оффлайн): Ирина" + (IsPiperVoiceInstalled("irina") ? "" : " [Скачать]");

                gPuck.Checked = (eng == "gemini" && gVoice == "Puck");
                gCharon.Checked = (eng == "gemini" && gVoice == "Charon");
                gFenrir.Checked = (eng == "gemini" && gVoice == "Fenrir");
                gKore.Checked = (eng == "gemini" && gVoice == "Kore");
                gAoede.Checked = (eng == "gemini" && gVoice == "Aoede");

                orFemCalm.Checked = (eng == "openrouter" && orVoice == "2a1036d645634680b3cc69aeeb60375b");
                orFemClear.Checked = (eng == "openrouter" && orVoice == "c2805221e4b544458014d610f82b5aa5");
                orFemYoung.Checked = (eng == "openrouter" && orVoice == "d567e990d9ad433892ed15ecfd70ce54");
                orMalePro.Checked = (eng == "openrouter" && orVoice == "7312c38557eb4fb384e3874e8e9cea67");
                orMaleAnalyst.Checked = (eng == "openrouter" && orVoice == "868377a7b08f4c0d9acf8c9f059571aa");
                orMaleCasual.Checked = (eng == "openrouter" && orVoice == "6ada82e315e648b6a30a2e2210844cbf");

                mEdgeDmitry.Checked = (eng == "edge" && eVoice == "ru-RU-DmitryNeural");
                mEdgeSvetlana.Checked = (eng == "edge" && eVoice == "ru-RU-SvetlanaNeural");
                mEdgeEmma.Checked = (eng == "edge" && eVoice == "en-US-EmmaMultilingualNeural");
                mGtts.Checked = (eng == "gtts");

                sAidar.Checked = (eng == "silero" && sVoice == "aidar");
                sEugene.Checked = (eng == "silero" && sVoice == "eugene");
                sKseniya.Checked = (eng == "silero" && sVoice == "kseniya");
                sXenia.Checked = (eng == "silero" && sVoice == "xenia");
                sBaya.Checked = (eng == "silero" && sVoice == "baya");

                mPiperDenis.Checked = (eng == "piper" && pModel.Contains("denis"));
                mPiperRuslan.Checked = (eng == "piper" && pModel.Contains("ruslan"));
                mPiperDmitri.Checked = (eng == "piper" && pModel.Contains("dmitri"));
                mPiperIrina.Checked = (eng == "piper" && pModel.Contains("irina"));

                mSpeedSlow.Checked = (rate == "-10%");
                mSpeedNorm.Checked = (rate == "+0%");
                mSpeedFast.Checked = (rate == "+10%");
                mSpeedTurbo.Checked = (rate == "+20%");
            };
        }

        private void AttachDrag(Control c)
        {
            c.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    isDragging = true;
                    dragStart = new Point(e.X, e.Y);
                }
            };
            c.MouseMove += (s, e) =>
            {
                if (isDragging)
                {
                    Point p = this.PointToScreen(new Point(e.X, e.Y));
                    this.Location = new Point(p.X - dragStart.X, p.Y - dragStart.Y);
                }
            };
            c.MouseUp += (s, e) => { isDragging = false; };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (GraphicsPath path = IconButton.RoundedRect(new Rectangle(0, 0, this.Width - 1, this.Height - 1), 14))
            using (Pen p = new Pen(Color.FromArgb(52, 59, 74), 1.2f))
            {
                g.DrawPath(p, path);
            }

            using (SolidBrush br = new SolidBrush(Color.FromArgb(68, 76, 94)))
            using (GraphicsPath grip = IconButton.RoundedRect(new Rectangle(15, 8, 16, 4), 2))
            {
                g.FillPath(br, grip);
            }

            string eng = GetConfigString("engine", "gtts").ToLower();
            Color dotColor = Color.FromArgb(167, 139, 250); // Purple = Silero
            if (eng == "gemini") dotColor = Color.FromArgb(245, 158, 11); // Amber = Gemini
            else if (eng == "openrouter") dotColor = Color.FromArgb(6, 182, 212); // Cyan = OpenRouter
            else if (eng == "edge" || eng == "gtts") dotColor = Color.FromArgb(59, 130, 246); // Blue = Edge/gTTS
            else if (eng == "piper") dotColor = Color.FromArgb(16, 185, 129); // Green = Piper

            using (SolidBrush dbr = new SolidBrush(dotColor))
            {
                g.FillEllipse(dbr, this.Width / 2 - 3, 211, 6, 6);
            }
        }

        private bool IsSpeakerRunning()
        {
            try
            {
                if (!File.Exists(AppPaths.PidPath)) return false;
                string raw = File.ReadAllText(AppPaths.PidPath, Encoding.UTF8).Trim();
                int pid;
                if (!int.TryParse(raw, out pid) || pid <= 0) return false;
                Process proc = Process.GetProcessById(pid);
                return !proc.HasExited;
            }
            catch
            {
                return false;
            }
        }

        private bool IsAutoEnabled()
        {
            try
            {
                if (!File.Exists(AppPaths.ConfigPath)) return true;
                string json = File.ReadAllText(AppPaths.ConfigPath, Encoding.UTF8);
                Match m = Regex.Match(json, "\"enabled\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
                if (m.Success) return m.Groups[1].Value.ToLower() == "true";
            }
            catch { }
            return true;
        }

        public string GetConfigString(string key, string defVal)
        {
            try
            {
                if (!File.Exists(AppPaths.ConfigPath)) return defVal;
                string json = File.ReadAllText(AppPaths.ConfigPath, Encoding.UTF8);
                Match m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                if (m.Success) return m.Groups[1].Value;
            }
            catch { }
            return defVal;
        }

        public void SetConfigString(string key, string val)
        {
            try
            {
                EnsureDefaultConfigAndScripts();
                if (File.Exists(AppPaths.ConfigPath))
                {
                    string json = File.ReadAllText(AppPaths.ConfigPath, Encoding.UTF8);
                    string pattern = "(\"" + key + "\"\\s*:\\s*\")([^\"]*)(\")";
                    string updated;
                    if (Regex.IsMatch(json, pattern, RegexOptions.IgnoreCase))
                    {
                        updated = Regex.Replace(json, pattern, "${1}" + val + "${3}", RegexOptions.IgnoreCase);
                    }
                    else
                    {
                        int lastBrace = json.LastIndexOf('}');
                        if (lastBrace > 0)
                        {
                            string before = json.Substring(0, lastBrace).TrimEnd();
                            string comma = before.EndsWith("{") ? "" : ",";
                            updated = before + comma + "\n  \"" + key + "\": \"" + val + "\"\n}\n";
                        }
                        else
                        {
                            updated = json;
                        }
                    }
                    File.WriteAllText(AppPaths.ConfigPath, updated, new UTF8Encoding(false));
                }
                RefreshUiState();
                this.Invalidate();
            }
            catch { }
        }

        public void SetConfigNumber(string key, string numLiteral)
        {
            try
            {
                EnsureDefaultConfigAndScripts();
                if (File.Exists(AppPaths.ConfigPath))
                {
                    string json = File.ReadAllText(AppPaths.ConfigPath, Encoding.UTF8);
                    string updated = Regex.Replace(
                        json,
                        "(\"" + key + "\"\\s*:\\s*)([0-9.]+)",
                        "${1}" + numLiteral,
                        RegexOptions.IgnoreCase
                    );
                    File.WriteAllText(AppPaths.ConfigPath, updated, new UTF8Encoding(false));
                }
                RefreshUiState();
            }
            catch { }
        }

        private void ToggleAuto()
        {
            try
            {
                EnsureDefaultConfigAndScripts();
                bool cur = IsAutoEnabled();
                bool next = !cur;
                if (File.Exists(AppPaths.ConfigPath))
                {
                    string json = File.ReadAllText(AppPaths.ConfigPath, Encoding.UTF8);
                    string updated = Regex.Replace(
                        json,
                        "(\"enabled\"\\s*:\\s*)(true|false)",
                        "${1}" + (next ? "true" : "false"),
                        RegexOptions.IgnoreCase
                    );
                    File.WriteAllText(AppPaths.ConfigPath, updated, new UTF8Encoding(false));
                }
                RefreshUiState();
            }
            catch { }
        }

        private void OnPlayPause()
        {
            bool running = IsSpeakerRunning();
            bool paused = File.Exists(AppPaths.PauseFlag);

            if (running)
            {
                try
                {
                    if (paused)
                        File.Delete(AppPaths.PauseFlag);
                    else
                        File.WriteAllText(AppPaths.PauseFlag, "1", Encoding.UTF8);
                }
                catch { }
            }
            else
            {
                StartSpeaker("--replay");
            }
            RefreshUiState();
        }

        public void OnResume()
        {
            OnStop();
            StartSpeaker("--resume");
            RefreshUiState();
        }

        public void OnStop()
        {
            try
            {
                if (File.Exists(AppPaths.PauseFlag)) File.Delete(AppPaths.PauseFlag);
                if (File.Exists(AppPaths.PidPath))
                {
                    string raw = File.ReadAllText(AppPaths.PidPath, Encoding.UTF8).Trim();
                    int pid;
                    if (int.TryParse(raw, out pid) && pid > 0)
                    {
                        try
                        {
                            Process proc = Process.GetProcessById(pid);
                            proc.Kill();
                        }
                        catch { }
                    }
                    File.Delete(AppPaths.PidPath);
                }
            }
            catch { }
            RefreshUiState();
        }

        public void OnRestart()
        {
            OnStop();
            StartSpeaker("--replay");
            RefreshUiState();
        }

        private void StartSpeaker(string modeArg)
        {
            try
            {
                if (!File.Exists(AppPaths.VenvPython))
                {
                    OpenSetupDialog();
                    if (!File.Exists(AppPaths.VenvPython)) return;
                }
                EnsureDefaultConfigAndScripts();
                if (File.Exists(AppPaths.PauseFlag)) File.Delete(AppPaths.PauseFlag);

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = AppPaths.VenvPython;
                psi.Arguments = "\"" + AppPaths.SpeakScript + "\" " + modeArg;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                Process.Start(psi);
            }
            catch { }
        }

        private void RefreshUiState()
        {
            bool autoOn = IsAutoEnabled();
            bool running = IsSpeakerRunning();
            bool paused = File.Exists(AppPaths.PauseFlag);

            if (btnAuto.IsActive != autoOn)
            {
                btnAuto.IsActive = autoOn;
                btnAuto.Invalidate();
            }

            if (btnPlay.IsActive != running || btnPlay.IsPaused != paused)
            {
                btnPlay.IsActive = running;
                btnPlay.IsPaused = paused;
                btnPlay.Invalidate();
            }
        }

        [STAThread]
        public static void Main()
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
