using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace LocationWatch
{
    /// <summary>
    /// Встроенный просмотр журнала. Не зависит от проводника Windows:
    /// explorer.exe в некоторых окружениях падает с 0xc0000142.
    /// </summary>
    public class JournalForm : Form
    {
        private static readonly Color ColorBg = Color.FromArgb(22, 24, 29);
        private static readonly Color ColorPanel = Color.FromArgb(28, 31, 39);
        private static readonly Color ColorPanel2 = Color.FromArgb(18, 20, 26);
        private static readonly Color ColorBorder = Color.FromArgb(44, 49, 60);
        private static readonly Color ColorText = Color.FromArgb(230, 234, 242);
        private static readonly Color ColorMuted = Color.FromArgb(138, 147, 166);
        private static readonly Color ColorAccent = Color.FromArgb(76, 141, 255);

        private TextBox text;
        private Label pathLabel;

        public JournalForm()
        {
            Text = "Журнал — LocationWatch";
            Size = new Size(900, 620);
            MinimumSize = new Size(600, 400);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = ColorBg;
            ForeColor = ColorText;
            Font = new Font("Segoe UI", 9.5f);
            Icon = IconFactory.Create("gray", -1, false);

            Panel header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 64;
            header.BackColor = ColorPanel;

            Label title = new Label();
            title.Text = "ЖУРНАЛ СОБЫТИЙ";
            title.Location = new Point(20, 12);
            title.Size = new Size(300, 18);
            title.Font = new Font("Segoe UI", 8.5f);
            title.ForeColor = ColorMuted;
            header.Controls.Add(title);

            pathLabel = new Label();
            pathLabel.Location = new Point(20, 32);
            pathLabel.Size = new Size(840, 20);
            pathLabel.Font = new Font("Segoe UI", 8.5f);
            pathLabel.ForeColor = ColorText;
            pathLabel.AutoEllipsis = true;
            header.Controls.Add(pathLabel);

            Panel footer = new Panel();
            footer.Dock = DockStyle.Bottom;
            footer.Height = 56;
            footer.BackColor = ColorPanel;

            Button btnCopy = new Button();
            btnCopy.Text = "Копировать путь";
            btnCopy.Location = new Point(20, 12);
            btnCopy.Size = new Size(170, 32);
            btnCopy.FlatStyle = FlatStyle.Flat;
            btnCopy.BackColor = ColorPanel2;
            btnCopy.ForeColor = ColorText;
            btnCopy.FlatAppearance.BorderColor = ColorBorder;
            btnCopy.FlatAppearance.BorderSize = 1;
            btnCopy.Cursor = Cursors.Hand;
            btnCopy.Click += delegate
            {
                try { Clipboard.SetText(Journal.Folder); } catch { }
            };
            footer.Controls.Add(btnCopy);

            Button btnRefresh = new Button();
            btnRefresh.Text = "Обновить";
            btnRefresh.Location = new Point(180, 12);
            btnRefresh.Size = new Size(120, 32);
            btnRefresh.FlatStyle = FlatStyle.Flat;
            btnRefresh.BackColor = ColorPanel2;
            btnRefresh.ForeColor = ColorText;
            btnRefresh.FlatAppearance.BorderColor = ColorBorder;
            btnRefresh.FlatAppearance.BorderSize = 1;
            btnRefresh.Cursor = Cursors.Hand;
            btnRefresh.Click += delegate { Reload(); };
            footer.Controls.Add(btnRefresh);

            Button btnClose = new Button();
            btnClose.Text = "Закрыть";
            btnClose.Location = new Point(748, 12);
            btnClose.Size = new Size(120, 32);
            btnClose.FlatStyle = FlatStyle.Flat;
            btnClose.BackColor = ColorAccent;
            btnClose.ForeColor = Color.White;
            btnClose.FlatAppearance.BorderSize = 0;
            btnClose.Cursor = Cursors.Hand;
            btnClose.Click += delegate { Close(); };
            footer.Controls.Add(btnClose);

            text = new TextBox();
            text.Dock = DockStyle.Fill;
            text.Multiline = true;
            text.ReadOnly = true;
            text.ScrollBars = ScrollBars.Both;
            text.WordWrap = false;
            text.BorderStyle = BorderStyle.None;
            text.BackColor = ColorPanel2;
            text.ForeColor = ColorText;
            text.Font = new Font("Consolas", 9f);

            Controls.Add(text);
            Controls.Add(header);
            Controls.Add(footer);

            Shown += delegate { Reload(); };
        }

        private void Reload()
        {
            pathLabel.Text = Journal.Folder;

            string content = Journal.ReadTail(3000);

            if (string.IsNullOrEmpty(content))
            {
                text.Text = "Журнал пока пуст." + Environment.NewLine + Environment.NewLine +
                            "Записи появляются после сканирования и во время мониторинга." + Environment.NewLine +
                            "Файл: " + Journal.CurrentFile;
            }
            else
            {
                text.Text = content;
                text.SelectionStart = text.TextLength;
                text.ScrollToCaret();
            }
        }
    }
}
