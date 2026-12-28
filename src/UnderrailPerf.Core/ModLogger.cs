/*
    Copyright (C) 2026 alexhcx

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU General Public License as published by
    the Free Software Foundation, either version 3 of the License, or
    (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program.  If not, see <https://www.gnu.org/licenses/>.

    Contact: ale.df.hc@gmail.com
*/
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
