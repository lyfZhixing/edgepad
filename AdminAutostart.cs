using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;

namespace EdgePad
{
    /// <summary>
    /// 管理员模式持久化：通过 Windows 任务计划程序创建「登录时触发 + 最高权限」的计划任务，
    /// 让 EdgePad 开机登录后静默以管理员权限启动（不弹 UAC），并把 HKCU Run 自启项移除避免双启。
    /// 关闭管理员模式时删除计划任务并恢复普通 HKCU Run 自启。
    /// </summary>
    public static class AdminAutostart
    {
        public const string TaskName = "EdgePadAdmin";

        private static int RunSchtasks(string arguments, out string output)
        {
            output = "";
            try
            {
                string schtasks = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
                if (!File.Exists(schtasks)) schtasks = "schtasks.exe";
                var psi = new ProcessStartInfo(schtasks, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) return -1;
                    // 并发读取 stdout/stderr 再 WaitForExit，避免管道缓冲区满死锁或绕过 6 秒超时
                    var outTask = Task.Run(() => { try { return p.StandardOutput.ReadToEnd(); } catch { return ""; } });
                    var errTask = Task.Run(() => { try { return p.StandardError.ReadToEnd(); } catch { return ""; } });
                    if (!p.WaitForExit(6000))
                    {
                        try { p.Kill(); } catch { }
                        output = "schtasks 执行超时";
                        return -2;
                    }
                    Task.WaitAll(new Task[] { outTask, errTask }, 1000);
                    string stdout = outTask.IsCompleted ? outTask.Result : "";
                    string stderr = errTask.IsCompleted ? errTask.Result : "";
                    output = ((stdout ?? "") + " " + (stderr ?? "")).Trim();
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                output = ex.Message;
                return -1;
            }
        }

        public static bool IsInstalled()
        {
            string output;
            return RunSchtasks("/Query /TN \"" + TaskName + "\"", out output) == 0;
        }

        private static string XmlEscape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&apos;");
        }

