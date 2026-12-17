using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using Microsoft.Win32;

namespace WebTabScreenShare
{
    internal static class InstallerCore
    {
        public const string AppDisplayName = "WebTab Screen Share";
        public const string AppVersion = "1.0.0";
        public const string AppExeName = "WebTabScreenShare.exe";
        public const string UninstallExeName = "Uninstall.exe";
        public const string UninstallRegPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WebTabScreenShare";

        public static string InstallDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "WebTabScreenShare");
            }
        }

        public static string InstalledAppExePath
        {
            get { return Path.Combine(InstallDir, AppExeName); }
        }

        public static string InstalledUninstallExePath
        {
            get { return Path.Combine(InstallDir, UninstallExeName); }
        }

        public static string InstalledIconPath
        {
            get { return Path.Combine(InstallDir, "app.ico"); }
        }

        public static string StartMenuShortcutPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                    AppDisplayName + ".lnk");
            }
        }

        public static string DesktopShortcutPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    AppDisplayName + ".lnk");
            }
        }

        public static bool IsInstalled()
        {
            return File.Exists(InstalledAppExePath);
        }

        public static void StopRunningAppInstances(bool excludeCurrentProcess)
        {
            int selfPid = Process.GetCurrentProcess().Id;
            Process[] procs = Process.GetProcessesByName("WebTabScreenShare");
            for (int i = 0; i < procs.Length; i++)
            {
                Process p = procs[i];
                try
                {
                    if (excludeCurrentProcess && p.Id == selfPid)
                        continue;

                    if (!p.HasExited)
                    {
                        try { p.CloseMainWindow(); } catch { }
                        if (!p.WaitForExit(1200))
                        {
                            try { p.Kill(); } catch { }
                            p.WaitForExit(1500);
                        }
                    }
                }
                catch { }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }
            Thread.Sleep(150);
        }

        public static void Install(string sourceDirectory, bool createStartMenuShortcut, bool createDesktopShortcut)
        {
            string srcAppExe = Path.Combine(sourceDirectory, AppExeName);
            if (!File.Exists(srcAppExe))
            {
                // Fallback: if called from WebTabScreenShare.exe itself
                string currentExe = Assembly.GetExecutingAssembly().Location;
                if (string.Equals(Path.GetFileName(currentExe), AppExeName, StringComparison.OrdinalIgnoreCase))
                {
                    srcAppExe = currentExe;
                }
                else
                {
                    throw new FileNotFoundException("Could not locate " + AppExeName + " in " + sourceDirectory);
                }
            }

            // Stop any running copy in InstallDir before overwriting
            bool runningFromInstallDir = IsRunningFromDirectory(InstallDir);
            if (!runningFromInstallDir)
            {
                StopRunningAppInstances(true);
            }

            Directory.CreateDirectory(InstallDir);

            // Copy main exe unless source and destination are identical
            if (!PathsEqual(srcAppExe, InstalledAppExePath))
            {
                File.Copy(srcAppExe, InstalledAppExePath, true);
            }

            // Copy Uninstall.exe if present in source directory
            string srcUninstallExe = Path.Combine(sourceDirectory, UninstallExeName);
            if (File.Exists(srcUninstallExe) && !PathsEqual(srcUninstallExe, InstalledUninstallExePath))
            {
                File.Copy(srcUninstallExe, InstalledUninstallExePath, true);
            }

            // Generate crisp vector .ico in install directory
            IconHelper.SaveIcoFile(InstalledIconPath);

            // Create shortcuts via WScript.Shell COM (zero terminal window!)
            if (createStartMenuShortcut)
            {
                CreateShortcut(StartMenuShortcutPath, InstalledAppExePath, InstallDir, InstalledIconPath,
                    "Share your screen locally into a Chrome tab");
            }
            else if (File.Exists(StartMenuShortcutPath))
            {
                TryDeleteFile(StartMenuShortcutPath);
            }

            if (createDesktopShortcut)
            {
                CreateShortcut(DesktopShortcutPath, InstalledAppExePath, InstallDir, InstalledIconPath,
                    "Share your screen locally into a Chrome tab");
            }
            else if (File.Exists(DesktopShortcutPath))
            {
                TryDeleteFile(DesktopShortcutPath);
            }

            // Register in HKCU Uninstall (appears in Windows Installed Apps without needing Admin UAC)
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallRegPath))
            {
                if (key != null)
                {
                    key.SetValue("DisplayName", AppDisplayName, RegistryValueKind.String);
                    key.SetValue("DisplayVersion", AppVersion, RegistryValueKind.String);
                    key.SetValue("Publisher", "WebTab Screen Share", RegistryValueKind.String);
                    key.SetValue("InstallLocation", InstallDir, RegistryValueKind.String);
                    key.SetValue("DisplayIcon", InstalledIconPath, RegistryValueKind.String);
                    string uninstallCmd = File.Exists(InstalledUninstallExePath)
                        ? "\"" + InstalledUninstallExePath + "\""
                        : "\"" + InstalledAppExePath + "\" --uninstall";
                    key.SetValue("UninstallString", uninstallCmd, RegistryValueKind.String);
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
            }
        }

        public static void Uninstall(out bool requiresDelayedSelfCleanup)
        {
            requiresDelayedSelfCleanup = false;

            // Stop any running WebTabScreenShare.exe instances first
            bool runningInsideInstallDir = IsRunningFromDirectory(InstallDir);
            StopRunningAppInstances(runningInsideInstallDir);

            // Remove shortcuts
            TryDeleteFile(StartMenuShortcutPath);
            TryDeleteFile(DesktopShortcutPath);

            // Remove HKCU Uninstall registry entry
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(UninstallRegPath, false);
            }
            catch { }

            if (!Directory.Exists(InstallDir))
                return;

            if (!runningInsideInstallDir)
            {
                TryDeleteDirectory(InstallDir);
            }
            else
            {
                // Delete everything except the currently executing binary; schedule hidden cleanup on exit
                string currentExe = Assembly.GetExecutingAssembly().Location;
                string[] files = Directory.GetFiles(InstallDir);
                for (int i = 0; i < files.Length; i++)
                {
                    if (!PathsEqual(files[i], currentExe))
                    {
                        TryDeleteFile(files[i]);
                    }
                }
                requiresDelayedSelfCleanup = true;
            }
        }

        public static void ScheduleSilentSelfCleanup()
        {
            try
            {
                string dir = InstallDir;
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "cmd.exe";
                psi.Arguments = string.Format("/C ping 127.0.0.1 -n 3 > nul & rmdir /S /Q \"{0}\"", dir);
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                Process.Start(psi);
            }
            catch { }
        }

        public static void LaunchInstalledApp()
        {
            if (File.Exists(InstalledAppExePath))
            {
                ProcessStartInfo psi = new ProcessStartInfo(InstalledAppExePath);
                psi.WorkingDirectory = InstallDir;
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
        }

        private static void CreateShortcut(string shortcutPath, string targetPath, string workingDir, string iconPath, string description)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
                throw new InvalidOperationException("Windows Script Host COM component unavailable.");

            object shell = Activator.CreateInstance(shellType);
            object shortcut = shellType.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                null,
                shell,
                new object[] { shortcutPath });

            Type scType = shortcut.GetType();
            scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { targetPath });
            scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { workingDir });
            scType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { description });
            if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath))
            {
                scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { iconPath + ",0" });
            }
            scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
        }

        private static bool IsRunningFromDirectory(string dirPath)
        {
            try
            {
                string currentDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                return PathsEqual(currentDir, dirPath);
            }
            catch
            {
                return false;
            }
        }

        private static bool PathsEqual(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            string fa = Path.GetFullPath(a).TrimEnd('\\');
            string fb = Path.GetFullPath(b).TrimEnd('\\');
            return string.Equals(fa, fb, StringComparison.OrdinalIgnoreCase);
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch { }
        }

        private static void TryDeleteDirectory(string path)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    if (Directory.Exists(path))
                        Directory.Delete(path, true);
                    return;
                }
                catch
                {
                    Thread.Sleep(150);
                }
            }
        }
    }
}
