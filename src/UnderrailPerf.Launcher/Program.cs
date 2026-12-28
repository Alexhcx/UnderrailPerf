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
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Xna.Framework;
using UnderrailPerf.Core;

namespace UnderrailPerf.Launcher
{
    internal static class Program
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string lpPathName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("shcore.dll")]
        private static extern int SetProcessDpiAwareness(int awareness);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private static void EnablePerMonitorDpiAwareness()
        {
            // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (IntPtr)(-4)
            try
            {
                if (SetProcessDpiAwarenessContext(new IntPtr(-4)))
                    return;
            }
            catch { }

            // Fallback: PROCESS_PER_MONITOR_DPI_AWARE = 2 (Windows 8.1+)
            try
            {
                if (SetProcessDpiAwareness(2) == 0)
                    return;
            }
            catch { }

            // Fallback: System DPI Aware (Windows Vista/7)
            try { SetProcessDPIAware(); } catch { }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            // Must run BEFORE any WinForms / XNA / Direct3D9 window creation so mouse & resolution coordinates match 1:1
            EnablePerMonitorDpiAwareness();

            string launcherDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? Environment.CurrentDirectory;
            string gameExePath = LocateUnderrailExe(args, launcherDir);

            if (string.IsNullOrEmpty(gameExePath) || !File.Exists(gameExePath))
            {
                MessageBox.Show(
                    "Nao foi possivel localizar 'underrail.exe'.\n\n" +
                    "Opcoes:\n" +
                    "1. Copie os arquivos de dist\\ para a pasta do Underrail.\n" +
                    "2. Ou execute: UnderrailPerf.Launcher.exe \"D:\\SteamLibrary\\steamapps\\common\\Underrail\\underrail.exe\"\n" +
                    "3. Ou nas Opcoes de Inicializacao da Steam: \"Caminho\\UnderrailPerf.Launcher.exe\" %command%",
                    "UnderrailPerf - underrail.exe nao encontrado",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return 1;
            }

            string gameDir = Path.GetDirectoryName(gameExePath);
            string modDir = File.Exists(Path.Combine(launcherDir, "UnderrailPerf.ini")) ? launcherDir : gameDir;

            // Ensure Underrail's native DLLs (SteamHelper, SFML, OpenAL, Galaxy) & managed DLLs resolve cleanly
            Environment.CurrentDirectory = gameDir;
            SetDllDirectory(gameDir);

            AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
            {
                string simpleName = new AssemblyName(e.Name).Name + ".dll";
                string p1 = Path.Combine(gameDir, simpleName);
                if (File.Exists(p1)) return Assembly.LoadFrom(p1);
                string p2 = Path.Combine(launcherDir, simpleName);
                if (File.Exists(p2)) return Assembly.LoadFrom(p2);
                return null;
            };

            try
            {
                Assembly underrailAsm = Assembly.LoadFrom(gameExePath);

                // Initialize UnderrailPerf hooks & SpriteBatch optimizations BEFORE game instance creation
                UnderrailPerfMod.Bootstrap(underrailAsm, modDir, gameDir);

                UnderrailReflection refl = UnderrailPerfMod.Reflection;
                if (refl != null && refl.ConcreteGameType != null)
                {
                    using (Game game = (Game)Activator.CreateInstance(refl.ConcreteGameType))
                    {
                        UnderrailPerfMod.PrepareGameInstance(game);
                        try { game.Window.Title = "Underrail [UnderrailPerf]"; } catch { }
                        game.Run();
                    }
                }
                else
                {
                    // Fallback: invoke original EntryPoint directly if reflection didn't find Game subclass
                    MethodInfo entry = underrailAsm.EntryPoint;
                    if (entry == null)
                        throw new InvalidOperationException("underrail.exe has no EntryPoint.");
                    object[] epArgs = entry.GetParameters().Length == 0 ? null : new object[] { new string[0] };
                    entry.Invoke(null, epArgs);
                }

                UnderrailPerfMod.Shutdown();
                return 0;
            }
            catch (Exception ex)
            {
                ModLogger.Error("Fatal launcher exception", ex);
                MessageBox.Show(
                    "Erro ao iniciar Underrail com UnderrailPerf:\n\n" + ex.Message +
                    "\n\nDetalhes completos foram salvos em UnderrailPerf.log.",
                    "UnderrailPerf - Erro",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return 2;
            }
        }

        private static string LocateUnderrailExe(string[] args, string launcherDir)
        {
            // 1. Check command-line arguments (supports Steam's %command% or explicit path)
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i];
                    if (string.IsNullOrEmpty(a)) continue;
                    if (a.Equals("--game", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        if (File.Exists(args[i + 1])) return Path.GetFullPath(args[i + 1]);
                    }
                    else if (a.EndsWith("underrail.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(a))
                    {
                        return Path.GetFullPath(a);
                    }
                }
            }

            // 2. Same folder as launcher
            string local = Path.Combine(launcherDir, "underrail.exe");
            if (File.Exists(local)) return local;

            // 3. Common Steam / GOG install paths
            string[] commonPaths =
            {
                @"D:\SteamLibrary\steamapps\common\Underrail\underrail.exe",
                @"C:\Program Files (x86)\Steam\steamapps\common\Underrail\underrail.exe",
                @"C:\Program Files\Steam\steamapps\common\Underrail\underrail.exe",
                @"E:\SteamLibrary\steamapps\common\Underrail\underrail.exe",
                @"C:\GOG Games\Underrail\underrail.exe"
            };
            foreach (string p in commonPaths)
            {
                if (File.Exists(p)) return p;
            }

            return null;
        }
    }
}
