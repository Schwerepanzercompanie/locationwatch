using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LocationWatch
{
    public class WatchEvent
    {
        public DateTime Time = DateTime.Now;
        public Severity Severity;
        public string Type;
        public string Message;

        public WatchEvent(Severity severity, string type, string message)
        {
            Severity = severity;
            Type = type;
            Message = message;
        }
    }

    /// <summary>
    /// Непрерывное наблюдение: периодически снимает состояние системы
    /// и сообщает о любых изменениях в разрешениях, браузерах, хостах и процессах.
    /// </summary>
    public class Watcher : IDisposable
    {
        public event Action<WatchEvent> Raised;

        public bool Running { get; private set; }
        public int EventCount;
        public int IntervalSec = 3;

        private CancellationTokenSource cancellation;
        private Task loop;

        private Dictionary<string, string> consent = new Dictionary<string, string>();
        private Dictionary<string, string> browsers = new Dictionary<string, string>();
        private HashSet<string> hosts = new HashSet<string>();
        private HashSet<int> pids = new HashSet<int>();

        public void Start(int intervalSec)
        {
            if (Running) return;

            IntervalSec = Math.Max(1, intervalSec);
            EventCount = 0;
            Running = true;

            TakeBaseline();

            cancellation = new CancellationTokenSource();
            CancellationToken token = cancellation.Token;

            loop = Task.Run(() => Loop(token));
        }

        public void Stop()
        {
            if (!Running) return;

            Running = false;

            if (cancellation != null)
            {
                cancellation.Cancel();
            }

            try
            {
                if (loop != null) loop.Wait(2000);
            }
            catch { }

            cancellation = null;
            loop = null;
        }

        public void Dispose()
        {
            Stop();
        }

        private async Task Loop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(IntervalSec * 1000, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (token.IsCancellationRequested) break;

                try
                {
                    Poll();
                }
                catch { }
            }
        }

        private void Emit(Severity severity, string type, string message)
        {
            EventCount++;

            Action<WatchEvent> handler = Raised;
            if (handler != null) handler(new WatchEvent(severity, type, message));
        }

        // ------------------------------------------------------------------
        // Снимки
        // ------------------------------------------------------------------

        private void TakeBaseline()
        {
            consent = ReadConsent();
            browsers = ReadBrowsers();
            hosts = new HashSet<string>(Scanner.GetNativeHosts());
            pids = new HashSet<int>(Scanner.GetWatchedProcesses().Keys);
        }

        private static Dictionary<string, string> ReadConsent()
        {
            Dictionary<string, string> map = new Dictionary<string, string>();

            foreach (ConsentEntry entry in Scanner.GetConsentSnapshot())
            {
                string key = entry.Scope + "|" + entry.App;
                string used = entry.LastUsed.HasValue ? entry.LastUsed.Value.ToString("o") : "";
                map[key] = entry.Setting + "|" + used;
            }

            return map;
        }

        private static Dictionary<string, string> ReadBrowsers()
        {
            Dictionary<string, string> map = new Dictionary<string, string>();

            foreach (BrowserGeoState state in Scanner.GetBrowsers())
            {
                string key = state.Browser + "|" + state.Profile;

                List<string> parts = new List<string>();
                parts.Add(state.DefaultMode.HasValue ? state.DefaultMode.Value.ToString() : "none");

                foreach (KeyValuePair<string, int> pair in state.Exceptions.OrderBy(p => p.Key))
                {
                    parts.Add(pair.Key + "=" + pair.Value);
                }

                map[key] = string.Join(";", parts.ToArray());
            }

            return map;
        }

        // ------------------------------------------------------------------
        // Сравнение
        // ------------------------------------------------------------------

        private void Poll()
        {
            Dictionary<string, string> currentConsent = ReadConsent();
            CompareConsent(currentConsent);
            consent = currentConsent;

            Dictionary<string, string> currentBrowsers = ReadBrowsers();
            CompareBrowsers(currentBrowsers);
            browsers = currentBrowsers;

            HashSet<string> currentHosts = new HashSet<string>(Scanner.GetNativeHosts());
            CompareHosts(currentHosts);
            hosts = currentHosts;

            HashSet<int> currentPids = new HashSet<int>(Scanner.GetWatchedProcesses().Keys);
            CompareProcesses(currentPids);
            pids = currentPids;
        }

        private void CompareConsent(Dictionary<string, string> current)
        {
            foreach (KeyValuePair<string, string> pair in current)
            {
                string old;
                if (!consent.TryGetValue(pair.Key, out old))
                {
                    string setting = SettingPart(pair.Value);
                    Severity severity = setting == "Allow" ? Severity.Critical : Severity.Warning;

                    Emit(severity, "consent.new",
                        string.Format("Новая запись доступа к геолокации: {0} → {1}", pair.Key, setting));
                    continue;
                }

                string oldSetting = SettingPart(old);
                string newSetting = SettingPart(pair.Value);

                if (oldSetting != newSetting)
                {
                    Severity severity = newSetting == "Allow" ? Severity.Critical : Severity.Warning;
                    Emit(severity, "consent.changed",
                        string.Format("Изменено разрешение: {0}: {1} → {2}", pair.Key, oldSetting, newSetting));
                }

                string oldUsed = UsedPart(old);
                string newUsed = UsedPart(pair.Value);

                if (oldUsed != newUsed && newUsed.Length > 0)
                {
                    DateTime when;
                    string timeText = DateTime.TryParse(newUsed, out when) ? when.ToString("HH:mm:ss") : newUsed;

                    Emit(Severity.Critical, "consent.used",
                        string.Format("Использование геолокации: {0} в {1}", pair.Key, timeText));
                }
            }

            foreach (string key in consent.Keys)
            {
                if (!current.ContainsKey(key))
                {
                    Emit(Severity.Warning, "consent.removed", "Запись доступа исчезла: " + key);
                }
            }
        }

        private static string SettingPart(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            int index = value.IndexOf('|');
            return index < 0 ? value : value.Substring(0, index);
        }

        private static string UsedPart(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            int index = value.IndexOf('|');
            return index < 0 ? "" : value.Substring(index + 1);
        }

        private void CompareBrowsers(Dictionary<string, string> current)
        {
            foreach (KeyValuePair<string, string> pair in current)
            {
                string old;

                if (!browsers.TryGetValue(pair.Key, out old))
                {
                    Emit(Severity.Info, "browser.profile.new", "Новый профиль браузера: " + pair.Key);
                    continue;
                }

                if (old == pair.Value) continue;

                string oldMode = old.Split(';')[0];
                string newMode = pair.Value.Split(';')[0];

                if (oldMode != newMode)
                {
                    string oldName = ModeName(oldMode);
                    string newName = ModeName(newMode);

                    Severity severity = newMode == "1" ? Severity.Critical : Severity.Warning;
                    if (newMode == "2") severity = Severity.Info;

                    Emit(severity, "browser.default.changed",
                        string.Format("{0}: режим геолокации {1} → {2}", pair.Key, oldName, newName));
                }

                // Появившиеся исключения для сайтов
                HashSet<string> oldExceptions = ParseExceptions(old);
                HashSet<string> newExceptions = ParseExceptions(pair.Value);

                foreach (string origin in newExceptions)
                {
                    if (oldExceptions.Contains(origin)) continue;

                    bool allowed = origin.EndsWith("=1", StringComparison.Ordinal);
                    Emit(allowed ? Severity.Critical : Severity.Info, "browser.exception.new",
                        string.Format("{0}: сайту {1} выдано разрешение", pair.Key, origin.Split('=')[0]));
                }

                foreach (string origin in oldExceptions)
                {
                    if (!newExceptions.Contains(origin))
                    {
                        Emit(Severity.Info, "browser.exception.removed",
                            string.Format("{0}: разрешение для {1} удалено", pair.Key, origin.Split('=')[0]));
                    }
                }
            }
        }

        private static HashSet<string> ParseExceptions(string value)
        {
            HashSet<string> result = new HashSet<string>();
            string[] parts = value.Split(';');

            for (int i = 1; i < parts.Length; i++)
            {
                if (parts[i].Length > 0) result.Add(parts[i]);
            }

            return result;
        }

        private static string ModeName(string mode)
        {
            if (mode == "1") return "разрешено";
            if (mode == "2") return "заблокировано";
            if (mode == "3") return "спрашивать";
            return "не задан";
        }

        private void CompareHosts(HashSet<string> current)
        {
            foreach (string host in current)
            {
                if (!hosts.Contains(host))
                {
                    Emit(Severity.Warning, "nativehost.new", "Зарегистрирован native messaging хост: " + host);
                }
            }
        }

        private void CompareProcesses(HashSet<int> current)
        {
            foreach (int pid in current)
            {
                if (!pids.Contains(pid))
                {
                    string name = "";
                    try { name = System.Diagnostics.Process.GetProcessById(pid).ProcessName; } catch { }

                    Emit(Severity.Info, "process.started", string.Format("Запущен наблюдаемый процесс: {0} (PID {1})", name, pid));
                }
            }
        }
    }
}
