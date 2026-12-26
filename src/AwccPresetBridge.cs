using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace HardwareDeck
{
    internal sealed class AwccPresetBridge : IDisposable
    {
        internal static readonly string Executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Alienware\Alienware Command Center\AWCC\AWCC.exe");
        internal static Process OwnedFrontend;
        static readonly object ownedLock = new object ();
        static bool stopping;
        static readonly object availabilityLock = new object ();
        static DateTime nextAvailabilityCheck;
        static string availabilityIssue;
        internal static string AvailabilityIssue
        {
            get
            {
                lock (availabilityLock)
                {
                    if (DateTime.UtcNow >= nextAvailabilityCheck)
                    {
                        availabilityIssue = CheckInstallation();
                        nextAvailabilityCheck = DateTime.UtcNow.AddSeconds(30);
                    }

                    return availabilityIssue;
                }
            }
        }

        // This is only the frontend preflight. The live UI contract is checked
        // again in the worker before it can apply a profile.
        internal static string FrontendIssue(string product, string fileVersion)
        {
            Version version;
            if (product != "Alienware Command Center" || !Version.TryParse(fileVersion, out version) ||
                version.Revision < 0)
                return "AWCC product or version could not be verified";
            if (version.Major != 6 || version < new Version(6, 14, 105, 0))
                return "AWCC " + version + " needs a frontend compatibility check";
            return null;
        }

        static string CheckInstallation()
        {
            try
            {
                if (!File.Exists(Executable))
                    return "AWCC frontend is not installed";
                var info = FileVersionInfo.GetVersionInfo(Executable);
                return FrontendIssue(info.ProductName, info.FileVersion);
            }
            catch
            {
                return "AWCC installation could not be verified";
            }
        }

        IntPtr desktop;
        ProcessJob job;
        bool hidden;
        Process frontend;
        IntPtr window;
        readonly IntPtr caller;
        readonly int callerProcess;
        internal AwccPresetBridge(IntPtr caller, int callerProcess)
        {
            this.caller = caller;
            this.callerProcess = callerProcess;
        }

        internal void Apply(int preset, Action beforeInvoke)
        {
            if (!PresetPolicy.IsCooling(preset))
                throw new InvalidOperationException("Unsupported AWCC preset");
            ApplyNamed(PresetPolicy.Name(preset), beforeInvoke);
        }

        AutomationElement FindPresetList()
        {
            EnsureFrontend();
            var timer = Stopwatch.StartNew();
            AutomationElement list = null;
            while (timer.ElapsedMilliseconds < 40000)
            {
                ThrowIfStopping();
                if (frontend.HasExited)
                    throw new InvalidOperationException("AWCC exited before its preset controls became available");
                window = FindWindow(frontend.Id, desktop);
                if (window != IntPtr.Zero)
                {
                    try
                    {
                        var root = AutomationElement.FromHandle(window);
                        var lists = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "PredefinedProfilesList"));
                        if (lists.Count > 1)
                            throw new InvalidOperationException("AWCC exposed multiple preset lists");
                        if (lists.Count == 1)
                        {
                            list = lists[0];
                            if (list.Current.ControlType != ControlType.List || list.Current.ProcessId != frontend.Id)
                                throw new InvalidOperationException("AWCC preset list identity changed");
                            break;
                        }

                        // Never navigate an existing user-owned AWCC page: it may
                        // contain unsaved edits. Only our isolated frontend is navigated.
                        if (!hidden)
                            throw new InvalidOperationException("AWCC needs its Dashboard or Performance page open");
                        var dashboard = Find(root, AutomationElement.AutomationIdProperty, "DASHBOARD", ControlType.ListItem);
                        object selection;
                        if (dashboard != null && dashboard.TryGetCurrentPattern(SelectionItemPattern.Pattern, out selection))
                            ((SelectionItemPattern)selection).Select();
                    }
                    catch (ElementNotAvailableException)
                    {
                    } // Splash-to-main-window replacement.
                }

                Thread.Sleep(300);
            }

            if (list == null)
                throw new InvalidOperationException("AWCC preset controls did not become available in the background");
            return list;
        }

        internal static bool HasPresetLayout(string[] names, string target)
        {
            return names != null && PresetPolicy.CoolingModes.All(id =>
                names.Count(name => name == PresetPolicy.Name(id)) == 1) &&
                (target == "Custom" ? names.Count(name => name == target) == 1 :
                    PresetPolicy.CoolingModes.Any(id => PresetPolicy.Name(id) == target));
        }

        AutomationElement RequirePresetItem(AutomationElement list, string name)
        {
            var items = list.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))
                .Cast<AutomationElement>().ToArray();
            var names = items.Select(candidate => candidate.Current.Name).ToArray();
            if (!HasPresetLayout(names, name))
                throw new InvalidOperationException("AWCC preset layout changed or is ambiguous");
            var item = items[Array.IndexOf(names, name)];
            if (item.Current.ProcessId != frontend.Id || !item.Current.IsEnabled)
                throw new InvalidOperationException(name + " is unavailable in AWCC");
            object pattern;
            if (!item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern) ||
                !item.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
                throw new InvalidOperationException("AWCC preset selection or click action is unavailable");
            return item;
        }

        void ApplyNamed(string name, Action beforeInvoke)
        {
            var list = FindPresetList();
            if (!hidden)
            {
                object wp;
                var root = AutomationElement.FromHandle(window);
                if (!IsIconic(window))
                {
                    if (!root.TryGetCurrentPattern(WindowPattern.Pattern, out wp))
                        throw new InvalidOperationException("AWCC cannot be minimized safely");
                    ((WindowPattern)wp).SetWindowVisualState(WindowVisualState.Minimized);
                }

                if (!IsIconic(window))
                    throw new InvalidOperationException("AWCC must stay minimized");
            }

            RequirePresetItem(list, name);
            ThrowIfStopping();
            if (beforeInvoke != null)
                beforeInvoke();
            // A cooling change can refresh the list while the callback runs.
            var item = RequirePresetItem(list, name);
            if (((SelectionItemPattern)item.GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected)
                return; // Hardware verifier still decides success.
            ThrowIfStopping();
            try
            {
                Invoke(item);
            }
            finally
            {
                RestoreCallerFocus();
            }

            if (!hidden && !IsIconic(window))
                throw new InvalidOperationException("AWCC unexpectedly restored its window");
        }

        // OC02 is only exposed by AWCC's native Custom CPU editor. The private
        // frontend avoids touching a user's unsaved settings or showing popups.
        internal void ApplyOc02(Action beforeCustom, Action requirePerformance, Action settlePerformance)
        {
            EnsureFrontend();
            if (!hidden)
                throw new InvalidOperationException("Close AWCC before selecting OC02 so its CPU editor can run in the background");
            AutomationElement root = null;
            WaitForUi(delegate
            {
                window = FindWindow(frontend.Id, desktop);
                if (window == IntPtr.Zero)
                    return false;
                root = AutomationElement.FromHandle(window);
                var menu = Find(root, AutomationElement.AutomationIdProperty, "PERFORMANCE", ControlType.ListItem);
                if (menu == null)
                    return false;
                ((SelectionItemPattern)menu.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                return true;
            }, 40000, "AWCC Performance page is unavailable");
            AutomationElement toggle = null;
            ToggleState original = ToggleState.Indeterminate;
            try
            {
                WaitForUi(delegate
                {
                    toggle = Find(root, AutomationElement.AutomationIdProperty, "_performanceThermalToggle", ControlType.Button);
                    return toggle != null;
                }, 10000, "AWCC performance view is unavailable");
                var view = (TogglePattern)toggle.GetCurrentPattern(TogglePattern.Pattern);
                original = view.Current.ToggleState;
                if (toggle.Current.Name == "PERFORMANCE")
                    view.Toggle();
                else if (toggle.Current.Name != "THERMAL")
                    throw new InvalidOperationException("AWCC performance view changed");
                AutomationElement cpu = null, advanced = null;
                WaitForUi(() => Find(root, AutomationElement.NameProperty, "Cpu Overview", ControlType.Group) != null,
                    5000, "AWCC CPU overview is unavailable");
                ApplyNamed("Custom", beforeCustom);
                WaitForUi(delegate
                {
                    cpu = Find(root, AutomationElement.NameProperty, "Cpu Overview", ControlType.Group);
                    advanced = cpu == null ? null : Find(cpu, AutomationElement.AutomationIdProperty, "AdvancedViewButton", ControlType.Button);
                    return advanced != null && advanced.Current.IsEnabled;
                }, 10000, "AWCC CPU editor is unavailable");
                Invoke(advanced);
                settlePerformance();
                AutomationElement combo = null;
                WaitForUi(delegate
                {
                    combo = Find(cpu, AutomationElement.NameProperty, "Custom Presets", ControlType.ComboBox);
                    return combo != null && combo.Current.IsEnabled;
                }, 5000, "AWCC CPU preset selector is unavailable");
                var expand = (ExpandCollapsePattern)combo.GetCurrentPattern(ExpandCollapsePattern.Pattern);
                expand.Expand();
                AutomationElement choice = null;
                WaitForUi(delegate
                {
                    choice = Find(combo, AutomationElement.NameProperty, "OC2", ControlType.ListItem);
                    return choice != null && choice.Current.IsEnabled;
                }, 5000, "AWCC does not expose the OC2 preset");
                ((SelectionItemPattern)choice.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                expand.Collapse();
                AutomationElement save = null;
                WaitForUi(delegate
                {
                    save = Find(cpu, AutomationElement.AutomationIdProperty, "_saveButton", ControlType.Button);
                    return save != null && save.Current.Name == "SAVE";
                }, 5000, "AWCC did not accept the predefined OC2 selection");
                requirePerformance();
                // A previously saved OC2 may already be active after entering
                // Custom; final hardware readback still determines success.
                if (save.Current.IsEnabled)
                    Invoke(save);
            }
            finally
            {
                try
                {
                    if (toggle != null && original != ToggleState.Indeterminate)
                    {
                        var p = (TogglePattern)toggle.GetCurrentPattern(TogglePattern.Pattern);
                        if (p.Current.ToggleState != original)
                            p.Toggle();
                    }
                }
                catch
                {
                }
            }
        }

        AutomationElement Find(AutomationElement root, AutomationProperty property, string value, ControlType type)
        {
            var matches = root.FindAll(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(property, value), new PropertyCondition(AutomationElement.ControlTypeProperty, type)));
            if (matches.Count == 0)
                return null;
            if (matches.Count != 1 || matches[0].Current.ProcessId != frontend.Id)
                throw new InvalidOperationException("AWCC control identity changed: " + value);
            return matches[0];
        }

        static void Invoke(AutomationElement element)
        {
            ThrowIfStopping();
            ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        }

        static void WaitForUi(Func<bool> ready, int timeout, string failure)
        {
            var timer = Stopwatch.StartNew();
            do
            {
                ThrowIfStopping();
                try
                {
                    if (ready())
                        return;
                }
                catch (ElementNotAvailableException)
                {
                }

                Thread.Sleep(150);
            }
            while (timer.ElapsedMilliseconds < timeout);
            throw new InvalidOperationException(failure);
        }

        void EnsureFrontend()
        {
            ThrowIfStopping();
            if (frontend != null && !frontend.HasExited)
                return;
            var issue = CheckInstallation();
            if (issue != null)
                throw new InvalidOperationException(issue);
            var candidates = new List<Process>();
            foreach (var process in Process.GetProcessesByName("AWCC"))
            {
                try
                {
                    if (string.Equals(process.MainModule.FileName, Executable, StringComparison.OrdinalIgnoreCase))
                        candidates.Add(process);
                    else
                        process.Dispose();
                }
                catch
                {
                    process.Dispose();
                    throw new InvalidOperationException("Cannot verify the running AWCC process");
                }
            }

            if (candidates.Count > 1)
            {
                foreach (var p in candidates)
                    p.Dispose();
                throw new InvalidOperationException("Multiple AWCC frontends are running");
            }

            if (candidates.Count == 1)
            {
                frontend = candidates[0];
                if (FindWindow(frontend.Id, IntPtr.Zero) == IntPtr.Zero)
                    throw new InvalidOperationException("AWCC is starting or is on another desktop; retry shortly");
                return;
            }

            // Windows desktop isolation prevents splash, main, and modal windows
            // from appearing on the user's input desktop, including cold startup.
            // This does not change the input desktop and grants no extra privileges.
            ThrowIfStopping();
            string name = "HardwareDeck-AWCC-" + Guid.NewGuid().ToString("N");
            desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0xC3, IntPtr.Zero);
            if (desktop == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot create AWCC background desktop");
            if (!SetThreadDesktop(desktop))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot bind the AWCC worker desktop");
            hidden = true;
            job = new ProcessJob("Cannot isolate the temporary AWCC process lifetime");
            var start = new StartupInfo
            {
                cb = Marshal.SizeOf(typeof(StartupInfo)),
                lpDesktop = name
            };
            ProcessInformation info;
            ThrowIfStopping();
            if (!CreateProcess(Executable, null, IntPtr.Zero, IntPtr.Zero, false, 4, IntPtr.Zero, Path.GetDirectoryName(Executable), ref start, out info))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "AWCC background startup failed");
            try
            {
                frontend = Process.GetProcessById(info.dwProcessId);
                if (frontend.Handle == IntPtr.Zero)
                    throw new InvalidOperationException("Cannot retain the temporary frontend process handle");
                lock (ownedLock)
                {
                    ThrowIfStopping();
                    OwnedFrontend = frontend;
                }

                job.Assign(info.hProcess, "Cannot track the temporary AWCC process");
                ThrowIfStopping();
                if (ResumeThread(info.hThread) == uint.MaxValue)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot start the AWCC background frontend");
            }
            catch
            {
                // Even failures before managed Process/job ownership must terminate
                // the suspended process through the exact handle we created.
                TerminateProcess(info.hProcess, 1);
                throw;
            }
            finally
            {
                CloseHandle(info.hThread);
                CloseHandle(info.hProcess);
            }
        }

        void RestoreCallerFocus()
        {
            if (hidden || caller == IntPtr.Zero || !IsWindowVisible(caller) || IsIconic(caller))
                return;
            uint owner;
            GetWindowThreadProcessId(GetForegroundWindow(), out owner);
            uint callerOwner;
            GetWindowThreadProcessId(caller, out callerOwner);
            if (callerOwner == callerProcess && frontend != null && owner == frontend.Id)
            {
                try
                {
                    AutomationElement.FromHandle(caller).SetFocus();
                }
                catch
                {
                }
            }
        }

        internal static void StopOwnedFrontend()
        {
            Process owned;
            lock (ownedLock)
            {
                stopping = true;
                owned = OwnedFrontend;
                OwnedFrontend = null;
            }

            if (owned != null)
            {
                try
                {
                    if (!owned.HasExited)
                        owned.Kill();
                }
                catch
                {
                }
            }
        }

        internal static void ThrowIfStopping()
        {
            lock (ownedLock)
            {
                if (stopping)
                    throw new OperationCanceledException("AWCC background operation stopped");
            }
        }

        public void Dispose()
        {
            RestoreCallerFocus();
            // Only the transient frontend started by this worker is closed. The
            // Dell services and any existing user-owned frontend are retained.
            StopOwnedFrontend();
            if (frontend != null)
                frontend.Dispose();
            if (job != null)
                job.Dispose();

            if (desktop != IntPtr.Zero)
            {
                CloseDesktop(desktop);
                desktop = IntPtr.Zero;
            }
        }

        static IntPtr FindWindow(int pid, IntPtr desktop)
        {
            var matches = new List<IntPtr>();
            EnumWindow callback = delegate (IntPtr handle, IntPtr unused)
            {
                uint owner;
                GetWindowThreadProcessId(handle, out owner);
                if (owner == pid)
                {
                    var text = new StringBuilder(256);
                    GetWindowText(handle, text, text.Capacity);
                    if (text.ToString() == "Alienware Command Center")
                        matches.Add(handle);
                }

                return true;
            };
            if (desktop == IntPtr.Zero)
                EnumWindows(callback, IntPtr.Zero);
            else
                EnumDesktopWindows(desktop, callback, IntPtr.Zero);
            return matches.Count == 1 ? matches[0] : IntPtr.Zero;
        }

        delegate bool EnumWindow(IntPtr handle, IntPtr parameter);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct StartupInfo
        {
            public int cb;
            public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInformation
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint ResumeThread(IntPtr thread);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr devmode, int flags, uint access, IntPtr security);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SetThreadDesktop(IntPtr desktop);
        [DllImport("user32.dll")]
        static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll")]
        static extern bool EnumDesktopWindows(IntPtr desktop, EnumWindow callback, IntPtr parameter);
        [DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindow callback, IntPtr parameter);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")]
        static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcess(string file, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity, bool inherit, int flags, IntPtr environment, string directory, ref StartupInfo start, out ProcessInformation info);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool TerminateProcess(IntPtr process, uint exitCode);
    }
}
