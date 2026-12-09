using System;
using System.IO;
using System.Text;

namespace LocationWatch
{
    /// <summary>
    /// Простой файловый журнал: результаты сканирований и события мониторинга.
    /// </summary>
    public static class Journal
    {
        public static string Folder
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "out"); }
        }

        public static string CurrentFile
        {
            get { return Path.Combine(Folder, "journal-" + DateTime.Now.ToString("yyyyMMdd") + ".log"); }
        }

        public static void Write(string message)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(CurrentFile,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine,
                    Encoding.UTF8);
            }
            catch { }
        }

        public static string ReadTail(int maxLines)
        {
            try
            {
                if (!File.Exists(CurrentFile)) return "";

                string[] lines = File.ReadAllLines(CurrentFile, Encoding.UTF8);
                int start = Math.Max(0, lines.Length - maxLines);

                StringBuilder sb = new StringBuilder();
                for (int i = start; i < lines.Length; i++) sb.AppendLine(lines[i]);

                return sb.ToString();
            }
            catch (Exception ex)
            {
                return "Не удалось прочитать журнал: " + ex.Message;
            }
        }

        public static string[] ListFiles()
        {
            try
            {
                if (!Directory.Exists(Folder)) return new string[0];

                string[] files = Directory.GetFiles(Folder, "journal-*.log");
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                Array.Reverse(files);

                return files;
            }
            catch { return new string[0]; }
        }
    }
}
