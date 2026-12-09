using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace LocationWatch
{
    public static class Scanner
    {
        private const string ConsentPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location";
        private const string PolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors";

        private static readonly string[,] BrowserPaths = new string[,]
        {
            { "Chrome",   @"Google\Chrome\User Data" },
            { "Edge",     @"Microsoft\Edge\User Data" },
            { "Brave",    @"BraveSoftware\Brave-Browser\User Data" },
            { "Vivaldi",  @"Vivaldi\User Data" },
            { "Yandex",   @"Yandex\YandexBrowser\User Data" },
            { "Chromium", @"Chromium\User Data" }
        };

        private static readonly string[] WatchKeywords = new string[]
        {
            "claude", "anthropic", "chrome-native-host", "codex", "chatgpt", "openai", "copilot", "cursor", "gemini", "perplexity"
        };

        public static string TraceFile;

        private static void T(string message)
        {
            if (string.IsNullOrEmpty(TraceFile)) return;

            try
            {
                File.AppendAllText(TraceFile, DateTime.Now.ToString("HH:mm:ss.fff") + " " + message + Environment.NewLine);
            }
            catch { }
        }

        // ------------------------------------------------------------------
        // Точка входа
        // ------------------------------------------------------------------

        public static ScanResult Run(IProgress<ScanProgress> progress, bool networkCheck)
        {
            ScanResult result = new ScanResult();
            T("run start");

            try
            {
                RunAudit(result, progress, networkCheck);
                T("run audit done");
            }
            catch (Exception ex)
            {
                result.Findings.Add(new Finding("fatal", Severity.Critical, "error",
                    "Сканирование прервано", ex.Message, "Запустите приложение ещё раз. Если повторяется — сообщите текст ошибки."));
            }

            result.Recount();
            Report(progress, 100, "Готово");
            return result;
        }

        private static void RunAudit(ScanResult result, IProgress<ScanProgress> progress, bool networkCheck)
        {
            Report(progress, 5, "Проверяю службу определения местоположения...");

            ServiceState service = GetServiceState();
            T("service state: " + service.Status);
            SwitchState sw = GetLocationSwitch();
            T("switch: " + sw.MachineAllow + "/" + sw.UserAllow);

            Report(progress, 15, "Читаю разрешения приложений...");
            List<ConsentEntry> consent = GetConsentSnapshot();
            T("consent entries: " + consent.Count);

            bool policyDisabled = sw.DisableByPolicy == 1;
            bool switchAllow = IsAllow(sw.MachineAllow) || IsAllow(sw.UserAllow);

            if (service.Status == "Running" && switchAllow && !policyDisabled)
            {
                result.Findings.Add(new Finding("win.service", Severity.Critical, "windows",
                    "Служба геолокации Windows включена",
                    string.Format("Служба lfsvc запущена, общий доступ: machine={0}, user={1}. Любое приложение может запросить координаты через Wi-Fi-триангуляцию.",
                        sw.MachineAllow, sw.UserAllow),
                    "Параметры → Конфиденциальность и защита → Местоположение → выключить «Службы определения местоположения». Либо политика DisableLocation=1."));
            }
            else if (!policyDisabled)
            {
                result.Findings.Add(new Finding("win.policy", Severity.Info, "windows",
                    "Нет политики DisableLocation",
                    "Служба сейчас не активна, но её может включить любое приложение или обновление Windows.",
                    @"HKLM\SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors → DisableLocation = 1 (нужен администратор)."));
            }

            List<string> allowApps = new List<string>();
            foreach (ConsentEntry e in consent)
            {
                if (e.Scope == "User" && e.Explicit && e.Setting == "Allow") allowApps.Add(e.App);
            }
            if (allowApps.Count > 0)
            {
                result.Findings.Add(new Finding("win.apps", Severity.Warning, "windows",
                    string.Format("Постоянный доступ к геолокации у {0} приложений", allowApps.Count),
                    "Приложения с разрешением Allow: " + string.Join(", ", allowApps.Take(12).ToArray()),
                    "Параметры → Конфиденциальность → Местоположение → отключить доступ для ненужных приложений."));
            }

            // Браузеры
            Report(progress, 35, "Читаю настройки браузеров...");
            List<BrowserGeoState> browsers = GetBrowsers();
            T("browsers: " + browsers.Count);
            result.BrowserCount = browsers.Count;

            foreach (BrowserGeoState b in browsers)
            {
                if (b.DefaultMode.HasValue && b.DefaultMode.Value == 1)
                {
                    Finding finding = new Finding("browser.allow." + b.Browser + "." + b.Profile, Severity.Critical, "browser",
                        string.Format("{0} / {1}: геолокация разрешена сайтам", b.Browser, b.Profile),
                        "Режим по умолчанию — «разрешено»: сайты получают координаты без запроса.",
                        string.Format("Открыть {0}, профиль {1}: {2}.", b.Browser, b.Profile, GeoFixAction(b.Browser)));

                    finding.Browser = b.Browser;
                    finding.Profile = b.Profile;
                    finding.ActionUrl = GeoSettingsUrl(b.Browser);

                    result.Findings.Add(finding);
                }
                else if (!b.DefaultMode.HasValue || b.DefaultMode.Value == 3)
                {
                    Finding finding = new Finding("browser.ask." + b.Browser + "." + b.Profile, Severity.Warning, "browser",
                        string.Format("{0} / {1}: режим «спрашивать»", b.Browser, b.Profile),
                        "Сайт может запросить координаты и получить их одним нажатием «Разрешить».",
                        GeoFixAction(b.Browser));

                    finding.Browser = b.Browser;
                    finding.Profile = b.Profile;
                    finding.ActionUrl = GeoSettingsUrl(b.Browser);

                    result.Findings.Add(finding);
                }

                foreach (KeyValuePair<string, int> pair in b.Exceptions)
                {
                    if (pair.Value == 1)
                    {
                        Finding finding = new Finding("browser.site." + b.Browser + "." + b.Profile + "." + pair.Key, Severity.Warning, "browser",
                            string.Format("{0} / {1}: сайт {2} имеет доступ", b.Browser, b.Profile, pair.Key),
                            "Постоянное разрешение для конкретного сайта перекрывает общую блокировку.",
                            string.Format("Убрать сайт из списка «Разрешено»: {0}.", GeoSettingsPath(b.Browser)));

                        finding.Browser = b.Browser;
                        finding.Profile = b.Profile;
                        finding.ActionUrl = GeoSettingsUrl(b.Browser);

                        result.Findings.Add(finding);
                    }
                }
            }

            if (browsers.Count == 0)
            {
                result.Findings.Add(new Finding("browser.none", Severity.Info, "browser",
                    "Браузеры на Chromium не найдены",
                    "Проверены Chrome, Edge, Brave, Vivaldi, Yandex, Chromium.",
                    "Ничего делать не нужно."));
            }

            // Расширения и native-хосты
            Report(progress, 55, "Проверяю расширения и native-хосты...");
            List<ExtensionInfo> extensions = GetExtensions();
            T("extensions: " + extensions.Count);
            result.ExtensionCount = extensions.Count;

            foreach (ExtensionInfo ext in extensions)
            {
                if (!ext.AllUrls || !ext.CanDebug) continue;

                if (!ext.Enabled)
                {
                    Finding disabled = new Finding("ext." + ext.Browser + "." + ext.Profile + "." + ext.Id, Severity.Info, "extensions",
                        string.Format("{0}: расширение «{1}» отключено", ext.Browser, ext.Name),
                        string.Format("В манифесте есть доступ к <all_urls> и отладчик, но расширение выключено и страницы не читает. Профиль {0}, версия {1}.", ext.Profile, ext.Version),
                        "Если не пользуетесь — удалите.");

                    disabled.Browser = ext.Browser;
                    disabled.Profile = ext.Profile;
                    disabled.ActionUrl = ExtensionsUrl(ext.Browser);

                    result.Findings.Add(disabled);
                    continue;
                }

                if (ext.Withholding)
                {
                    Finding limited = new Finding("ext." + ext.Browser + "." + ext.Profile + "." + ext.Id, Severity.Info, "extensions",
                        string.Format("{0}: расширение «{1}» — доступ только по щелчку", ext.Browser, ext.Name),
                        string.Format("Доступ к <all_urls> не выдан постоянно: расширение срабатывает только когда вы сами его вызвали. Профиль {0}, версия {1}.", ext.Profile, ext.Version),
                        "Ничего делать не нужно: доступ уже ограничен.");

                    limited.Browser = ext.Browser;
                    limited.Profile = ext.Profile;
                    limited.ActionUrl = ExtensionsUrl(ext.Browser);

                    result.Findings.Add(limited);
                    continue;
                }

                Severity sev = ext.NativeMessaging ? Severity.Warning : Severity.Info;
                string extra = ext.NativeMessaging ? " и запускать локальные процессы (nativeMessaging)" : "";

                Finding broad = new Finding("ext." + ext.Browser + "." + ext.Profile + "." + ext.Id, sev, "extensions",
                    string.Format("{0}: расширение «{1}» читает любые страницы", ext.Browser, ext.Name),
                    string.Format("Доступ к <all_urls> выдан постоянно, отладчик вкладок{0}. Профиль {1}, версия {2}.", extra, ext.Profile, ext.Version),
                    string.Format("{0} → «Доступ к сайтам» → «По щелчку»; отключить расширение там, где оно не нужно.", ExtensionsUrl(ext.Browser)));

                broad.Browser = ext.Browser;
                broad.Profile = ext.Profile;
                broad.ActionUrl = ExtensionsUrl(ext.Browser);

                result.Findings.Add(broad);
            }

            List<string> nativeHosts = GetNativeHosts();
            T("native hosts: " + nativeHosts.Count);
            result.NativeHostCount = nativeHosts.Count;
            if (nativeHosts.Count > 0)
            {
                result.Findings.Add(new Finding("native.hosts", Severity.Info, "extensions",
                    string.Format("Зарегистрировано native-хостов: {0}", nativeHosts.Count),
                    string.Join(", ", nativeHosts.Take(10).ToArray()),
                    @"Проверить список: реестр HKCU\Software\Google\Chrome\NativeMessagingHosts. Лишние — удалить."));
            }

            // Сеть
            Report(progress, 75, "Проверяю сетевые сигналы...");
            NetworkState network = GetNetworkState(networkCheck);
            T("network done, vpn=" + network.VpnActive);
            RegionInfo region = GetRegion();
            T("region done");

            result.NetworkChecked = networkCheck;
            result.EgressOk = network.EgressOk;
            result.EgressIp = network.EgressIp ?? "";
            result.EgressCity = network.EgressCity ?? "";
            result.EgressCountry = network.EgressCountry ?? "";
            result.EgressOrg = network.EgressOrg ?? "";

            if (network.ProxyEnabled)
            {
                result.Findings.Add(new Finding("net.proxy", Severity.Warning, "network",
                    "Настроен системный прокси",
                    string.Format("Прокси {0}. Весь трафик, включая запросы приложений, идёт через него.", network.ProxyServer),
                    "Параметры → Сеть и Интернет → Прокси → отключить, если не используется осознанно."));
            }

            if (network.VpnActive)
            {
                string vpnDetail = string.Format("Активный интерфейс: {0}. ", string.Join(", ", network.VpnAdapters.ToArray()));

                if (network.VpnProcesses.Count > 0)
                {
                    vpnDetail += string.Format("Запущены клиенты: {0}. ", string.Join(", ", network.VpnProcesses.ToArray()));
                }

                vpnDetail += "Любое приложение видит эти интерфейсы и процессы и может сделать вывод: координаты по сети недостоверны, но сам факт VPN заметен.";

                result.Findings.Add(new Finding("net.vpn", Severity.Info, "network",
                    "Трафик идёт через VPN",
                    vpnDetail,
                    "Действий не требуется; учитывайте, что часть сервисов блокирует VPN."));
            }
            else if (network.VpnProcesses.Count > 0)
            {
                result.Findings.Add(new Finding("net.vpn.client", Severity.Info, "network",
                    "Запущен VPN-клиент, но трафик идёт мимо",
                    string.Format("Процессы: {0}. Маршрут по умолчанию — {1}.", string.Join(", ", network.VpnProcesses.ToArray()), network.DefaultAdapter),
                    "Если маскировка нужна — включите туннель; если нет — закройте клиент."));
            }

            result.Findings.Add(new Finding("net.visible", Severity.Info, "network",
                "Что приложения видят в сети",
                string.Format("Активных интерфейсов: {0}, VPN: {1}, прокси: {2}, DNS-серверов: {3}. Всё это доступно программам без разрешений — по этим данным можно судить о местоположении и о том, скрыто ли оно.",
                    network.AdapterCount,
                    network.VpnActive ? "да" : "нет",
                    network.ProxyEnabled ? "да" : "нет",
                    network.DnsServers.Count),
                "Меньше видно при выключенном VPN-клиенте и без лишних адаптеров; скрыть IP можно только VPN."));

            if (network.DnsLeak)
            {
                result.Findings.Add(new Finding("net.dns", Severity.Warning, "network",
                    "Возможен DNS-leak",
                    "VPN активен, но DNS-серверы принадлежат другому интерфейсу — запросы могут уходить мимо туннеля.",
                    "Включить DNS в настройках VPN либо задать DNS вручную на VPN-адаптере."));
            }

            if (networkCheck)
            {
                if (network.EgressOk && !string.IsNullOrEmpty(network.EgressCountry))
                {
                    bool mismatch = !string.IsNullOrEmpty(region.NationIso) &&
                                    !string.Equals(network.EgressCountry, region.NationIso, StringComparison.OrdinalIgnoreCase);

                    if (mismatch)
                    {
                        result.Findings.Add(new Finding("net.egress.mismatch", Severity.Info, "network",
                            string.Format("Внешний IP в стране {0}, система в {1}", network.EgressCountry, region.NationIso),
                            string.Format("IP {0}, {1}, {2}. Расхождение — признак VPN/прокси: приложения не смогут определить ваше реальное местоположение по сети.",
                                network.EgressIp, network.EgressCity, network.EgressOrg),
                            "Ничего делать не нужно, если маскировка — цель."));
                    }
                    else if (!string.IsNullOrEmpty(network.EgressCity))
                    {
                        result.Findings.Add(new Finding("net.egress.visible", Severity.Warning, "network",
                            string.Format("IP определяет город: {0}", network.EgressCity),
                            string.Format("Провайдер {0}, IP {1}. Любой сайт видит этот город без всяких разрешений.", network.EgressOrg, network.EgressIp),
                            "Скрыть можно только VPN или прокси."));
                    }
                }
                else
                {
                    result.Findings.Add(new Finding("net.egress.failed", Severity.Info, "network",
                        "Не удалось проверить внешний IP",
                        "Запрос к ipinfo.io не выполнен (нет сети или блокировка).",
                        "Проверить подключение к интернету."));
                }
            }

            // Контекст
            Report(progress, 90, "Собираю итог...");
            result.Findings.Add(new Finding("ctx.region", Severity.Info, "context",
                string.Format("Регион определяется без разрешений: {0}, UTC{1}", region.NationIso, region.UtcOffset),
                string.Format("Часовой пояс {0}, локаль {1}, раскладки {2}. Эти данные доступны любой программе без запроса.",
                    region.TimeZone, region.Locale, region.Keyboards),
                "Изменить можно только сменой часового пояса и локали в системе."));

            int watched = CountWatchedProcesses();
            T("watched processes: " + watched);

            result.WifiProfiles = CountWifiProfiles();
            T("wifi profiles: " + result.WifiProfiles);

            if (result.WifiProfiles > 0)
            {
                result.Findings.Add(new Finding("ctx.wifi", Severity.Info, "context",
                    string.Format("Сохранённых Wi-Fi сетей: {0}", result.WifiProfiles),
                    "Список сохранённых сетей читается без разрешения на геолокацию, а их имена часто содержат район, офис или кафе — по ним можно угадать, где вы бываете.",
                    "Удалить лишние сети: Параметры → Сеть и Интернет → Wi-Fi → Управление известными сетями."));
            }
            result.Findings.Add(new Finding("ctx.processes", Severity.Info, "context",
                string.Format("Наблюдаемые процессы: {0}", watched),
                "Приложения из списка наблюдения, запущенные сейчас (claude, chatgpt, codex и подобные).",
                "Список задан в приложении и не влияет на вердикт."));

            result.ConsentEntries = consent.Count;
        }

        private static void Report(IProgress<ScanProgress> progress, int percent, string message)
        {
            if (progress != null) progress.Report(new ScanProgress(percent, message));
        }

        // ------------------------------------------------------------------
        // Адреса настроек: у каждого браузера своя схема внутренних страниц
        // ------------------------------------------------------------------

        private static string GeoSettingsPath(string browser)
        {
            switch (browser)
            {
                case "Edge":
                    return "edge://settings/content/location";
                case "Brave":
                    return "brave://settings/content/location";
                case "Yandex":
                    return "Настройки → Сайты → Расширенные настройки сайтов → Доступ к местоположению";
                case "Vivaldi":
                    return "Настройки → Приватность → Разрешения сайтов → Местоположение";
                default:
                    return "chrome://settings/content/location";
            }
        }

        private static string GeoFixAction(string browser)
        {
            string path = GeoSettingsPath(browser);

            if (browser == "Yandex" || browser == "Vivaldi")
            {
                return path + " → «Заблокировать»";
            }

            return path + " → «Не разрешать сайтам видеть ваше местоположение»";
        }

        private static string GeoSettingsUrl(string browser)
        {
            switch (browser)
            {
                case "Edge":
                    return "edge://settings/content/location";
                case "Brave":
                    return "brave://settings/content/location";
                case "Yandex":
                    return "browser://settings/content/location";
                case "Vivaldi":
                    return "vivaldi://settings/content/location";
                default:
                    return "chrome://settings/content/location";
            }
        }

        private static string ExtensionsUrl(string browser)
        {
            switch (browser)
            {
                case "Edge":
                    return "edge://extensions";
                case "Brave":
                    return "brave://extensions";
                case "Yandex":
                    return "browser://extensions";
                case "Vivaldi":
                    return "vivaldi://extensions";
                default:
                    return "chrome://extensions";
            }
        }

        // ------------------------------------------------------------------
        // Windows
        // ------------------------------------------------------------------

        public class ServiceState
        {
            public string Status = "missing";
            public string StartType = "missing";
        }

        public class SwitchState
        {
            public string MachineAllow;
            public string UserAllow;
            public int? DisableByPolicy;
        }

        public static ServiceState GetServiceState()
        {
            ServiceState state = new ServiceState();

            try
            {
                using (ServiceController sc = new ServiceController("lfsvc"))
                {
                    state.Status = sc.Status.ToString();
                }
            }
            catch { }

            try
            {
                using (RegistryKey key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                    .OpenSubKey(@"SYSTEM\CurrentControlSet\Services\lfsvc"))
                {
                    if (key != null)
                    {
                        object start = key.GetValue("Start");
                        if (start != null)
                        {
                            int v = Convert.ToInt32(start);
                            if (v == 2) state.StartType = "Automatic";
                            else if (v == 3) state.StartType = "Manual";
                            else if (v == 4) state.StartType = "Disabled";
                            else state.StartType = v.ToString();
                        }
                    }
                }
            }
            catch { }

            return state;
        }

        public static SwitchState GetLocationSwitch()
        {
            SwitchState state = new SwitchState();

            try
            {
                using (RegistryKey key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(ConsentPath))
                {
                    if (key != null) state.MachineAllow = key.GetValue("Value") as string;
                }
            }
            catch { }

            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(ConsentPath))
                {
                    if (key != null) state.UserAllow = key.GetValue("Value") as string;
                }
            }
            catch { }

            try
            {
                using (RegistryKey key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(PolicyPath))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("DisableLocation");
                        if (v != null) state.DisableByPolicy = Convert.ToInt32(v);
                    }
                }
            }
            catch { }

            return state;
        }

        private static bool IsAllow(string value)
        {
            return string.Equals(value, "Allow", StringComparison.OrdinalIgnoreCase);
        }

        public static List<ConsentEntry> GetConsentSnapshot()
        {
            List<ConsentEntry> list = new List<ConsentEntry>();

            ReadConsent(RegistryHive.LocalMachine, "Machine", list);
            ReadConsent(RegistryHive.CurrentUser, "User", list);

            return list;
        }

        private static void ReadConsent(RegistryHive hive, string scope, List<ConsentEntry> list)
        {
            try
            {
                RegistryKey baseKey = hive == RegistryHive.LocalMachine
                    ? RegistryKey.OpenBaseKey(hive, RegistryView.Registry64)
                    : Registry.CurrentUser;

                using (RegistryKey root = baseKey.OpenSubKey(ConsentPath))
                {
                    if (root == null) return;

                    string npGlobal = null;
                    using (RegistryKey np = root.OpenSubKey("NonPackaged"))
                    {
                        if (np != null) npGlobal = np.GetValue("Value") as string;
                    }

                    if (string.IsNullOrEmpty(npGlobal))
                    {
                        npGlobal = root.GetValue("Value") as string;
                    }

                    foreach (string name in root.GetSubKeyNames())
                    {
                        if (name == "NonPackaged")
                        {
                            using (RegistryKey npRoot = root.OpenSubKey("NonPackaged"))
                            {
                                if (npRoot == null) continue;

                                foreach (string sub in npRoot.GetSubKeyNames())
                                {
                                    if (sub == "Executables") continue;

                                    using (RegistryKey appKey = npRoot.OpenSubKey(sub))
                                    {
                                        if (appKey == null) continue;

                                        string own = appKey.GetValue("Value") as string;
                                        bool hasOwn = !string.IsNullOrEmpty(own);

                                        ConsentEntry entry = new ConsentEntry();
                                        entry.Scope = "NonPackaged";
                                        entry.App = sub.Replace('#', '\\');
                                        entry.Explicit = hasOwn;
                                        entry.Setting = hasOwn ? own : (string.IsNullOrEmpty(npGlobal) ? "Prompt" : npGlobal);
                                        entry.LastUsed = ReadFileTime(appKey, "LastUsedTimeStart");
                                        list.Add(entry);
                                    }
                                }
                            }

                            continue;
                        }

                        using (RegistryKey appKey = root.OpenSubKey(name))
                        {
                            if (appKey == null) continue;

                            string own = appKey.GetValue("Value") as string;
                            bool hasOwn = !string.IsNullOrEmpty(own);

                            ConsentEntry entry = new ConsentEntry();
                            entry.Scope = scope;
                            entry.App = name;
                            entry.Explicit = hasOwn;
                            entry.Setting = hasOwn ? own : "Prompt";
                            entry.LastUsed = ReadFileTime(appKey, "LastUsedTimeStart");
                            list.Add(entry);
                        }
                    }
                }
            }
            catch { }
        }

        private static DateTime? ReadFileTime(RegistryKey key, string name)
        {
            try
            {
                object raw = key.GetValue(name);
                if (raw == null) return null;

                long value = Convert.ToInt64(raw, CultureInfo.InvariantCulture);
                if (value <= 0) return null;

                return DateTime.FromFileTimeUtc(value).ToLocalTime();
            }
            catch { return null; }
        }

        public class RegionInfo
        {
            public string TimeZone;
            public string UtcOffset;
            public string Locale;
            public string NationCode;
            public string NationIso;
            public string Keyboards;
        }

        public static RegionInfo GetRegion()
        {
            RegionInfo info = new RegionInfo();
            info.TimeZone = TimeZoneInfo.Local.Id;

            TimeSpan offset = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
            info.UtcOffset = string.Format("{0}{1:00}:{2:00}", offset.TotalHours >= 0 ? "+" : "-", Math.Abs(offset.Hours), Math.Abs(offset.Minutes));

            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Control Panel\International"))
                {
                    if (key != null) info.Locale = key.GetValue("LocaleName") as string;
                }
            }
            catch { }

            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Control Panel\International\Geo"))
                {
                    if (key != null)
                    {
                        info.NationCode = Convert.ToString(key.GetValue("Nation"));
                        info.NationIso = key.GetValue("Name") as string;
                    }
                }
            }
            catch { }

            try
            {
                List<string> layouts = new List<string>();
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Keyboard Layout\Preload"))
                {
                    if (key != null)
                    {
                        foreach (string name in key.GetValueNames())
                        {
                            layouts.Add(Convert.ToString(key.GetValue(name)));
                        }
                    }
                }
                info.Keyboards = string.Join(", ", layouts.ToArray());
            }
            catch { }

            return info;
        }

        // ------------------------------------------------------------------
        // Браузеры
        // ------------------------------------------------------------------

        public static List<BrowserGeoState> GetBrowsers()
        {
            List<BrowserGeoState> list = new List<BrowserGeoState>();
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            for (int i = 0; i < BrowserPaths.GetLength(0); i++)
            {
                string browser = BrowserPaths[i, 0];
                string root = Path.Combine(localAppData, BrowserPaths[i, 1]);

                if (!Directory.Exists(root)) continue;

                foreach (string profileDir in GetProfileDirectories(root))
                {
                    string prefs = Path.Combine(profileDir, "Preferences");
                    if (!File.Exists(prefs)) continue;

                    BrowserGeoState state = new BrowserGeoState();
                    state.Browser = browser;
                    state.Profile = Path.GetFileName(profileDir);

                    try
                    {
                        string text = File.ReadAllText(prefs, Encoding.UTF8);

                        // Быстрый путь: если в файле нет упоминания геолокации, разбирать мегабайты незачем
                        if (text.IndexOf("\"geolocation\"", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            list.Add(state);
                            continue;
                        }

                        JavaScriptSerializer serializer = new JavaScriptSerializer();
                        serializer.MaxJsonLength = int.MaxValue;

                        Dictionary<string, object> rootObj = serializer.DeserializeObject(text) as Dictionary<string, object>;
                        Dictionary<string, object> profile = Dig(rootObj, "profile");

                        Dictionary<string, object> defaults = Dig(profile, "default_content_setting_values");
                        if (defaults != null && defaults.ContainsKey("geolocation"))
                        {
                            object mode = defaults["geolocation"];
                            if (mode != null) state.DefaultMode = Convert.ToInt32(mode);
                        }

                        Dictionary<string, object> content = Dig(profile, "content_settings");
                        Dictionary<string, object> exceptions = Dig(content, "exceptions");
                        Dictionary<string, object> geo = Dig(exceptions, "geolocation");

                        if (geo != null)
                        {
                            foreach (KeyValuePair<string, object> pair in geo)
                            {
                                Dictionary<string, object> value = pair.Value as Dictionary<string, object>;
                                if (value == null) continue;

                                if (value.ContainsKey("setting"))
                                {
                                    state.Exceptions[pair.Key] = Convert.ToInt32(value["setting"]);
                                }
                            }
                        }
                    }
                    catch { }

                    list.Add(state);
                }
            }

            return list;
        }

        private static IEnumerable<string> GetProfileDirectories(string root)
        {
            List<string> result = new List<string>();

            try
            {
                foreach (string dir in Directory.GetDirectories(root))
                {
                    string name = Path.GetFileName(dir);
                    if (name == "Default" || name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(dir);
                    }
                }
            }
            catch { }

            return result;
        }

        private static Dictionary<string, object> Dig(Dictionary<string, object> root, string key)
        {
            if (root == null) return null;
            object value;
            if (!root.TryGetValue(key, out value)) return null;
            return value as Dictionary<string, object>;
        }

        // ------------------------------------------------------------------
        // Расширения и native-хосты
        // ------------------------------------------------------------------

        public static List<ExtensionInfo> GetExtensions()
        {
            List<ExtensionInfo> list = new List<ExtensionInfo>();
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            for (int i = 0; i < BrowserPaths.GetLength(0); i++)
            {
                string browser = BrowserPaths[i, 0];
                string root = Path.Combine(localAppData, BrowserPaths[i, 1]);

                if (!Directory.Exists(root)) continue;

                foreach (string profileDir in GetProfileDirectories(root))
                {
                    string extRoot = Path.Combine(profileDir, "Extensions");
                    if (!Directory.Exists(extRoot)) continue;

                    string profileName = Path.GetFileName(profileDir);
                    Dictionary<string, object> secureSettings = LoadSecureSettings(profileDir);

                    foreach (string extDir in Directory.GetDirectories(extRoot))
                    {
                        string manifest = FindManifest(extDir);
                        if (manifest == null) continue;

                        try
                        {
                            JavaScriptSerializer serializer = new JavaScriptSerializer();
                            serializer.MaxJsonLength = int.MaxValue;

                            Dictionary<string, object> doc = serializer.DeserializeObject(File.ReadAllText(manifest, Encoding.UTF8)) as Dictionary<string, object>;
                            if (doc == null) continue;

                            ExtensionInfo info = new ExtensionInfo();
                            info.Browser = browser;
                            info.Profile = profileName;
                            info.Id = Path.GetFileName(extDir);
                            info.Name = ResolveName(doc, Path.GetDirectoryName(manifest));
                            info.Version = Convert.ToString(doc.ContainsKey("version") ? doc["version"] : "");

                            List<string> permissions = ToStrings(doc, "permissions");
                            List<string> hostPermissions = ToStrings(doc, "host_permissions");

                            info.CanDebug = permissions.Contains("debugger");
                            info.NativeMessaging = permissions.Contains("nativeMessaging");

                            bool allUrls = hostPermissions.Contains("<all_urls>");

                            object scriptsObj;
                            if (doc.TryGetValue("content_scripts", out scriptsObj))
                            {
                                object[] scripts = scriptsObj as object[];
                                if (scripts != null)
                                {
                                    foreach (object script in scripts)
                                    {
                                        Dictionary<string, object> scriptDict = script as Dictionary<string, object>;
                                        if (scriptDict == null) continue;

                                        object matchesObj;
                                        if (scriptDict.TryGetValue("matches", out matchesObj))
                                        {
                                            object[] matches = matchesObj as object[];
                                            if (matches != null)
                                            {
                                                foreach (object m in matches)
                                                {
                                                    if (Convert.ToString(m) == "<all_urls>") allUrls = true;
                                                }
                                            }
                                        }
                                    }
                                }
                            }

                            info.AllUrls = allUrls;
                            ApplyRuntimeState(info, secureSettings);

                            list.Add(info);
                        }
                        catch { }
                    }
                }
            }

            return list;
        }

        /// <summary>
        /// Читает реальные разрешения расширений из Secure Preferences:
        /// выключено ли расширение (disable_reasons) и не выданы ли права «по щелчку»
        /// (withholding_permissions). Манифест сам по себе этого не показывает.
        /// </summary>
        private static Dictionary<string, object> LoadSecureSettings(string profileDir)
        {
            string path = Path.Combine(profileDir, "Secure Preferences");
            if (!File.Exists(path)) return null;

            try
            {
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = int.MaxValue;

                Dictionary<string, object> doc = serializer.DeserializeObject(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
                if (doc == null) return null;

                return Dig(Dig(doc, "extensions"), "settings");
            }
            catch { return null; }
        }

        private static void ApplyRuntimeState(ExtensionInfo info, Dictionary<string, object> settings)
        {
            if (settings == null) return;

            object nodeObject;
            if (!settings.TryGetValue(info.Id, out nodeObject)) return;

            Dictionary<string, object> node = nodeObject as Dictionary<string, object>;
            if (node == null) return;

            object reasonsObject;
            if (node.TryGetValue("disable_reasons", out reasonsObject) && reasonsObject != null)
            {
                int reasons = 0;

                // Chrome хранитdisable_reasons массивом чисел (битовая маска), но встречаются и одиночные значения
                object[] array = reasonsObject as object[];
                if (array != null)
                {
                    foreach (object item in array)
                    {
                        try { reasons |= Convert.ToInt32(item); }
                        catch { }
                    }
                }
                else
                {
                    try { reasons = Convert.ToInt32(reasonsObject); }
                    catch { }
                }

                info.Enabled = (reasons == 0);
            }

            object withholding;
            if (node.TryGetValue("withholding_permissions", out withholding))
            {
                try { info.Withholding = Convert.ToBoolean(withholding); }
                catch { }
            }

            if (!info.Enabled) info.SiteAccessText = "выключено";
            else if (info.Withholding) info.SiteAccessText = "по щелчку";
            else info.SiteAccessText = "все сайты";
        }

        private static string FindManifest(string extensionDir)        {
            try
            {
                foreach (string versionDir in Directory.GetDirectories(extensionDir))
                {
                    string candidate = Path.Combine(versionDir, "manifest.json");
                    if (File.Exists(candidate)) return candidate;
                }

                string[] found = Directory.GetFiles(extensionDir, "manifest.json", SearchOption.AllDirectories);
                if (found.Length > 0) return found[0];
            }
            catch { }

            return null;
        }

        private static List<string> ToStrings(Dictionary<string, object> doc, string key)
        {
            List<string> result = new List<string>();
            object obj;
            if (!doc.TryGetValue(key, out obj)) return result;

            object[] array = obj as object[];
            if (array == null) return result;

            foreach (object item in array) result.Add(Convert.ToString(item));
            return result;
        }

        private static string ResolveName(Dictionary<string, object> doc, string extensionDir)
        {
            string name = doc.ContainsKey("name") ? Convert.ToString(doc["name"]) : "";

            if (!name.StartsWith("__MSG_", StringComparison.Ordinal)) return name;

            string key = name.Substring(6).TrimEnd('_');
            string locale = doc.ContainsKey("default_locale") ? Convert.ToString(doc["default_locale"]) : "en";

            string[] candidates = new string[]
            {
                Path.Combine(extensionDir, "_locales", locale, "messages.json"),
                Path.Combine(extensionDir, "_locales", locale.Replace('_', '-'), "messages.json"),
                Path.Combine(extensionDir, "_locales", "en", "messages.json"),
                Path.Combine(extensionDir, "_locales", "ru", "messages.json")
            };

            foreach (string path in candidates)
            {
                if (!File.Exists(path)) continue;

                try
                {
                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    Dictionary<string, object> messages = serializer.DeserializeObject(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
                    if (messages == null) continue;

                    object entry;
                    if (!messages.TryGetValue(key, out entry)) continue;

                    Dictionary<string, object> entryDict = entry as Dictionary<string, object>;
                    if (entryDict == null) continue;

                    object message;
                    if (entryDict.TryGetValue("message", out message)) return Convert.ToString(message);
                }
                catch { }
            }

            return key;
        }

        public static List<string> GetNativeHosts()
        {
            List<string> result = new List<string>();

            string[,] roots = new string[,]
            {
                { "HKCU", @"Software\Google\Chrome\NativeMessagingHosts" },
                { "HKLM", @"Software\Google\Chrome\NativeMessagingHosts" },
                { "HKCU", @"Software\Microsoft\Edge\NativeMessagingHosts" },
                { "HKLM", @"Software\Microsoft\Edge\NativeMessagingHosts" }
            };

            for (int i = 0; i < roots.GetLength(0); i++)
            {
                try
                {
                    RegistryKey baseKey = roots[i, 0] == "HKLM"
                        ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                        : Registry.CurrentUser;

                    using (RegistryKey key = baseKey.OpenSubKey(roots[i, 1]))
                    {
                        if (key == null) continue;

                        foreach (string name in key.GetSubKeyNames())
                        {
                            if (!result.Contains(name)) result.Add(name);
                        }
                    }
                }
                catch { }
            }

            return result;
        }

        // ------------------------------------------------------------------
        // Сеть
        // ------------------------------------------------------------------

        public static NetworkState GetNetworkState(bool checkEgress)
        {
            NetworkState state = new NetworkState();

            try
            {
                List<NetworkInterface> active = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up)
                    .ToList();

                state.AdapterCount = active.Count;

                Regex vpnPattern = new Regex(
                    "vpn|wireguard|openvpn|tap-|tun|wintun|tailscale|zerotier|warp|nord|expressvpn|proton|surfshark|outline|shadowsocks|sing-box|v2ray|xray|amnezia",
                    RegexOptions.IgnoreCase);

                List<NetworkInterface> vpn = new List<NetworkInterface>();
                foreach (NetworkInterface nic in active)
                {
                    string haystack = (nic.Name ?? "") + " " + (nic.Description ?? "");
                    if (vpnPattern.IsMatch(haystack))
                    {
                        vpn.Add(nic);
                        state.VpnAdapters.Add(nic.Name);
                    }
                }

                int? defaultIndex = GetDefaultRouteIndex();

                if (defaultIndex.HasValue)
                {
                    foreach (NetworkInterface nic in active)
                    {
                        try
                        {
                            if (nic.GetIPProperties().GetIPv4Properties() != null &&
                                nic.GetIPProperties().GetIPv4Properties().Index == defaultIndex.Value)
                            {
                                state.DefaultAdapter = nic.Name;
                                break;
                            }
                        }
                        catch { }
                    }
                }

                if (!string.IsNullOrEmpty(state.DefaultAdapter))
                {
                    foreach (NetworkInterface nic in vpn)
                    {
                        if (nic.Name == state.DefaultAdapter)
                        {
                            state.VpnActive = true;
                            break;
                        }
                    }
                }

                // DNS и признак утечки
                foreach (NetworkInterface nic in active)
                {
                    try
                    {
                        foreach (IPAddress dns in nic.GetIPProperties().DnsAddresses)
                        {
                            if (dns.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;

                            state.DnsServers.Add(dns + " (" + nic.Name + ")");

                            if (state.VpnActive && nic.Name != state.DefaultAdapter)
                            {
                                state.DnsLeak = true;
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }

            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                {
                    if (key != null)
                    {
                        object enable = key.GetValue("ProxyEnable");
                        if (enable != null) state.ProxyEnabled = Convert.ToInt32(enable) == 1;
                        state.ProxyServer = key.GetValue("ProxyServer") as string;
                    }
                }
            }
            catch { }

            // Запущенные VPN-клиенты тоже видны приложениям: по процессам и их службам
            try
            {
                Regex vpnProcessPattern = new Regex(
                    "vpn|wireguard|openvpn|nord|proton|surfshark|outline|shadowsocks|v2ray|xray|tailscale|zerotier|warp|amnezia|sing-box|singbox",
                    RegexOptions.IgnoreCase);

                foreach (Process process in Process.GetProcesses())
                {
                    string name = process.ProcessName ?? "";
                    if (vpnProcessPattern.IsMatch(name) && !state.VpnProcesses.Contains(name))
                    {
                        state.VpnProcesses.Add(name);
                    }
                }
            }
            catch { }

            if (checkEgress)
            {
                state.EgressChecked = true;

                // Три независимых сервиса: если один недоступен, берём следующий
                string[] endpoints = new string[]
                {
                    "https://ipinfo.io/json",
                    "https://ipapi.co/json/",
                    "https://ipwho.is/"
                };

                foreach (string endpoint in endpoints)
                {
                    if (TryReadEgress(endpoint, state)) break;
                }
            }

            return state;
        }

        private static bool TryReadEgress(string url, NetworkState state)
        {
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
                request.Timeout = 8000;
                request.ReadWriteTimeout = 8000;
                request.UserAgent = "LocationWatch/1.0";
                request.Accept = "application/json";

                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (StreamReader reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    serializer.MaxJsonLength = int.MaxValue;

                    Dictionary<string, object> doc = serializer.DeserializeObject(reader.ReadToEnd()) as Dictionary<string, object>;
                    if (doc == null) return false;

                    string ip = Str(doc, "ip");
                    if (string.IsNullOrEmpty(ip)) return false;

                    string country = Str(doc, "country");
                    if (string.IsNullOrEmpty(country)) country = Str(doc, "country_name");
                    if (string.IsNullOrEmpty(country)) country = Str(doc, "country_code");

                    string org = Str(doc, "org");

                    if (string.IsNullOrEmpty(org))
                    {
                        object connection;
                        if (doc.TryGetValue("connection", out connection))
                        {
                            Dictionary<string, object> connectionDict = connection as Dictionary<string, object>;
                            if (connectionDict != null) org = Str(connectionDict, "org");
                        }
                    }

                    state.EgressOk = true;
                    state.EgressIp = ip;
                    state.EgressCity = Str(doc, "city");
                    state.EgressCountry = country;
                    state.EgressOrg = org;

                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static string Str(Dictionary<string, object> doc, string key)
        {
            object value;
            if (!doc.TryGetValue(key, out value)) return "";
            return Convert.ToString(value);
        }

        private static int? GetDefaultRouteIndex()
        {
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT InterfaceIndex, Metric1 FROM Win32_IP4RouteTable WHERE Destination='0.0.0.0'"))
                {
                    int bestMetric = int.MaxValue;
                    int? bestIndex = null;

                    foreach (ManagementObject row in searcher.Get())
                    {
                        int metric = Convert.ToInt32(row["Metric1"]);
                        int index = Convert.ToInt32(row["InterfaceIndex"]);

                        if (metric < bestMetric)
                        {
                            bestMetric = metric;
                            bestIndex = index;
                        }
                    }

                    return bestIndex;
                }
            }
            catch { return null; }
        }

        private static int CountWatchedProcesses()
        {
            return GetWatchedProcesses().Count;
        }

        private static int CountWifiProfiles()
        {
            try
            {
                ProcessStartInfo info = new ProcessStartInfo("netsh", "wlan show profiles");
                info.UseShellExecute = false;
                info.RedirectStandardOutput = true;
                info.CreateNoWindow = true;

                try
                {
                    info.StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
                }
                catch { }

                using (Process process = Process.Start(info))
                {
                    if (process == null) return 0;

                    string output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit(4000);

                    return Regex.Matches(output, "(All User Profile|Все профили пользователей)", RegexOptions.IgnoreCase).Count;
                }
            }
            catch { return 0; }
        }

        public static Dictionary<int, string> GetWatchedProcesses()        {
            Dictionary<int, string> map = new Dictionary<int, string>();

            try
            {
                foreach (Process p in Process.GetProcesses())
                {
                    string name = (p.ProcessName ?? "").ToLowerInvariant();
                    string path = "";

                    try { path = (p.MainModule != null) ? p.MainModule.FileName : ""; }
                    catch { }

                    string haystack = name + " " + path.ToLowerInvariant();

                    foreach (string keyword in WatchKeywords)
                    {
                        if (haystack.Contains(keyword))
                        {
                            map[p.Id] = p.ProcessName;
                            break;
                        }
                    }
                }
            }
            catch { }

            return map;
        }
    }
}
