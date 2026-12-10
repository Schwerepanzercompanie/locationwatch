using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LocationWatch
{
    public class MainForm : Form
    {
        private static readonly Color ColorBg = Color.FromArgb(22, 24, 29);
        private static readonly Color ColorPanel = Color.FromArgb(28, 31, 39);
        private static readonly Color ColorPanel2 = Color.FromArgb(18, 20, 26);
        private static readonly Color ColorBorder = Color.FromArgb(44, 49, 60);
        private static readonly Color ColorText = Color.FromArgb(230, 234, 242);
        private static readonly Color ColorMuted = Color.FromArgb(138, 147, 166);
        private static readonly Color ColorAccent = Color.FromArgb(76, 141, 255);

        private readonly Font fontBase = new Font("Segoe UI", 9.5f);
        private readonly Font fontSmall = new Font("Segoe UI", 8.5f);
        private readonly Font fontVerdict = new Font("Segoe UI Semibold", 24f, FontStyle.Bold);

        private Panel header;
        private Panel lampPanel;
        private Panel progressPanel;
        private Panel statusPanel;
        private Panel listHeader;

        private Label lblVerdict;
        private Label lblSummary;
        private Label lblProgress;
        private Label lblDetails;
        private Label lblStatus;
        private Label hdrLevel;
        private Label hdrProblem;

        private Button btnScan;
        private Button btnWatch;
        private Button btnFolder;
        private Panel netPanel;
        private Label lblNetText;
        private ToolTip toolTip;

        private SplitContainer split;
        private ListView list;
        private RichTextBox detailBox;
        private Panel captionBar;
        private Button btnTabProblems;
        private Button btnTabInfo;
        private Button btnTabEvents;
        private Panel detailBar;
        private Button btnCopy;
        private Label lblActionUrl;
        private Button btnUpdates;

        private UpdateInfo pendingUpdate;
        private bool updateChecking;
        private AppSettings settings;

        private NotifyIcon notify;
        private ContextMenuStrip menu;
        private readonly Dictionary<string, Icon> solidIcons = new Dictionary<string, Icon>();
        private Icon arcIcon;

        private readonly bool startAutoScan;
        private readonly bool startMinimized;
        private readonly string screenshotPath;
        private readonly int autoCloseSec;
        private readonly string tracePath;
        private readonly bool startWatch;

        private System.Windows.Forms.Timer screenshotTimer;

        private bool scanning;
        private bool screenshotTaken;
        private bool monitoring;
        private int progressValue;
        private string verdict = "gray";
        private ScanResult lastResult;
        private System.Windows.Forms.Timer closeTimer;

        private Watcher watcher;
        private System.Windows.Forms.Timer watchTimer;
        private readonly Queue<WatchEvent> watchQueue = new Queue<WatchEvent>();
        private readonly object watchLock = new object();
        private int monitorCount;
        private DateTime lastBalloon = DateTime.MinValue;

        private bool networkEnabled;
        private string netDetails;
        private bool netFailed;
        private bool egressChecking;
        private DateTime lastEgressAttempt = DateTime.MinValue;
        private readonly string demoDetails;
        private readonly int selectIndex;
        private readonly int tabIndex;
        private readonly bool autoUpdate;

        private readonly List<Finding> findingsCache = new List<Finding>();
        private readonly List<Finding> infoCache = new List<Finding>();
        private readonly List<WatchEvent> eventsCache = new List<WatchEvent>();
        private readonly List<DetailLink> detailLinks = new List<DetailLink>();
        private int activeTab;
        private DateTime? egressAt;
        private DateTime? netCheckedAt;
        private Icon windowIcon;
        private System.Windows.Forms.Timer netTimer;
        private readonly Font fontSmallBold = new Font("Segoe UI Semibold", 8.5f, FontStyle.Bold);

        private class DetailLink
        {
            public int Start;
            public int Length;
            public string Url;
        }

        public const string AppVersion = "1.3.1";
        private float scale = 1f;

        private int S(int value)
        {
            return (int)Math.Round(value * scale);
        }

        public MainForm(bool autoScan, bool minimized, string screenshot, int autoClose, bool network, string trace, bool watch, string demo, int select, int tab, bool autoUpdateFlag)
        {
            startAutoScan = autoScan;
            startMinimized = minimized;
            screenshotPath = screenshot;
            autoCloseSec = autoClose;
            networkEnabled = network || !string.IsNullOrEmpty(demo);
            tracePath = trace;
            startWatch = watch;
            demoDetails = demo;
            selectIndex = select;
            tabIndex = tab;
            autoUpdate = autoUpdateFlag;

            Trace("ctor start");

            AutoScaleMode = AutoScaleMode.None;

            IntPtr probe = Handle;
            using (Graphics g = CreateGraphics())
            {
                scale = g.DpiX / 96f;
            }
            if (scale <= 0) scale = 1f;
            Trace("scale=" + scale);

            DoubleBuffered = true;
            BuildUi();
            BuildTray();

            Trace("UI built");

            if (startMinimized)
            {
                WindowState = FormWindowState.Minimized;
                ShowInTaskbar = false;
            }
        }

        private void Trace(string message)
        {
            if (string.IsNullOrEmpty(tracePath)) return;

            try
            {
                System.IO.File.AppendAllText(tracePath,
                    DateTime.Now.ToString("HH:mm:ss.fff") + " " + message + Environment.NewLine);
            }
            catch { }
        }

        // ------------------------------------------------------------------
        // Интерфейс
        // ------------------------------------------------------------------

        private void BuildUi()
        {
            Text = "LocationWatch " + AppVersion;
            Size = new Size(S(980), S(720));
            MinimumSize = new Size(S(820), S(600));
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = ColorBg;
            ForeColor = ColorText;
            Font = fontBase;
            Icon = GetSolidIcon("gray", false);

            header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = S(226);
            header.BackColor = ColorPanel;

            lampPanel = new Panel();
            lampPanel.Location = new Point(S(32), S(22));
            lampPanel.Size = new Size(S(124), S(182));
            lampPanel.BackColor = ColorPanel;
            lampPanel.Paint += LampPanel_Paint;
            header.Controls.Add(lampPanel);

            lblVerdict = new Label();
            lblVerdict.Location = new Point(S(182), S(26));
            lblVerdict.Size = new Size(S(520), S(44));
            lblVerdict.Font = fontVerdict;
            lblVerdict.ForeColor = ColorMuted;
            lblVerdict.Text = "Сканирование не запускалось";
            lblVerdict.AutoEllipsis = true;
            header.Controls.Add(lblVerdict);

            lblSummary = new Label();
            lblSummary.Location = new Point(S(184), S(74));
            lblSummary.Size = new Size(S(540), S(44));
            lblSummary.Font = fontBase;
            lblSummary.ForeColor = ColorMuted;
            lblSummary.Text = "Нажмите «Сканировать», чтобы проверить настройки Windows и браузеров.";
            header.Controls.Add(lblSummary);

            progressPanel = new Panel();
            progressPanel.Location = new Point(S(184), S(128));
            progressPanel.Size = new Size(S(360), S(10));
            progressPanel.BackColor = ColorPanel2;
            progressPanel.Paint += ProgressPanel_Paint;
            header.Controls.Add(progressPanel);

            lblProgress = new Label();
            lblProgress.Location = new Point(S(184), S(144));
            lblProgress.Size = new Size(S(360), S(20));
            lblProgress.Font = fontSmall;
            lblProgress.ForeColor = ColorMuted;
            lblProgress.Text = "Готов к сканированию";
            header.Controls.Add(lblProgress);

            btnScan = new Button();
            btnScan.Text = "Сканировать";
            btnScan.Location = new Point(S(560), S(120));
            btnScan.Size = new Size(S(130), S(44));
            btnScan.FlatStyle = FlatStyle.Flat;
            btnScan.BackColor = ColorAccent;
            btnScan.ForeColor = Color.White;
            btnScan.Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold);
            btnScan.FlatAppearance.BorderSize = 0;
            btnScan.Cursor = Cursors.Hand;
            btnScan.Click += delegate { StartScan(); };
            header.Controls.Add(btnScan);

            btnWatch = new Button();
            btnWatch.Text = "Следить";
            btnWatch.Location = new Point(S(700), S(120));
            btnWatch.Size = new Size(S(120), S(44));
            btnWatch.FlatStyle = FlatStyle.Flat;
            btnWatch.BackColor = ColorPanel2;
            btnWatch.ForeColor = ColorText;
            btnWatch.FlatAppearance.BorderColor = ColorBorder;
            btnWatch.FlatAppearance.BorderSize = 1;
            btnWatch.Cursor = Cursors.Hand;
            btnWatch.Click += delegate { ToggleWatch(); };
            header.Controls.Add(btnWatch);

            btnFolder = new Button();
            btnFolder.Text = "Журнал";
            btnFolder.Location = new Point(S(830), S(120));
            btnFolder.Size = new Size(S(110), S(44));
            btnFolder.FlatStyle = FlatStyle.Flat;
            btnFolder.BackColor = ColorPanel2;
            btnFolder.ForeColor = ColorText;
            btnFolder.FlatAppearance.BorderColor = ColorBorder;
            btnFolder.FlatAppearance.BorderSize = 1;
            btnFolder.Cursor = Cursors.Hand;
            btnFolder.Click += delegate { ShowJournal(); };
            header.Controls.Add(btnFolder);

            netPanel = new Panel();
            netPanel.Location = new Point(S(184), S(168));
            netPanel.Size = new Size(S(730), S(28));
            netPanel.BackColor = ColorPanel;
            netPanel.Cursor = Cursors.Hand;
            netPanel.Paint += NetworkPanel_Paint;
            netPanel.Click += delegate { ToggleNetwork(); };
            header.Controls.Add(netPanel);

            lblNetText = new Label();
            lblNetText.Location = new Point(S(46), S(5));
            lblNetText.Size = new Size(S(676), S(20));
            lblNetText.Font = fontBase;
            lblNetText.ForeColor = ColorMuted;
            lblNetText.AutoEllipsis = true;
            lblNetText.Cursor = Cursors.Hand;
            lblNetText.Click += delegate { ToggleNetwork(); };
            netPanel.Controls.Add(lblNetText);

            toolTip = new ToolTip();
            string hint = "Один HTTPS-запрос к ipinfo.io при сканировании. Возвращает IP, город, страну и провайдера — " +
                          "именно это видит любой сайт без всяких разрешений. Без галочки приложение в сеть не ходит.";
            toolTip.SetToolTip(netPanel, hint);
            toolTip.SetToolTip(lblNetText, hint);

            UpdateNetworkText();

            split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Vertical;
            split.SplitterWidth = 8;
            split.BackColor = ColorBg;
            split.Panel1.BackColor = ColorBg;
            split.Panel2.BackColor = ColorBg;
            split.Panel1.Padding = new Padding(S(24), S(12), S(0), S(8));
            split.Panel2.Padding = new Padding(S(8), S(12), S(24), S(8));

            list = new ListView();
            list.Dock = DockStyle.Fill;
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.BorderStyle = BorderStyle.None;
            list.BackColor = ColorPanel2;
            list.ForeColor = ColorText;
            list.HeaderStyle = ColumnHeaderStyle.None;
            list.MultiSelect = false;
            list.Font = fontBase;
            list.OwnerDraw = true;
            list.Columns.Add("Уровень", S(96));
            list.Columns.Add("Проблема", S(430));
            list.DrawColumnHeader += delegate { };
            list.DrawItem += delegate { };
            list.DrawSubItem += List_DrawSubItem;
            list.SelectedIndexChanged += List_SelectedIndexChanged;
            split.Panel1.Controls.Add(list);

            listHeader = new Panel();
            listHeader.Dock = DockStyle.Top;
            listHeader.Height = S(28);
            listHeader.BackColor = ColorPanel;
            listHeader.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen pen = new Pen(ColorBorder, 1f))
                {
                    e.Graphics.DrawLine(pen, 0, listHeader.Height - 1, listHeader.Width, listHeader.Height - 1);
                }
            };

            hdrLevel = new Label();
            hdrLevel.Text = "УРОВЕНЬ";
            hdrLevel.Location = new Point(S(10), S(8));
            hdrLevel.Size = new Size(S(88), S(16));
            hdrLevel.Font = fontSmall;
            hdrLevel.ForeColor = ColorMuted;
            listHeader.Controls.Add(hdrLevel);

            hdrProblem = new Label();
            hdrProblem.Text = "ПРОБЛЕМА";
            hdrProblem.Location = new Point(S(106), S(8));
            hdrProblem.Size = new Size(S(300), S(16));
            hdrProblem.Font = fontSmall;
            hdrProblem.ForeColor = ColorMuted;
            listHeader.Controls.Add(hdrProblem);

            split.Panel1.Controls.Add(listHeader);

            captionBar = new Panel();
            captionBar.Dock = DockStyle.Top;
            captionBar.Height = S(34);
            captionBar.BackColor = ColorBg;

            btnTabProblems = new Button();
            btnTabProblems.Text = "ПРОБЛЕМЫ";
            btnTabProblems.Location = new Point(0, S(2));
            btnTabProblems.Size = new Size(S(160), S(30));
            btnTabProblems.FlatStyle = FlatStyle.Flat;
            btnTabProblems.FlatAppearance.BorderSize = 0;
            btnTabProblems.BackColor = ColorBg;
            btnTabProblems.ForeColor = ColorMuted;
            btnTabProblems.Cursor = Cursors.Hand;
            btnTabProblems.TextAlign = ContentAlignment.MiddleLeft;
            btnTabProblems.Click += delegate { ShowTab(0); };
            captionBar.Controls.Add(btnTabProblems);

            btnTabEvents = new Button();
            btnTabEvents.Text = "СОБЫТИЯ";
            btnTabEvents.Location = new Point(S(328), S(2));
            btnTabEvents.Size = new Size(S(170), S(30));
            btnTabEvents.FlatStyle = FlatStyle.Flat;
            btnTabEvents.FlatAppearance.BorderSize = 0;
            btnTabEvents.BackColor = ColorBg;
            btnTabEvents.ForeColor = ColorMuted;
            btnTabEvents.Cursor = Cursors.Hand;
            btnTabEvents.TextAlign = ContentAlignment.MiddleLeft;
            btnTabEvents.Click += delegate { ShowTab(2); };
            captionBar.Controls.Add(btnTabEvents);

            btnTabInfo = new Button();
            btnTabInfo.Text = "СПРАВКА";
            btnTabInfo.Location = new Point(S(166), S(2));
            btnTabInfo.Size = new Size(S(156), S(30));
            btnTabInfo.FlatStyle = FlatStyle.Flat;
            btnTabInfo.FlatAppearance.BorderSize = 0;
            btnTabInfo.BackColor = ColorBg;
            btnTabInfo.ForeColor = ColorMuted;
            btnTabInfo.Cursor = Cursors.Hand;
            btnTabInfo.TextAlign = ContentAlignment.MiddleLeft;
            btnTabInfo.Click += delegate { ShowTab(1); };
            captionBar.Controls.Add(btnTabInfo);

            split.Panel1.Controls.Add(captionBar);

            detailBox = new RichTextBox();
            detailBox.Dock = DockStyle.Fill;
            detailBox.ReadOnly = true;
            detailBox.BorderStyle = BorderStyle.None;
            detailBox.BackColor = ColorPanel2;
            detailBox.ForeColor = ColorText;
            detailBox.Font = fontBase;
            detailBox.ScrollBars = RichTextBoxScrollBars.Vertical;
            detailBox.WordWrap = true;
            detailBox.DetectUrls = false;
            detailBox.Text = "Выберите строку слева, чтобы увидеть подробности и рекомендацию.";
            detailBox.MouseDown += DetailBox_MouseDown;
            split.Panel2.Controls.Add(detailBox);

            lblDetails = new Label();
            lblDetails.Text = "ПОДРОБНОСТИ";
            lblDetails.Dock = DockStyle.Top;
            lblDetails.Height = S(26);
            lblDetails.Font = fontSmall;
            lblDetails.ForeColor = ColorMuted;
            split.Panel2.Controls.Add(lblDetails);

            detailBar = new Panel();
            detailBar.Dock = DockStyle.Bottom;
            detailBar.Height = S(36);
            detailBar.BackColor = ColorPanel;
            detailBar.Visible = false;

            btnCopy = new Button();
            btnCopy.Location = new Point(S(2), S(3));
            btnCopy.Size = new Size(S(30), S(30));
            btnCopy.FlatStyle = FlatStyle.Flat;
            btnCopy.FlatAppearance.BorderSize = 0;
            btnCopy.BackColor = ColorPanel;
            btnCopy.Cursor = Cursors.Hand;
            btnCopy.Image = IconFactory.CopyGlyph(S(16), ColorText);
            btnCopy.Click += delegate { CopyCurrentUrl(); };
            detailBar.Controls.Add(btnCopy);

            lblActionUrl = new Label();
            lblActionUrl.Location = new Point(S(38), S(9));
            lblActionUrl.Size = new Size(S(300), S(20));
            lblActionUrl.ForeColor = ColorAccent;
            lblActionUrl.Cursor = Cursors.Hand;
            lblActionUrl.AutoEllipsis = true;
            lblActionUrl.Click += delegate { CopyCurrentUrl(); };
            detailBar.Controls.Add(lblActionUrl);

            split.Panel2.Controls.Add(detailBar);

            statusPanel = new Panel();
            statusPanel.Dock = DockStyle.Bottom;
            statusPanel.Height = S(34);
            statusPanel.BackColor = ColorPanel;

            lblStatus = new Label();
            lblStatus.Dock = DockStyle.Fill;
            lblStatus.Padding = new Padding(S(24), S(0), S(0), S(0));
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.Font = fontSmall;
            lblStatus.ForeColor = ColorMuted;
            lblStatus.Text = "Готово к работе";
            statusPanel.Controls.Add(lblStatus);

            btnUpdates = new Button();
            btnUpdates.Text = "Обновления";
            btnUpdates.Dock = DockStyle.Right;
            btnUpdates.Width = S(130);
            btnUpdates.FlatStyle = FlatStyle.Flat;
            btnUpdates.BackColor = ColorPanel;
            btnUpdates.ForeColor = ColorMuted;
            btnUpdates.FlatAppearance.BorderSize = 0;
            btnUpdates.Cursor = Cursors.Hand;
            btnUpdates.Click += delegate { CheckForUpdates(true); };
            statusPanel.Controls.Add(btnUpdates);

            Controls.Add(split);
            Controls.Add(header);
            Controls.Add(statusPanel);

            Shown += MainForm_Shown;
            FormClosing += MainForm_FormClosing;
            Resize += MainForm_Resize;
        }

        // ------------------------------------------------------------------
        // Отрисовка
        // ------------------------------------------------------------------

        private static GraphicsPath RoundedRect(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = radius * 2;

            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();

            return path;
        }

        private void LampPanel_Paint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float k = lampPanel.Width / 124f;
            if (k <= 0) k = 1f;

            RectangleF housing = new RectangleF(0, 0, 124 * k, 182 * k);
            using (GraphicsPath path = RoundedRect(housing, 22 * k))
            {
                using (SolidBrush brush = new SolidBrush(ColorPanel2)) g.FillPath(brush, path);
                using (Pen pen = new Pen(ColorBorder, 1f)) g.DrawPath(pen, path);
            }

            // Кольцо вокруг светофора = режим слежения активен
            if (monitoring)
            {
                Color ringColor = verdict == "gray" ? Color.FromArgb(76, 141, 255) : IconFactory.VerdictColor(verdict);
                RectangleF ringRect = new RectangleF(1.5f * k, 1.5f * k, 121 * k, 179 * k);

                using (GraphicsPath ringPath = RoundedRect(ringRect, 20 * k))
                using (Pen ring = new Pen(ringColor, 2.5f * k))
                {
                    g.DrawPath(ring, ringPath);
                }
            }

            string[] names = new string[] { "red", "yellow", "green" };            Color[] colors = new Color[]
            {
                Color.FromArgb(229, 84, 75),
                Color.FromArgb(232, 179, 58),
                Color.FromArgb(53, 199, 119)
            };
            int[] positions = new int[] { 30, 88, 146 };

            float cx = 62f * k;
            float radius = 26f * k;

            for (int i = 0; i < 3; i++)
            {
                bool active = verdict == names[i];
                float cy = positions[i] * k;

                if (active)
                {
                    using (SolidBrush glow = new SolidBrush(Color.FromArgb(46, colors[i]))) g.FillEllipse(glow, cx - 40 * k, cy - 40 * k, 80 * k, 80 * k);
                    using (SolidBrush on = new SolidBrush(colors[i])) g.FillEllipse(on, cx - radius, cy - radius, radius * 2, radius * 2);
                    using (SolidBrush hl = new SolidBrush(Color.FromArgb(70, 255, 255, 255))) g.FillEllipse(hl, cx - 16 * k, cy - 19 * k, 20 * k, 14 * k);
                }
                else
                {
                    using (SolidBrush off = new SolidBrush(Color.FromArgb(255, 34, 38, 47))) g.FillEllipse(off, cx - radius, cy - radius, radius * 2, radius * 2);
                    using (Pen ring = new Pen(Color.FromArgb(60, colors[i]), 1.5f)) g.DrawEllipse(ring, cx - radius, cy - radius, radius * 2, radius * 2);
                }
            }
        }

        private void ProgressPanel_Paint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float height = progressPanel.Height;
            RectangleF track = new RectangleF(0, 0, progressPanel.Width, height);

            using (GraphicsPath path = RoundedRect(track, height / 2))
            {
                using (SolidBrush bg = new SolidBrush(ColorPanel2)) g.FillPath(bg, path);
            }

            int percent = Math.Max(0, Math.Min(100, progressValue));
            if (percent <= 0) return;

            float width = Math.Max(height, progressPanel.Width * percent / 100f);
            RectangleF fill = new RectangleF(0, 0, width, height);

            using (GraphicsPath path = RoundedRect(fill, height / 2))
            {
                using (SolidBrush brush = new SolidBrush(ColorAccent)) g.FillPath(brush, path);
            }
        }

        private void List_DrawSubItem(object sender, DrawListViewSubItemEventArgs e)
        {
            ListViewItem item = e.Item;

            Finding finding = item.Tag as Finding;
            WatchEvent watchEvent = item.Tag as WatchEvent;

            Severity severity = Severity.Info;
            if (finding != null) severity = finding.Severity;
            else if (watchEvent != null) severity = watchEvent.Severity;

            bool isCritical = severity == Severity.Critical;

            Color rowColor = ColorPanel2;
            if (item.Selected) rowColor = Color.FromArgb(38, 52, 82);
            else if (isCritical) rowColor = Color.FromArgb(34, 24, 26);

            using (SolidBrush bg = new SolidBrush(rowColor)) e.Graphics.FillRectangle(bg, e.Bounds);

            Color textColor = Color.FromArgb(200, 206, 220);
            if (severity == Severity.Critical) textColor = Color.FromArgb(229, 84, 75);
            else if (severity == Severity.Warning) textColor = Color.FromArgb(232, 179, 58);

            int pad = e.ColumnIndex == 0 ? S(10) : S(8);
            Rectangle textRect = new Rectangle(e.Bounds.X + pad, e.Bounds.Y, e.Bounds.Width - pad - 6, e.Bounds.Height);
            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, list.Font, textRect, textColor, flags);
        }

        private void List_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (list.SelectedItems.Count == 0) return;

            WatchEvent watchEvent = list.SelectedItems[0].Tag as WatchEvent;
            if (watchEvent != null)
            {
                string eventLevel;
                if (watchEvent.Severity == Severity.Critical) eventLevel = "КРИТИЧНО";
                else if (watchEvent.Severity == Severity.Warning) eventLevel = "ВНИМАНИЕ";
                else eventLevel = "СОБЫТИЕ";

                SetDetailText(eventLevel + " · " + watchEvent.Time.ToString("HH:mm:ss") + Environment.NewLine + Environment.NewLine +
                              watchEvent.Message + Environment.NewLine + Environment.NewLine +
                              "Тип: " + watchEvent.Type);
                return;
            }

            Finding finding = list.SelectedItems[0].Tag as Finding;
            if (finding == null) return;

            string level;
            if (finding.Severity == Severity.Critical) level = "КРИТИЧНО";
            else if (finding.Severity == Severity.Warning) level = "ВНИМАНИЕ";
            else level = "СПРАВКА";

            SetDetailText(level + " · " + finding.Category.ToUpperInvariant() + Environment.NewLine + Environment.NewLine +
                          finding.Title + Environment.NewLine + Environment.NewLine +
                          finding.Detail + Environment.NewLine + Environment.NewLine +
                          "Что сделать:" + Environment.NewLine + finding.Fix);
        }

        // ------------------------------------------------------------------
        // Текст подробностей: ссылки подсвечиваются и копируются по щелчку
        // ------------------------------------------------------------------

        private void SetDetailText(string text)
        {
            detailLinks.Clear();

            detailBox.Clear();
            detailBox.SelectionStart = 0;
            detailBox.SelectionLength = 0;
            detailBox.SelectionColor = ColorText;
            detailBox.AppendText(text);

            MatchCollection matches = Regex.Matches(text, "(?:chrome|edge|brave|vivaldi|browser)://[^\\s»]+");
            foreach (Match match in matches)
            {
                detailBox.Select(match.Index, match.Length);
                detailBox.SelectionColor = ColorAccent;

                DetailLink link = new DetailLink();
                link.Start = match.Index;
                link.Length = match.Length;
                link.Url = match.Value;
                detailLinks.Add(link);
            }

            detailBox.Select(0, 0);

            if (detailLinks.Count > 0)
            {
                lblActionUrl.Text = detailLinks[0].Url;
                detailBar.Visible = true;
            }
            else
            {
                detailBar.Visible = false;
            }
        }

        private void DetailBox_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;

            int index = detailBox.GetCharIndexFromPosition(e.Location);

            foreach (DetailLink link in detailLinks)
            {
                if (index >= link.Start && index < link.Start + link.Length)
                {
                    CopyUrl(link.Url);
                    return;
                }
            }
        }

        private void CopyCurrentUrl()
        {
            if (detailLinks.Count == 0) return;
            CopyUrl(detailLinks[0].Url);
        }

        private void CopyUrl(string url)
        {
            try
            {
                Clipboard.SetText(url);
                lblStatus.Text = "Адрес скопирован: " + url;
                Journal.Write("Адрес скопирован: " + url);
            }
            catch (Exception ex)
            {
                lblStatus.Text = "Не удалось скопировать адрес: " + ex.Message;
            }
        }

        // ------------------------------------------------------------------
        // Закладки: проблемы сканирования / события мониторинга
        // ------------------------------------------------------------------

        private void ShowTab(int tab)
        {
            activeTab = tab;
            RefreshList();
        }

        private void UpdateTabs()
        {
            btnTabProblems.Text = string.Format("ПРОБЛЕМЫ ({0})", findingsCache.Count);
            btnTabInfo.Text = string.Format("СПРАВКА ({0})", infoCache.Count);
            btnTabEvents.Text = string.Format("СОБЫТИЯ ({0})", eventsCache.Count);

            btnTabProblems.ForeColor = activeTab == 0 ? ColorText : ColorMuted;
            btnTabInfo.ForeColor = activeTab == 1 ? ColorText : ColorMuted;
            btnTabEvents.ForeColor = activeTab == 2 ? ColorText : ColorMuted;

            btnTabProblems.Font = activeTab == 0 ? fontSmallBold : fontSmall;
            btnTabInfo.Font = activeTab == 1 ? fontSmallBold : fontSmall;
            btnTabEvents.Font = activeTab == 2 ? fontSmallBold : fontSmall;

            if (activeTab == 0)
            {
                hdrLevel.Text = "УРОВЕНЬ";
                hdrProblem.Text = "ПРОБЛЕМА";
            }
            else if (activeTab == 1)
            {
                hdrLevel.Text = "КАТЕГОРИЯ";
                hdrProblem.Text = "СПРАВКА";
            }
            else
            {
                hdrLevel.Text = "ВРЕМЯ";
                hdrProblem.Text = "СОБЫТИЕ";
            }
        }

        private void RefreshList()
        {
            list.BeginUpdate();
            list.Items.Clear();

            if (activeTab == 0)
            {
                foreach (Finding finding in findingsCache)
                {
                    ListViewItem item = new ListViewItem(finding.SeverityText);
                    item.SubItems.Add(finding.Title);
                    item.Tag = finding;
                    list.Items.Add(item);
                }
            }
            else if (activeTab == 1)
            {
                foreach (Finding finding in infoCache)
                {
                    ListViewItem item = new ListViewItem(finding.Category.ToUpperInvariant());
                    item.SubItems.Add(finding.Title);
                    item.Tag = finding;
                    list.Items.Add(item);
                }
            }
            else
            {
                foreach (WatchEvent watchEvent in eventsCache)
                {
                    ListViewItem item = new ListViewItem(watchEvent.Time.ToString("HH:mm:ss"));
                    item.SubItems.Add(watchEvent.Message);
                    item.Tag = watchEvent;
                    list.Items.Add(item);
                }
            }

            list.EndUpdate();

            if (list.Items.Count > 0)
            {
                list.Items[0].Selected = true;
                list.Select();
            }
            else
            {
                if (activeTab == 0 && lastResult == null)
                {
                    SetDetailText("Нажмите «Сканировать», чтобы проверить настройки Windows и браузеров.");
                }
                else if (activeTab == 0)
                {
                    SetDetailText("Проблем не найдено. Список пуст, светофор зелёный.");
                }
                else if (activeTab == 1)
                {
                    SetDetailText("Справочные сведения появятся после сканирования: регион, Wi-Fi сети, состояние сети, native-хосты.");
                }
                else
                {
                    SetDetailText("Событий пока нет. Включите мониторинг — сюда будут приходить изменения в разрешениях, браузерах и процессах.");
                }
            }

            UpdateTabs();
        }

        private static string RelativeTime(DateTime time)
        {
            TimeSpan delta = DateTime.Now - time;

            if (delta.TotalSeconds < 45) return "только что";
            if (delta.TotalMinutes < 60) return string.Format("{0} мин назад", (int)Math.Round(delta.TotalMinutes));
            if (delta.TotalHours < 24) return string.Format("{0} ч назад", (int)Math.Round(delta.TotalHours));

            return string.Format("{0} дн назад", (int)Math.Round(delta.TotalDays));
        }

        // ------------------------------------------------------------------
        // Сканирование
        // ------------------------------------------------------------------

        private void StartScan()
        {
            if (scanning) return;
            Trace("StartScan");

            scanning = true;
            progressValue = 0;
            verdict = "gray";
            lastResult = null;
            netDetails = null;
            netFailed = false;
            UpdateNetworkText();

            if (activeTab != 2)
            {
                list.Items.Clear();
                SetDetailText("Идёт сканирование...");
            }
            SetWindowIcon("gray");
            lblVerdict.Text = "Сканирование...";
            lblVerdict.ForeColor = ColorText;
            lblSummary.Text = "Проверяю службу Windows, разрешения приложений, браузеры и расширения.";
            lblProgress.Text = "Запуск сканирования...";
            lblStatus.Text = "Сканирование";
            btnScan.Enabled = false;

            LampPanel_Refresh();
            UpdateTray();

            Progress<ScanProgress> progress = new Progress<ScanProgress>(OnProgress);
            bool doNetwork = networkEnabled;

            Task.Run(() => Scanner.Run(progress, doNetwork))
                .ContinueWith(t =>
                {
                    if (t.IsFaulted && t.Exception != null)
                    {
                        OnScanFailed(t.Exception.GetBaseException().Message);
                    }
                    else
                    {
                        OnScanCompleted(t.Result);
                    }
                }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void OnProgress(ScanProgress progress)
        {
            Trace(string.Format("progress {0}% {1}", progress.Percent, progress.Message));

            progressValue = progress.Percent;
            lblProgress.Text = progress.Message;
            progressPanel.Invalidate();
            UpdateTray();
        }

        private void OnScanFailed(string message)
        {
            Trace("scan failed: " + message);

            scanning = false;
            verdict = "red";
            btnScan.Enabled = true;

            lblVerdict.Text = "Ошибка сканирования";
            lblVerdict.ForeColor = Color.FromArgb(229, 84, 75);
            lblSummary.Text = message;
            lblProgress.Text = "Сканирование прервано";

            if (networkEnabled)
            {
                netFailed = true;
                netCheckedAt = DateTime.Now;
                UpdateNetworkText();
            }

            SetWindowIcon("red");
            LampPanel_Refresh();
            UpdateTray();
        }

        private void OnScanCompleted(ScanResult result)
        {
            Trace("scan completed: " + result.Verdict);

            scanning = false;
            lastResult = result;
            verdict = result.Verdict;
            btnScan.Enabled = true;

            string title;
            if (result.Verdict == "green") title = "Всё чисто";
            else if (result.Verdict == "yellow") title = "Есть замечания";
            else title = "Есть проблемы";

            lblVerdict.Text = title;
            lblVerdict.ForeColor = IconFactory.VerdictColor(result.Verdict);

            lblSummary.Text = string.Format("Критичных: {0} · предупреждений: {1} · справочно: {2}",
                result.Critical, result.Warning, result.Info);
            lblProgress.Text = "Сканирование завершено в " + DateTime.Now.ToString("HH:mm:ss");

            findingsCache.Clear();
            infoCache.Clear();

            foreach (Finding finding in result.Findings)
            {
                if (finding.Severity == Severity.Info) infoCache.Add(finding);
                else findingsCache.Add(finding);
            }

            if (activeTab != 2) RefreshList();
            else UpdateTabs();

            if (tabIndex >= 0 && tabIndex <= 2) ShowTab(tabIndex);

            if (activeTab == 0 && selectIndex >= 0 && selectIndex < list.Items.Count)
            {
                list.Items[selectIndex].Selected = true;
                list.Select();
            }

            SetWindowIcon(result.Verdict);

            lblStatus.Text = string.Format("Браузеры: {0} · расширения: {1} · native-хосты: {2} · записей доступа: {3}",
                result.BrowserCount, result.ExtensionCount, result.NativeHostCount, result.ConsentEntries);

            Journal.Write(string.Format("Сканирование: {0} (критичных {1}, предупреждений {2}, справочно {3})",
                result.Verdict, result.Critical, result.Warning, result.Info));

            foreach (Finding finding in result.Findings)
            {
                if (finding.Severity == Severity.Info) continue;
                Journal.Write("  [" + finding.Severity + "] " + finding.Title);
            }

            if (result.NetworkChecked)
            {
                netDetails = null;
                netFailed = !result.EgressOk;
                netCheckedAt = DateTime.Now;
                egressAt = result.EgressOk ? netCheckedAt : null;
                lastEgressAttempt = netCheckedAt.Value;

                if (result.EgressOk)
                {
                    netDetails = FormatEgress(result.EgressIp, result.EgressCity, result.EgressCountry, result.EgressOrg);
                }

                UpdateNetworkText();
            }

            if (!string.IsNullOrEmpty(demoDetails))
            {
                netDetails = demoDetails.Replace("|", " · ");
                netFailed = false;
                egressAt = DateTime.Now;
                netCheckedAt = egressAt;
                UpdateNetworkText();
            }

            LampPanel_Refresh();
            UpdateTray();

            string balloon = result.Verdict == "green"
                ? "Всё чисто: проблем не найдено."
                : string.Format("Найдено проблем: {0}", result.Critical + result.Warning);

            try { notify.ShowBalloonTip(4000, "LocationWatch", balloon, ToolTipIcon.Info); }
            catch { }

            if (!string.IsNullOrEmpty(screenshotPath) && !screenshotTaken)
            {
                CaptureAndClose();
            }
        }

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        private void CaptureAndClose()
        {
            if (screenshotTaken) return;
            screenshotTaken = true;

            TopMost = true;
            Activate();
            Refresh();
            Application.DoEvents();
            Thread.Sleep(600);

            using (Bitmap bmp = new Bitmap(Width, Height))
            {
                using (Graphics graphics = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = graphics.GetHdc();

                    // PW_RENDERFULLCONTENT — иначе часть контролов (RichTextBox) остаётся пустой
                    PrintWindow(Handle, hdc, 0x00000002);

                    graphics.ReleaseHdc(hdc);
                }

                bmp.Save(screenshotPath, ImageFormat.Png);
            }

            TopMost = false;
            Close();
        }

        private void UpdateTitle()
        {
            Text = "LocationWatch " + AppVersion + (monitoring ? " · слежение" : "");
        }

        private void SetWindowIcon(string state)
        {
            Icon icon = IconFactory.Create(state, -1, monitoring);
            Icon previous = windowIcon;

            windowIcon = icon;
            Icon = icon;

            if (previous != null) previous.Dispose();
        }

        private void LampPanel_Refresh()
        {
            lampPanel.Invalidate();
            progressPanel.Invalidate();
        }

        // ------------------------------------------------------------------
        // Трей
        // ------------------------------------------------------------------

        private void BuildTray()
        {
            notify = new NotifyIcon();
            notify.Icon = GetSolidIcon("gray", false);
            notify.Text = "LocationWatch";
            notify.Visible = true;

            menu = new ContextMenuStrip();
            menu.Items.Add("Открыть окно");
            menu.Items.Add("Сканировать");
            menu.Items.Add("Проверить обновления");
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Выход");

            menu.Items[0].Click += delegate
            {
                Show();
                WindowState = FormWindowState.Normal;
                Activate();
            };

            menu.Items[1].Click += delegate { StartScan(); };
            menu.Items[2].Click += delegate { CheckForUpdates(true); };

            menu.Items[4].Click += delegate
            {
                notify.Visible = false;
                Close();
            };

            notify.ContextMenuStrip = menu;
            notify.DoubleClick += delegate
            {
                Show();
                WindowState = FormWindowState.Normal;
                Activate();
            };
        }

        private Icon GetSolidIcon(string name, bool withRing)
        {
            string key = name + (withRing ? "-monitoring" : "");

            if (!solidIcons.ContainsKey(key))
            {
                solidIcons[key] = IconFactory.Create(name, -1, withRing);
            }

            return solidIcons[key];
        }

        private void UpdateTray()
        {
            if (notify == null) return;

            if (scanning)
            {
                if (arcIcon != null)
                {
                    arcIcon.Dispose();
                    arcIcon = null;
                }

                arcIcon = IconFactory.Create("gray", progressValue, false);
                notify.Icon = arcIcon;
                notify.Text = Limit(string.Format("LocationWatch: сканирование {0}%", progressValue));
                return;
            }

            if (arcIcon != null)
            {
                arcIcon.Dispose();
                arcIcon = null;
            }

            notify.Icon = GetSolidIcon(verdict, monitoring);

            if (monitoring)
            {
                notify.Text = Limit(string.Format("LocationWatch: слежу · событий: {0}", monitorCount));
                return;
            }

            string text;
            if (lastResult != null)
            {
                int problems = lastResult.Critical + lastResult.Warning;

                if (verdict == "green") text = "LocationWatch: всё чисто";
                else if (verdict == "yellow") text = string.Format("LocationWatch: замечаний: {0}", problems);
                else text = string.Format("LocationWatch: проблем: {0}", problems);
            }
            else
            {
                text = "LocationWatch: сканирование не запускалось";
            }

            notify.Text = Limit(text);
        }

        private static string Limit(string text)
        {
            if (text == null) return "";
            if (text.Length <= 63) return text;
            return text.Substring(0, 63);
        }

        private void ToggleNetwork()
        {
            networkEnabled = !networkEnabled;

            netDetails = null;
            netFailed = false;
            egressChecking = false;

            if (networkEnabled) RefreshEgress();

            UpdateNetworkText();
        }

        private void UpdateNetworkText()
        {
            if (lblNetText == null) return;

            string text;

            if (!networkEnabled)
            {
                text = "Следить за внешним IP — выключено. Включите, чтобы видеть, что о вас знает внешний сервис.";
            }
            else if (egressChecking || scanning)
            {
                text = "Внешний IP — запрашиваю…";
            }
            else if (netFailed)
            {
                text = "Внешний IP — не удалось получить (нет сети или запрос заблокирован)";

                if (netCheckedAt.HasValue) text += " · проверено " + RelativeTime(netCheckedAt.Value);
            }
            else if (!string.IsNullOrEmpty(netDetails))
            {
                text = "Внешний IP: " + netDetails;

                if (egressAt.HasValue) text += " · обновлено " + RelativeTime(egressAt.Value);
            }
            else
            {
                text = "Следить за внешним IP — включено, данных пока нет.";
            }

            lblNetText.Text = text;
            lblNetText.ForeColor = networkEnabled ? ColorText : ColorMuted;

            if (netPanel != null) netPanel.Invalidate();
        }

        private void RefreshEgress()
        {
            if (!networkEnabled || egressChecking) return;

            egressChecking = true;
            lastEgressAttempt = DateTime.Now;
            UpdateNetworkText();

            Task.Run(() => Scanner.GetNetworkState(true))
                .ContinueWith(t =>
                {
                    egressChecking = false;
                    netCheckedAt = DateTime.Now;

                    NetworkState state = t.IsFaulted ? null : t.Result;

                    if (state != null && state.EgressOk)
                    {
                        netDetails = FormatEgress(state.EgressIp, state.EgressCity, state.EgressCountry, state.EgressOrg);
                        netFailed = false;
                        egressAt = netCheckedAt;
                    }
                    else
                    {
                        netDetails = null;
                        netFailed = true;
                    }

                    UpdateNetworkText();
                }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private static string FormatEgress(string ip, string city, string country, string org)
        {
            List<string> parts = new List<string>();

            if (!string.IsNullOrEmpty(ip)) parts.Add(ip);
            if (!string.IsNullOrEmpty(city)) parts.Add(city);
            if (!string.IsNullOrEmpty(country)) parts.Add(country);

            string organization = org ?? "";
            if (organization.Length > 42) organization = organization.Substring(0, 42) + "…";
            if (!string.IsNullOrEmpty(organization)) parts.Add(organization);

            return string.Join(" · ", parts.ToArray());
        }

        private void NetworkPanel_Paint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float height = S(18);
            float width = S(36);
            float y = (netPanel.Height - height) / 2f;

            RectangleF track = new RectangleF(0, y, width, height);
            Color trackColor = networkEnabled ? Color.FromArgb(53, 199, 119) : Color.FromArgb(58, 65, 80);

            using (GraphicsPath path = RoundedRect(track, height / 2f))
            {
                using (SolidBrush brush = new SolidBrush(trackColor)) g.FillPath(brush, path);
            }

            float knob = height - S(4);
            float cx = networkEnabled ? (width - height / 2f) : (height / 2f);
            float cy = y + height / 2f;

            using (SolidBrush brush = new SolidBrush(Color.White))
            {
                g.FillEllipse(brush, cx - knob / 2f, cy - knob / 2f, knob, knob);
            }
        }

        private void ShowJournal()
        {
            Journal.Write("Открыт журнал из интерфейса");

            using (JournalForm form = new JournalForm())
            {
                form.ShowDialog(this);
            }
        }

        // ------------------------------------------------------------------
        // Мониторинг
        // ------------------------------------------------------------------

        private void ToggleWatch()
        {
            if (monitoring) StopWatch();
            else StartWatch();
        }

        private void StartWatch()
        {
            if (monitoring) return;

            monitoring = true;
            monitorCount = 0;

            lock (watchLock) { watchQueue.Clear(); }

            watcher = new Watcher();
            watcher.Raised += OnWatchEvent;
            watcher.Start(3);

            if (watchTimer == null)
            {
                watchTimer = new System.Windows.Forms.Timer();
                watchTimer.Interval = 400;
                watchTimer.Tick += delegate { FlushWatchQueue(); };
            }
            watchTimer.Start();

            btnWatch.Text = "Остановить";
            btnWatch.BackColor = Color.FromArgb(58, 46, 30);
            btnWatch.FlatAppearance.BorderColor = Color.FromArgb(120, 96, 48);

            UpdateTitle();
            SetWindowIcon(verdict);
            LampPanel_Refresh();

            eventsCache.Clear();
            activeTab = 2;
            RefreshList();

            SetDetailText("Мониторинг запущен." + Environment.NewLine + Environment.NewLine +
                          "Здесь появятся события: новые разрешения на геолокацию, изменения настроек браузеров, " +
                          "регистрация native-хостов и запуск наблюдаемых процессов." + Environment.NewLine + Environment.NewLine +
                          "Результаты сканирования остаются на вкладке «Проблемы».");

            lblStatus.Text = "Мониторинг: слежу за изменениями";

            if (lastResult == null)
            {
                lblVerdict.Text = "Мониторинг активен";
                lblVerdict.ForeColor = ColorMuted;
                lblSummary.Text = "Слежу за изменениями разрешений, браузеров и процессов.";
                lblProgress.Text = "Сканирование можно запустить в любой момент";
            }

            Trace("watch start");
            Journal.Write("Мониторинг включён");
            UpdateTray();
        }

        private void StopWatch()
        {
            if (!monitoring) return;

            monitoring = false;

            if (watchTimer != null) watchTimer.Stop();

            if (watcher != null)
            {
                watcher.Raised -= OnWatchEvent;
                watcher.Stop();
                watcher.Dispose();
                watcher = null;
            }

            btnWatch.Text = "Следить";
            btnWatch.BackColor = ColorPanel2;
            btnWatch.FlatAppearance.BorderColor = ColorBorder;

            UpdateTitle();
            SetWindowIcon(verdict);
            LampPanel_Refresh();

            activeTab = 0;
            RefreshList();

            if (lastResult == null)
            {
                lblVerdict.Text = "Сканирование не запускалось";
                lblVerdict.ForeColor = ColorMuted;
                lblSummary.Text = "Нажмите «Сканировать», чтобы проверить настройки Windows и браузеров.";
            }

            lblStatus.Text = string.Format("Мониторинг остановлен · событий за сеанс: {0}", monitorCount);

            Trace("watch stop");
            Journal.Write(string.Format("Мониторинг остановлен, событий: {0}", monitorCount));
            UpdateTray();
        }

        private void OnWatchEvent(WatchEvent watchEvent)
        {
            lock (watchLock)
            {
                watchQueue.Enqueue(watchEvent);
            }
        }

        private void FlushWatchQueue()
        {
            if (!monitoring) return;

            // В мониторинге внешний IP обновляется раз в 15 минут
            if (networkEnabled && !egressChecking && (DateTime.Now - lastEgressAttempt) > TimeSpan.FromMinutes(15))
            {
                RefreshEgress();
            }

            List<WatchEvent> batch = new List<WatchEvent>();

            lock (watchLock)
            {
                while (watchQueue.Count > 0) batch.Add(watchQueue.Dequeue());
            }

            if (batch.Count == 0) return;

            monitorCount += batch.Count;

            if (activeTab == 2) list.BeginUpdate();

            foreach (WatchEvent watchEvent in batch)
            {
                Trace("event " + watchEvent.Type + ": " + watchEvent.Message);
                Journal.Write(string.Format("[{0}] {1}", watchEvent.Severity, watchEvent.Message));

                eventsCache.Insert(0, watchEvent);

                if (activeTab == 2)
                {
                    ListViewItem item = new ListViewItem(watchEvent.Time.ToString("HH:mm:ss"));
                    item.SubItems.Add(watchEvent.Message);
                    item.Tag = watchEvent;
                    list.Items.Insert(0, item);
                }
            }

            while (eventsCache.Count > 500) eventsCache.RemoveAt(eventsCache.Count - 1);

            if (activeTab == 2)
            {
                while (list.Items.Count > 500) list.Items.RemoveAt(list.Items.Count - 1);
                list.EndUpdate();
            }

            UpdateTabs();

            lblStatus.Text = string.Format("Мониторинг: слежу · событий: {0}", monitorCount);

            WatchEvent latest = batch[batch.Count - 1];
            if (latest.Severity == Severity.Critical && (DateTime.Now - lastBalloon).TotalSeconds > 8)
            {
                lastBalloon = DateTime.Now;
                try { notify.ShowBalloonTip(5000, "LocationWatch", latest.Message, ToolTipIcon.Warning); }
                catch { }
            }

            UpdateTray();
        }

        // ------------------------------------------------------------------
        // Обновления
        // ------------------------------------------------------------------

        private void CheckForUpdates(bool manual)
        {
            if (updateChecking) return;

            updateChecking = true;
            btnUpdates.Enabled = false;
            lblStatus.Text = "Проверяю обновления…";
            Trace("update check");

            Task.Run(() => Updater.Check(AppVersion, Updater.OverrideJson))
                .ContinueWith(t =>
                {
                    UpdateInfo info;

                    if (t.IsFaulted || t.Result == null)
                    {
                        info = new UpdateInfo();
                        info.Error = "Ошибка проверки обновлений";
                    }
                    else
                    {
                        info = t.Result;
                    }

                    OnUpdateChecked(info, manual);
                }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void OnUpdateChecked(UpdateInfo info, bool manual)
        {
            updateChecking = false;
            btnUpdates.Enabled = true;

            if (!string.IsNullOrEmpty(info.Error))
            {
                pendingUpdate = null;
                btnUpdates.Text = "Обновления";
                btnUpdates.ForeColor = ColorMuted;
                lblStatus.Text = "Проверка обновлений недоступна";
                if (manual)
                {
                    MessageBox.Show(info.Error, "Проверка обновлений", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }

                return;
            }

            if (settings != null)
            {
                settings.LastCheck = DateTime.Now;
                settings.Save();
            }

            if (!info.Available)
            {
                pendingUpdate = null;
                btnUpdates.Text = "Обновления";
                btnUpdates.ForeColor = ColorMuted;
                lblStatus.Text = "Установлена последняя версия " + AppVersion;

                if (manual)
                {
                    MessageBox.Show("Установлена последняя версия: " + AppVersion, "Обновления", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }

                return;
            }

            pendingUpdate = info;
            btnUpdates.Text = "Обновить до " + info.Version;
            btnUpdates.ForeColor = ColorAccent;
            lblStatus.Text = string.Format("Доступна версия {0}", info.Version);
            Journal.Write(string.Format("Доступно обновление {0} (текущая {1})", info.Version, AppVersion));

            if (autoUpdate)
            {
                InstallUpdate();
            }
            else if (manual)
            {
                AskInstallUpdate();
            }
            else
            {
                try
                {
                    notify.ShowBalloonTip(6000, "LocationWatch", "Доступна версия " + info.Version + ". Нажмите «Обновить» внизу окна.", ToolTipIcon.Info);
                }
                catch { }
            }
        }

        private void OpenReleasePage(string url)
        {
            if (string.IsNullOrEmpty(url)) return;

            try
            {
                System.Diagnostics.ProcessStartInfo info = new System.Diagnostics.ProcessStartInfo();
                info.FileName = url;
                info.UseShellExecute = true;
                System.Diagnostics.Process.Start(info);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось открыть браузер: " + ex.Message, "Обновление", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void AskInstallUpdate()
        {
            if (pendingUpdate == null) return;

            DialogResult answer = MessageBox.Show(
                string.Format("Доступна версия {0}, у вас {1}.{2}{2}Скачать и установить сейчас?", pendingUpdate.Version, AppVersion, Environment.NewLine),
                "Обновление",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (answer == DialogResult.Yes) InstallUpdate();
        }

        private void InstallUpdate()
        {
            if (pendingUpdate == null || updateChecking) return;

            UpdateInfo info = pendingUpdate;
            string tempFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "LocationWatch-" + info.Version + ".exe");

            btnUpdates.Enabled = false;
            lblStatus.Text = "Скачиваю обновление…";

            Task.Run(() => Updater.Download(info, tempFile, percent =>
            {
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        lblStatus.Text = string.Format("Скачивание обновления: {0}%", percent);
                    }));
                }
                catch { }
            }))
            .ContinueWith(t =>
            {
                DownloadResult download = t.IsFaulted || t.Result == null
                    ? new DownloadResult()
                    : t.Result;

                if (download.Error == null) download.Error = "внутренняя ошибка";

                if (!download.Ok)
                {
                    btnUpdates.Enabled = true;
                    lblStatus.Text = "Не удалось скачать обновление";
                    Journal.Write("Обновление: ошибка скачивания — " + download.Error);

                    DialogResult openPage = MessageBox.Show(
                        "Не удалось скачать обновление." + Environment.NewLine + Environment.NewLine +
                        download.Error + Environment.NewLine + Environment.NewLine +
                        "Открыть страницу релиза, чтобы скачать вручную?",
                        "Обновление",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning);

                    if (openPage == DialogResult.Yes) OpenReleasePage(info.PageUrl);
                    return;
                }

                try
                {
                    string target = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
                    System.Diagnostics.Process.Start(tempFile, "--apply-update \"" + target + "\"");
                    Journal.Write("Обновление: запущен установщик, приложение закрывается");
                    Close();
                }
                catch (Exception ex)
                {
                    btnUpdates.Enabled = true;
                    lblStatus.Text = "Не удалось запустить установку";
                    MessageBox.Show("Не удалось запустить установку: " + ex.Message, "Обновление", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        // ------------------------------------------------------------------
        // События формы
        // ------------------------------------------------------------------

        private void MainForm_Shown(object sender, EventArgs e)
        {
            Trace("Shown");
            Activate();

            RefreshList();

            netTimer = new System.Windows.Forms.Timer();
            netTimer.Interval = 20000;
            netTimer.Tick += delegate { UpdateNetworkText(); };
            netTimer.Start();

            settings = AppSettings.Load();
            if (settings.CheckForUpdates && (DateTime.Now - settings.LastCheck) > TimeSpan.FromHours(24))
            {
                BeginInvoke((Action)(() => CheckForUpdates(false)));
            }

            try
            {
                split.SplitterDistance = S(600);
            }
            catch { }

            if (startAutoScan) StartScan();
            if (startWatch) StartWatch();

            if (!string.IsNullOrEmpty(screenshotPath) && !startAutoScan)
            {
                screenshotTimer = new System.Windows.Forms.Timer();
                screenshotTimer.Interval = 9000;
                screenshotTimer.Tick += delegate
                {
                    screenshotTimer.Stop();
                    CaptureAndClose();
                };
                screenshotTimer.Start();
            }

            if (autoCloseSec > 0)
            {
                closeTimer = new System.Windows.Forms.Timer();
                closeTimer.Interval = autoCloseSec * 1000;
                closeTimer.Tick += delegate
                {
                    closeTimer.Stop();
                    Close();
                };
                closeTimer.Start();
            }
        }

        private void MainForm_Resize(object sender, EventArgs e)
        {
            if (WindowState == FormWindowState.Minimized)
            {
                Hide();

                try { notify.ShowBalloonTip(2000, "LocationWatch", "Свернуто в трей. Двойной щелчок — открыть.", ToolTipIcon.Info); }
                catch { }
            }
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (closeTimer != null) closeTimer.Stop();
            if (netTimer != null) { netTimer.Stop(); netTimer.Dispose(); }
            if (watchTimer != null) { watchTimer.Stop(); watchTimer.Dispose(); }

            if (watcher != null)
            {
                watcher.Raised -= OnWatchEvent;
                watcher.Stop();
                watcher.Dispose();
                watcher = null;
            }

            if (notify != null) { notify.Visible = false; notify.Dispose(); }
            if (arcIcon != null) arcIcon.Dispose();
            if (windowIcon != null) windowIcon.Dispose();

            foreach (Icon icon in solidIcons.Values) icon.Dispose();
        }
    }
}
