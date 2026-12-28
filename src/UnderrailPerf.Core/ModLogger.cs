using System;
using System.IO;
using System.Text;

namespace UnderrailPerf.Core
{
    public static class ModLogger
    {
        private static readonly object Sync = new object();
        private static string _logPath;
        public static bool Verbose { get; set; }

        public static void Initialize(string baseDirectory, bool verbose)
        {
            Verbose = verbose;
            try
            {
                _logPath = Path.Combine(baseDirectory, "UnderrailPerf.log");
                File.WriteAllText(_logPath,
                    "=== UnderrailPerf Log Started: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===" + Environment.NewLine,
                    Encoding.UTF8);
            }
            catch
            {
                _logPath = null;
            }
        }

        public static void Info(string message)
        {
            Write("INFO ", message);
        }

        public static void Warn(string message)
        {
            Write("WARN ", message);
        }

        public static void Error(string message, Exception ex = null)
        {
            if (ex != null)
                Write("ERROR", message + Environment.NewLine + ex);
            else
                Write("ERROR", message);
        }

        public static void Debug(string message)
        {
            if (Verbose)
                Write("DEBUG", message);
        }

        private static void Write(string level, string message)
        {
            string line = string.Format("[{0:HH:mm:ss.fff}] [{1}] {2}", DateTime.Now, level, message);
            lock (Sync)
            {
                try
                {
                    if (!string.IsNullOrEmpty(_logPath))
                        File.AppendAllText(_logPath, line + Environment.NewLine, Encoding.UTF8);
                }
                catch
                {
                    // Never crash the game due to logging IO
                }
            }
        }
    }
}
