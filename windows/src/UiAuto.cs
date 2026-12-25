using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
#if UIA
using System.Windows.Automation;
#endif

namespace DeskPip
{
    // Windows UI Automation (optional build, like GSMTC): reads the visible text of the app you're in
    // (R3) and presses Answer/Decline buttons in Phone Link / WhatsApp (R4, best effort).
    // Every call runs on a worker thread with a time limit, so a slow app can't freeze Pip.
    static class UiAuto
    {
#if UIA
        public static readonly bool Available = true;
#else
        public static readonly bool Available = false;
#endif

        static T Limited<T>(Func<T> work, int ms, T fallback)
        {
            T result = fallback;
            var t = new Thread(delegate () { try { result = work(); } catch { } }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
            return t.Join(ms) ? result : fallback;
        }

        // Visible text of a window (documents, browser pages, editors), up to maxChars.
        public static string VisibleText(IntPtr hwnd, int maxChars)
        {
#if UIA
            if (hwnd == IntPtr.Zero) return "";
            return Limited(delegate
            {
                var root = AutomationElement.FromHandle(hwnd);
                var sb = new StringBuilder();
                // 1) a document with a text pattern: take what's on screen
                var docs = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                foreach (AutomationElement d in docs)
                {
                    object p;
                    if (!d.TryGetCurrentPattern(TextPattern.Pattern, out p)) continue;
                    var tp = (TextPattern)p;
                    try
                    {
                        foreach (var r in tp.GetVisibleRanges()) { sb.Append(r.GetText(maxChars - sb.Length)).Append('\n'); if (sb.Length >= maxChars) break; }
                    }
                    catch { }
                    if (sb.Length < 40) { try { sb.Append(tp.DocumentRange.GetText(maxChars - sb.Length)); } catch { } }
                    if (sb.Length >= 200) break;
                }
                // 2) otherwise collect the names of visible text elements
                if (sb.Length < 40)
                {
                    var texts = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
                    int n = 0;
                    foreach (AutomationElement t in texts)
                    {
                        if (++n > 400 || sb.Length >= maxChars) break;
                        try
                        {
                            if (t.Current.IsOffscreen) continue;
                            string s = t.Current.Name;
                            if (!string.IsNullOrWhiteSpace(s)) sb.Append(s.Trim()).Append('\n');
                        }
                        catch { }
                    }
                }
                string all = sb.ToString().Trim();
                return all.Length > maxChars ? all.Substring(0, maxChars) : all;
            }, 4000, "");
#else
            return "";
#endif
        }

        // Presses the first button whose name contains one of `names`, inside top-level windows whose
        // process name contains `processHint` (or any window when null). Returns true when pressed.
        public static bool Press(string processHint, string[] names, int ms)
        {
#if UIA
            return Limited(delegate
            {
                var wins = AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition);
                foreach (AutomationElement w in wins)
                {
                    try
                    {
                        if (processHint != null)
                        {
                            string pn = ProcName(w.Current.ProcessId);
                            if (pn.IndexOf(processHint, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        }
                        var buttons = w.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                        foreach (AutomationElement b in buttons)
                        {
                            string n = b.Current.Name ?? "";
                            foreach (string want in names)
                            {
                                if (n.IndexOf(want, StringComparison.OrdinalIgnoreCase) < 0) continue;
                                object ip;
                                if (b.TryGetCurrentPattern(InvokePattern.Pattern, out ip)) { ((InvokePattern)ip).Invoke(); return true; }
                            }
                        }
                    }
                    catch { }
                }
                return false;
            }, ms, false);
#else
            return false;
#endif
        }

        // True when the window shows a button whose name starts with these words.
        public static bool HasButton(IntPtr hwnd, string start, int ms)
        {
#if UIA
            return Limited(delegate
            {
                foreach (AutomationElement b in AutomationElement.FromHandle(hwnd).FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)))
                    if ((b.Current.Name ?? "").StartsWith(start, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }, ms, false);
#else
            return false;
#endif
        }

        static string ProcName(int pid)
        {
            try { using (var p = System.Diagnostics.Process.GetProcessById(pid)) return p.ProcessName; }
            catch { return ""; }
        }
    }
}
