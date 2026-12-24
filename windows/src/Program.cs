using System;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace DeskPip
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool created;
            using (var single = new Mutex(true, "Local\\DeskPip.SingleInstance", out created))
            {
                if (!created)
                {
                    // Already running: poke the running Pip so it pops up instead of starting a second one.
                    try { EventWaitHandle.OpenExisting("Local\\DeskPip.Summon").Set(); } catch { }
                    return;
                }

                using (var summon = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\DeskPip.Summon"))
                {
                    ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;   // TLS 1.2 for Notion
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);

                    var app = new App();
                    ThreadPool.RegisterWaitForSingleObject(summon, delegate { app.Summon(); }, null, -1, false);
                    Application.Run(app.Mascot);
                }
            }
        }
    }
}
