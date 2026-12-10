using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace LocationWatch
{
    public class UpdateInfo
    {
        public bool Available;
        public string Version = "";
        public string DownloadUrl = "";
        public string PageUrl = "";
        public string Digest = "";
        public string AssetApiUrl = "";
        public long Size;
        public string Error = "";
    }

    public class DownloadResult
    {
        public bool Ok;
        public string Error = "";
    }

    /// <summary>
    /// Проверка обновлений через GitHub Releases и замена exe.
    /// Подписи нет, поэтому целостность проверяем по HTTPS и размеру файла.
    /// </summary>
    public static class Updater
    {
        public const string Owner = "Schwerepanzercompanie";
        public const string Repo = "locationwatch";

        /// <summary>Диагностика: путь к локальному JSON релиза вместо запроса к GitHub.</summary>
        public static string OverrideJson;

        public static string ApiUrl
        {
            get { return string.Format("https://api.github.com/repos/{0}/{1}/releases/latest", Owner, Repo); }
        }

        public static UpdateInfo Check(string localVersion, string overrideJson)
        {
            UpdateInfo info = new UpdateInfo();

            try
            {
                string json;

                if (!string.IsNullOrEmpty(overrideJson))
                {
                    json = File.ReadAllText(overrideJson, Encoding.UTF8);
                }
                else
                {
                    HttpWebRequest request = (HttpWebRequest)WebRequest.Create(ApiUrl);
                    request.Timeout = 8000;
                    request.UserAgent = "LocationWatch/" + localVersion;
                    request.Accept = "application/vnd.github+json";

                    using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                    using (StreamReader reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    {
                        json = reader.ReadToEnd();
                    }
                }

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = int.MaxValue;

                Dictionary<string, object> doc = serializer.DeserializeObject(json) as Dictionary<string, object>;
                if (doc == null)
                {
                    info.Error = "Пустой ответ GitHub";
                    return info;
                }

                info.Version = Convert.ToString(Get(doc, "tag_name")).TrimStart('v');
                info.PageUrl = Convert.ToString(Get(doc, "html_url"));

                object assetsObject = Get(doc, "assets");
                object[] assets = assetsObject as object[];
                if (assets != null)
                {
                    foreach (object asset in assets)
                    {
                        Dictionary<string, object> item = asset as Dictionary<string, object>;
                        if (item == null) continue;

                        string name = Convert.ToString(Get(item, "name"));
                        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;

                        info.DownloadUrl = Convert.ToString(Get(item, "browser_download_url"));
                        info.AssetApiUrl = Convert.ToString(Get(item, "url"));
                        info.Digest = Convert.ToString(Get(item, "digest"));
                        info.Size = Convert.ToInt64(Get(item, "size") ?? 0);
                        break;
                    }
                }

                if (string.IsNullOrEmpty(info.Version))
                {
                    info.Error = "В релизе нет тега";
                    return info;
                }

                info.Available = CompareVersions(info.Version, localVersion) > 0;
            }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                if (response != null && response.StatusCode == HttpStatusCode.NotFound)
                {
                    info.Error = "Релиз не найден (репозиторий приватный?)";
                }
                else
                {
                    info.Error = "Нет связи с GitHub: " + ex.Message;
                }
            }
            catch (Exception ex)
            {
                info.Error = ex.Message;
            }

            return info;
        }

        public static DownloadResult Download(UpdateInfo info, string destination, Action<int> progress)
        {
            DownloadResult result = new DownloadResult();
            List<string> errors = new List<string>();

            // Первый адрес — обычная ссылка на файл, второй — API-адрес ассета:
            // иногда один из хостов недоступен из-за прокси или фильтрации.
            string[] urls = new string[] { info.DownloadUrl, info.AssetApiUrl };

            foreach (string url in urls)
            {
                if (string.IsNullOrEmpty(url)) continue;

                bool isApi = url.IndexOf("/releases/assets/", StringComparison.OrdinalIgnoreCase) >= 0;
                string error;

                if (TryDownload(url, isApi, info, destination, progress, out error))
                {
                    result.Ok = true;
                    return result;
                }

                errors.Add(error);
            }

            result.Error = errors.Count > 0 ? string.Join("; ", errors.ToArray()) : "нет адреса для скачивания";
            return result;
        }

        private static bool TryDownload(string url, bool isApi, UpdateInfo info, string destination, Action<int> progress, out string error)
        {
            error = "";

            try
            {
                WebRequest request = WebRequest.Create(url);
                request.Timeout = 30000;

                HttpWebRequest http = request as HttpWebRequest;
                if (http != null)
                {
                    http.UserAgent = "LocationWatch";

                    if (isApi) http.Accept = "application/octet-stream";
                }

                using (WebResponse response = request.GetResponse())
                using (Stream input = response.GetResponseStream())
                using (FileStream output = new FileStream(destination, FileMode.Create, FileAccess.Write))
                {
                    long total = response.ContentLength > 0 ? response.ContentLength : info.Size;
                    byte[] buffer = new byte[81920];
                    long written = 0;
                    int read;

                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, read);
                        written += read;

                        if (progress != null && total > 0)
                        {
                            progress((int)Math.Min(100, written * 100 / total));
                        }
                    }
                }

                long length = new FileInfo(destination).Length;

                if (info.Size > 0 && length != info.Size)
                {
                    error = string.Format("получено {0} байт вместо {1}", length, info.Size);
                    try { File.Delete(destination); } catch { }
                    return false;
                }

                if (!string.IsNullOrEmpty(info.Digest) && info.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                {
                    string expected = info.Digest.Substring(7).Trim();
                    string actual = ComputeSha256(destination);

                    if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                    {
                        error = "SHA-256 не совпал с дайджестом GitHub";
                        try { File.Delete(destination); } catch { }
                        return false;
                    }
                }

                return true;
            }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                error = response != null
                    ? string.Format("HTTP {0} {1}", (int)response.StatusCode, response.StatusDescription)
                    : "сеть: " + ex.Message;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            try { File.Delete(destination); } catch { }
            return false;
        }

        /// <summary>
        /// Копирует запущенный exe поверх target. Ждёт, пока старый процесс отпустит файл.
        /// </summary>
        public static bool Apply(string target, bool restart)
        {
            string source = Process.GetCurrentProcess().MainModule.FileName;
            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) return false;

            DateTime deadline = DateTime.Now.AddSeconds(60);

            while (DateTime.Now < deadline)
            {
                try
                {
                    using (FileStream probe = new FileStream(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                    }

                    File.Copy(source, target, true);

                    if (restart) Process.Start(target, "--updated");
                    return true;
                }
                catch (IOException)
                {
                    Thread.Sleep(500);
                }
                catch
                {
                    return false;
                }
            }

            return false;
        }

        public static string ComputeSha256(string path)
        {
            using (FileStream stream = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                StringBuilder builder = new StringBuilder(hash.Length * 2);

                foreach (byte value in hash) builder.Append(value.ToString("x2"));

                return builder.ToString();
            }
        }

        public static int CompareVersions(string left, string right)
        {
            int[] a = ParseVersion(left);
            int[] b = ParseVersion(right);

            for (int i = 0; i < 3; i++)
            {
                if (a[i] != b[i]) return a[i] > b[i] ? 1 : -1;
            }

            return 0;
        }

        private static int[] ParseVersion(string version)
        {
            int[] result = new int[3];
            if (string.IsNullOrEmpty(version)) return result;

            string[] parts = version.Trim().Split('.');
            for (int i = 0; i < 3 && i < parts.Length; i++)
            {
                int value;
                int.TryParse(parts[i], out value);
                result[i] = value;
            }

            return result;
        }

        private static object Get(Dictionary<string, object> doc, string key)
        {
            object value;
            if (doc != null && doc.TryGetValue(key, out value)) return value;
            return null;
        }
    }

    /// <summary>
    /// Настройки рядом с exe: пока только авто-проверка обновлений.
    /// </summary>
    public class AppSettings
    {
        public bool CheckForUpdates = true;
        public DateTime LastCheck = DateTime.MinValue;

        private static string Path
        {
            get { return System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json"); }
        }

        public static AppSettings Load()
        {
            try
            {
                if (!File.Exists(Path)) return new AppSettings();

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                Dictionary<string, object> doc = serializer.DeserializeObject(File.ReadAllText(Path, Encoding.UTF8)) as Dictionary<string, object>;
                if (doc == null) return new AppSettings();

                AppSettings settings = new AppSettings();

                object check;
                if (doc.TryGetValue("checkForUpdates", out check) && check != null)
                {
                    settings.CheckForUpdates = Convert.ToBoolean(check);
                }

                object last;
                if (doc.TryGetValue("lastCheck", out last) && last != null)
                {
                    DateTime parsed;
                    if (DateTime.TryParse(Convert.ToString(last), out parsed)) settings.LastCheck = parsed;
                }

                return settings;
            }
            catch { return new AppSettings(); }
        }

        public void Save()
        {
            try
            {
                Dictionary<string, object> doc = new Dictionary<string, object>();
                doc["checkForUpdates"] = CheckForUpdates;
                doc["lastCheck"] = LastCheck.ToString("o");

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                File.WriteAllText(Path, serializer.Serialize(doc), Encoding.UTF8);
            }
            catch { }
        }
    }
}
