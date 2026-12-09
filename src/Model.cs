using System;
using System.Collections.Generic;

namespace LocationWatch
{
    public enum Severity
    {
        Critical,
        Warning,
        Info
    }

    public class Finding
    {
        public string Id;
        public Severity Severity;
        public string Category;
        public string Title;
        public string Detail;
        public string Fix;

        // Для кнопки «Открыть настройки»: какой браузер, какой профиль, какая страница
        public string Browser;
        public string Profile;
        public string ActionUrl;

        public Finding(string id, Severity severity, string category, string title, string detail, string fix)
        {
            Id = id;
            Severity = severity;
            Category = category;
            Title = title;
            Detail = detail;
            Fix = fix;
        }

        public string SeverityText
        {
            get
            {
                if (Severity == Severity.Critical) return "КРИТИЧНО";
                if (Severity == Severity.Warning) return "ВНИМАНИЕ";
                return "СПРАВКА";
            }
        }
    }

    public class ScanProgress
    {
        public int Percent;
        public string Message;

        public ScanProgress(int percent, string message)
        {
            Percent = percent;
            Message = message;
        }
    }

    public class ScanResult
    {
        public DateTime GeneratedAt = DateTime.Now;
        public string Verdict = "gray";
        public List<Finding> Findings = new List<Finding>();

        public int Critical;
        public int Warning;
        public int Info;

        public int BrowserCount;
        public int ExtensionCount;
        public int NativeHostCount;
        public int ConsentEntries;
        public int WifiProfiles;

        // Результат проверки внешнего IP
        public bool NetworkChecked;
        public bool EgressOk;
        public string EgressIp = "";
        public string EgressCity = "";
        public string EgressCountry = "";
        public string EgressOrg = "";

        public void Recount()
        {
            Critical = 0;
            Warning = 0;
            Info = 0;

            foreach (Finding f in Findings)
            {
                if (f.Severity == Severity.Critical) Critical++;
                else if (f.Severity == Severity.Warning) Warning++;
                else Info++;
            }

            if (Critical > 0) Verdict = "red";
            else if (Warning > 0) Verdict = "yellow";
            else Verdict = "green";
        }
    }

    public class ConsentEntry
    {
        public string Scope;
        public string App;
        public string Setting;
        public bool Explicit;
        public DateTime? LastUsed;
    }

    public class BrowserGeoState
    {
        public string Browser;
        public string Profile;
        public int? DefaultMode;
        public Dictionary<string, int> Exceptions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    }

    public class ExtensionInfo
    {
        public string Browser;
        public string Profile;
        public string Id;
        public string Name;
        public string Version;
        public bool AllUrls;
        public bool CanDebug;
        public bool NativeMessaging;

        // Реальное состояние, а не только манифест
        public bool Enabled = true;
        public bool Withholding;
        public string SiteAccessText = "все сайты";
    }

    public class NetworkState
    {
        public bool VpnActive;
        public List<string> VpnAdapters = new List<string>();
        public List<string> VpnProcesses = new List<string>();
        public int AdapterCount;
        public string DefaultAdapter;
        public bool ProxyEnabled;
        public string ProxyServer;
        public bool DnsLeak;
        public List<string> DnsServers = new List<string>();

        public bool EgressChecked;
        public bool EgressOk;
        public string EgressIp;
        public string EgressCity;
        public string EgressCountry;
        public string EgressOrg;
    }
}