        private static string BuildTaskXml()
        {
            string userId = "";
            try { using (var id = WindowsIdentity.GetCurrent()) userId = id.Name ?? ""; } catch { }
            if (string.IsNullOrEmpty(userId)) userId = Environment.UserDomainName + "\\" + Environment.UserName;
            string exe = Autostart.ExePath ?? "";
            var sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-16\"?>");
            sb.AppendLine("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">");
            sb.AppendLine("  <RegistrationInfo>");
            sb.AppendLine("    <Description>EdgePad elevated autostart (managed by EdgePad)</Description>");
            sb.AppendLine("  </RegistrationInfo>");
            sb.AppendLine("  <Triggers>");
            sb.AppendLine("    <LogonTrigger>");
            sb.AppendLine("      <Enabled>true</Enabled>");
            sb.AppendLine("      <UserId>" + XmlEscape(userId) + "</UserId>");
            sb.AppendLine("    </LogonTrigger>");
            sb.AppendLine("  </Triggers>");
            sb.AppendLine("  <Principals>");
            sb.AppendLine("    <Principal id=\"Author\">");
            sb.AppendLine("      <UserId>" + XmlEscape(userId) + "</UserId>");
            sb.AppendLine("      <LogonType>InteractiveToken</LogonType>");
            sb.AppendLine("      <RunLevel>HighestAvailable</RunLevel>");
            sb.AppendLine("    </Principal>");
            sb.AppendLine("  </Principals>");
            sb.AppendLine("  <Settings>");
            sb.AppendLine("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>");
            sb.AppendLine("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
            sb.AppendLine("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
            sb.AppendLine("    <AllowHardTerminate>true</AllowHardTerminate>");
            sb.AppendLine("    <StartWhenAvailable>false</StartWhenAvailable>");
            sb.AppendLine("    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>");
            sb.AppendLine("    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>");
            sb.AppendLine("    <AllowStartOnDemand>true</AllowStartOnDemand>");
            sb.AppendLine("    <Enabled>true</Enabled>");
            sb.AppendLine("    <Hidden>false</Hidden>");
            sb.AppendLine("    <RunOnlyIfIdle>false</RunOnlyIfIdle>");
            sb.AppendLine("    <WakeToRun>false</WakeToRun>");
            sb.AppendLine("    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");
            sb.AppendLine("    <Priority>7</Priority>");
            sb.AppendLine("  </Settings>");
            sb.AppendLine("  <Actions Context=\"Author\">");
            sb.AppendLine("    <Exec>");
            sb.AppendLine("      <Command>" + XmlEscape(exe) + "</Command>");
            sb.AppendLine("      <Arguments>--tray</Arguments>");
            sb.AppendLine("    </Exec>");
            sb.AppendLine("  </Actions>");
            sb.AppendLine("</Task>");
            return sb.ToString();
        }

        /// <summary>创建/刷新登录提权计划任务；成功后移除 HKCU Run 自启项避免普通实例与提权实例双启。需要管理员权限。</summary>
        public static bool Enable(out string error)
        {
            error = "";
            string temp = null;
            try
            {
                temp = Path.Combine(Path.GetTempPath(), "EdgePadAdminTask-" + Guid.NewGuid().ToString("N") + ".xml");
                File.WriteAllText(temp, BuildTaskXml(), Encoding.Unicode);
                string output;
                int code = RunSchtasks("/Create /F /TN \"" + TaskName + "\" /XML \"" + temp + "\"", out output);
                if (code != 0)
                {
                    error = string.IsNullOrEmpty(output) ? ("schtasks 退出码 " + code) : output;
                    return false;
                }
                Autostart.Set(false); // 由提权计划任务接管自启，移除普通 Run 防止双启
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                try { if (temp != null && File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        /// <summary>删除提权计划任务（不处理 HKCU Run，由调用方按 StartWithWindows 决定是否恢复普通自启）。</summary>
        public static bool Disable(out string error)
        {
            error = "";
            if (!IsInstalled()) return true;
            string output;
            int code = RunSchtasks("/Delete /F /TN \"" + TaskName + "\"", out output);
            if (code != 0)
            {
                error = string.IsNullOrEmpty(output) ? ("schtasks 退出码 " + code) : output;
                return false;
            }
            return true;
        }

        /// <summary>
        /// 启动时对齐系统状态（仅管理员实例可执行）：
        /// - 开启管理员模式 + 开机启动：确保提权计划任务存在并指向当前 exe；
        /// - 关闭管理员模式，或关闭了开机启动：删除提权任务；若仍保留普通开机启动则恢复 HKCU Run。
        /// </summary>
        public static void SyncAtStartup(bool runAsAdministrator, bool startWithWindows)
        {
            try
            {
                if (runAsAdministrator)
                {
                    if (startWithWindows)
                    {
                        string err;
                        if (!Enable(out err))
                        {
                            // 计划任务创建失败时回退普通自启，避免丢失开机启动
                            Autostart.Set(true);
                            Log.Write("管理员登录自启任务创建失败：" + err);
                        }
                    }
                    else
                    {
                        string err;
                        if (!Disable(out err)) Log.Write("删除管理员登录自启任务失败：" + err);
                    }
                }
                else
                {
                    string err;
                    if (!Disable(out err)) Log.Write("删除管理员登录自启任务失败：" + err);
                    if (startWithWindows) Autostart.Set(true);
                    else Autostart.Set(false);
                }
            }
            catch (Exception ex)
            {
                Log.Write("对齐管理员自启状态异常：" + ex.Message);
            }
        }

        // ---- 从管理员进程以桌面普通用户令牌带参重启 ----

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint TOKEN_DUPLICATE = 0x0002;
        private const uint TOKEN_ASSIGN_PRIMARY = 0x0001;
        private const uint TOKEN_QUERY = 0x0008;
        private const uint TOKEN_ADJUST_DEFAULT = 0x0080;
        private const uint TOKEN_ADJUST_SESSIONID = 0x0100;
        private const int SecurityImpersonation = 2;
        private const int TokenPrimary = 1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX, dwY, dwXSize, dwYSize;
            public int dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DuplicateTokenEx(
            IntPtr hExistingToken, uint dwDesiredAccess, IntPtr lpTokenAttributes,
            int impersonationLevel, int tokenType, out IntPtr phNewToken);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessWithTokenW(
            IntPtr hToken, uint dwLogonFlags, string lpApplicationName, string lpCommandLine,
            uint dwCreationFlags, IntPtr lpEnvironment, string lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        /// <summary>
        /// 复制桌面 Shell（explorer.exe）的中完整性令牌并以普通权限带参启动目标程序。
        /// 相比直接传参给 explorer.exe，此方式能正确传递 --relaunch / --tray 等命令行参数。
        /// </summary>
        public static bool LaunchAsDesktopUser(string exePath, string arguments, out string error)
        {
            error = "";
            if (string.IsNullOrEmpty(exePath))
            {
                error = "未找到程序路径";
                return false;
            }

            IntPtr hShellProc = IntPtr.Zero;
            IntPtr hShellToken = IntPtr.Zero;
            IntPtr hPrimaryToken = IntPtr.Zero;
            PROCESS_INFORMATION pi = new PROCESS_INFORMATION();
            try
            {
                IntPtr shellWnd = GetShellWindow();
                if (shellWnd == IntPtr.Zero)
                {
                    error = "未找到桌面 Shell 窗口";
                    return false;
                }
                uint shellPid;
                GetWindowThreadProcessId(shellWnd, out shellPid);
                if (shellPid == 0)
                {
                    error = "获取桌面 Shell 进程失败";
                    return false;
                }
                hShellProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, shellPid);
                if (hShellProc == IntPtr.Zero)
                {
                    error = "OpenProcess 失败 err=" + Marshal.GetLastWin32Error();
                    return false;
                }
                if (!OpenProcessToken(hShellProc, TOKEN_DUPLICATE, out hShellToken))
                {
                    error = "OpenProcessToken 失败 err=" + Marshal.GetLastWin32Error();
                    return false;
                }
                uint desired = TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_QUERY
                             | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID;
                if (!DuplicateTokenEx(hShellToken, desired, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out hPrimaryToken))
                {
                    error = "DuplicateTokenEx 失败 err=" + Marshal.GetLastWin32Error();
                    return false;
                }

                string cmdLine = string.IsNullOrWhiteSpace(arguments)
                    ? ("\"" + exePath + "\"")
                    : ("\"" + exePath + "\" " + arguments.Trim());
                string workDir = null;
                try { workDir = Path.GetDirectoryName(exePath); } catch { }
                var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)) };

                if (!CreateProcessWithTokenW(hPrimaryToken, 0, exePath, cmdLine, 0, IntPtr.Zero, workDir, ref si, out pi))
                {
                    error = "CreateProcessWithTokenW 失败 err=" + Marshal.GetLastWin32Error();
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
                if (hPrimaryToken != IntPtr.Zero) CloseHandle(hPrimaryToken);
                if (hShellToken != IntPtr.Zero) CloseHandle(hShellToken);
                if (hShellProc != IntPtr.Zero) CloseHandle(hShellProc);
            }
        }
    }
}
