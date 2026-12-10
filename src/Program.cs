using System;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace LocationWatch
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            try
            {
                // .NET Framework по умолчанию может не включать TLS 1.2 для HttpWebRequest
                System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
            }
            catch { }

            bool autoScan = false;
            bool minimized = false;
            bool network = false;
            bool autoWatch = false;
            bool openJournal = false;
            string screenshot = null;
            string demoIp = null;
            int selectIndex = -1;
            int tabIndex = -1;
            string scanOnly = null;
            string trace = null;
            int autoClose = 0;
            string applyUpdate = null;
            bool noRestart = false;
            bool autoUpdate = false;
            string probeUpdate = null;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                string value = arg.ToLowerInvariant();

                if (value == "-autoscan" || value == "--autoscan") autoScan = true;
                else if (value == "-minimized" || value == "--minimized") minimized = true;
                else if (value == "-network" || value == "--network") network = true;
                else if (value == "-watch" || value == "--watch") autoWatch = true;
                else if (value == "-journal" || value == "--journal") openJournal = true;
                else if (value.StartsWith("-demoip:", StringComparison.Ordinal)) demoIp = arg.Substring(8);
                else if (value.StartsWith("-select:", StringComparison.Ordinal))
                {
                    int parsed;
                    if (int.TryParse(arg.Substring(8), out parsed)) selectIndex = parsed;
                }
                else if (value.StartsWith("-tab:", StringComparison.Ordinal))
                {
                    int parsed;
                    if (int.TryParse(arg.Substring(5), out parsed)) tabIndex = parsed;
                }
                else if (value.StartsWith("-screenshot:", StringComparison.Ordinal)) screenshot = arg.Substring(12);
                else if (value == "-screenshot" && i + 1 < args.Length) screenshot = args[++i];
                else if (value.StartsWith("-scanonly:", StringComparison.Ordinal)) scanOnly = arg.Substring(10);
                else if (value == "-scanonly" && i + 1 < args.Length) scanOnly = args[++i];
                else if (value.StartsWith("-trace:", StringComparison.Ordinal)) trace = arg.Substring(7);
                else if (value == "-trace" && i + 1 < args.Length) trace = args[++i];
                else if (value.StartsWith("-autoclose:", StringComparison.Ordinal))
                {
                    int parsed;
                    if (int.TryParse(arg.Substring(11), out parsed)) autoClose = parsed;
                }
                else if (value == "--apply-update" && i + 1 < args.Length) applyUpdate = args[++i];
                else if (value == "--no-restart") noRestart = true;
                else if (value == "-autoupdate") autoUpdate = true;
                else if (value == "-probeupdate" && i + 1 < args.Length) probeUpdate = args[++i];
                else if (value.StartsWith("-updatecheck:", StringComparison.Ordinal)) Updater.OverrideJson = arg.Substring(13);
                else if (value == "-updatecheck" && i + 1 < args.Length) Updater.OverrideJson = args[++i];
            }

            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
            {
                Log("Unhandled: " + (e.ExceptionObject != null ? e.ExceptionObject.ToString() : "unknown"), trace);
            };

            Scanner.TraceFile = string.IsNullOrEmpty(trace) ? null : trace;

            Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs e)
            {
                Log("ThreadException: " + e.Exception, trace);
            };

            try
            {
                // Убираем предыдущую копию, оставшуюся после обновления
                string old = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LocationWatch.old.exe");
                if (File.Exists(old)) File.Delete(old);
            }
            catch { }

            try
            {
                if (!string.IsNullOrEmpty(applyUpdate))
                {
                    bool applied = Updater.Apply(applyUpdate, !noRestart);
                    Environment.Exit(applied ? 0 : 1);
                    return;
                }

                if (!string.IsNullOrEmpty(probeUpdate))
                {
                    int separator = probeUpdate.IndexOf('|');
                    string jsonPath = separator > 0 ? probeUpdate.Substring(0, separator) : probeUpdate;
                    string destination = separator > 0 ? probeUpdate.Substring(separator + 1) : Path.Combine(Path.GetTempPath(), "probe-download.exe");

                    UpdateInfo info = Updater.Check("1.0.0", jsonPath);

                    System.Text.StringBuilder report = new System.Text.StringBuilder();
                    report.AppendLine("available=" + info.Available);
                    report.AppendLine("version=" + info.Version);
                    report.AppendLine("error=" + info.Error);
                    report.AppendLine("digest=" + info.Digest);
                    report.AppendLine("size=" + info.Size);
                    report.AppendLine("url=" + info.DownloadUrl);

                    DownloadResult download = Updater.Download(info, destination, null);
                    report.AppendLine("download=" + download.Ok);
                    report.AppendLine("downloadError=" + download.Error);

                    if (download.Ok) report.AppendLine("sha=" + Updater.ComputeSha256(destination));

                    File.WriteAllText(destination + ".txt", report.ToString());
                    return;
                }

                if (!string.IsNullOrEmpty(scanOnly))
                {
                    RunScanOnly(scanOnly, network, trace);
                    return;
                }

                if (openJournal)
                {
                    Application.Run(new JournalForm());
                    return;
                }

                Application.Run(new MainForm(autoScan, minimized, screenshot, autoClose, network, trace, autoWatch, demoIp, selectIndex, tabIndex, autoUpdate));
            }
            catch (Exception ex)
            {
                Log("Fatal: " + ex, trace);
                MessageBox.Show(ex.ToString(), "LocationWatch", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static void RunScanOnly(string path, bool network, string trace)
        {
            Progress<ScanProgress> progress = new Progress<ScanProgress>(p =>
                Log(string.Format("{0}% {1}", p.Percent, p.Message), trace));

            ScanResult result = Scanner.Run(progress, network);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("verdict=" + result.Verdict);
            sb.AppendLine(string.Format("critical={0} warning={1} info={2}", result.Critical, result.Warning, result.Info));
            sb.AppendLine(string.Format("browsers={0} extensions={1} nativeHosts={2} consent={3}",
                result.BrowserCount, result.ExtensionCount, result.NativeHostCount, result.ConsentEntries));
            sb.AppendLine();

            foreach (Finding f in result.Findings)
            {
                sb.AppendLine(string.Format("[{0}] {1}", f.Severity, f.Title));
                sb.AppendLine("    " + f.Fix);
            }

            sb.AppendLine();
            sb.AppendLine("extensions state:");
            foreach (ExtensionInfo ext in Scanner.GetExtensions())
            {
                sb.AppendLine(string.Format("  {0}/{1} {2}: enabled={3} withholding={4} access={5} allUrls={6} debug={7}",
                    ext.Browser, ext.Profile, ext.Name, ext.Enabled, ext.Withholding, ext.SiteAccessText, ext.AllUrls, ext.CanDebug));
            }

            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        }

        private static void Log(string message, string trace)
        {
            try
            {
                string target = trace;
                if (string.IsNullOrEmpty(target))
                {
                    target = Path.Combine(Path.GetTempPath(), "locationwatch-trace.log");
                }

                File.AppendAllText(target, DateTime.Now.ToString("HH:mm:ss.fff") + " " + message + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }
    }
}
