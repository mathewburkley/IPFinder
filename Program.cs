using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace IPFinder
{
    static class Program
    {
        public const string Version = "2.3";   // bump on every push, and add a CHANGELOG.md section (see AGENTS.md)

        // This version's notes from CHANGELOG.md (embedded in the .exe), for Help → About.
        public static string WhatsNew()
        {
            try
            {
                using (var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("CHANGELOG.md"))
                using (var r = new System.IO.StreamReader(s))
                {
                    var lines = r.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r'));
                    var section = lines.SkipWhile(l => !l.StartsWith("## " + Version + " "))   // find "## 1.1 (date)"
                                       .Skip(1)
                                       .TakeWhile(l => !l.StartsWith("## "))                  // stop at the next version
                                       .Where(l => l.Trim().Length > 0).ToList();
                    // A single group needs only the dialog's "What's new" heading.
                    bool grouped = section.Count(l => l.StartsWith("### ")) > 1;
                    var notes = section.Where(l => grouped || !l.StartsWith("### "))
                                       .Select(l => l.StartsWith("### ") ? "\n" + l.Substring(4)
                                                  : l.StartsWith("- ") ? "• " + l.Substring(2) : l);
                    return string.Join("\n", notes).Trim();
                }
            }
            catch { return ""; }
        }
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        static bool IsAdmin()
        {
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }

        [STAThread]
        static int Main(string[] args)
        {
            // Developer self-test: IPFinder.exe --parse capture.pcapng
            int pi = Array.IndexOf(args, "--parse");
            if (pi >= 0 && pi + 1 < args.Length)
            {
                var t = new DeviceTable();
                if (pi + 2 < args.Length) t.SetOwn(new[] { args[pi + 2] }, new string[0]);
                System.Collections.Generic.List<string> names;
                var frames = PcapReader.Read(args[pi + 1], out names);
                foreach (var f in frames) Analyzer.Frame(f.Data, t);
                Console.WriteLine("frames: " + frames.Count);
                foreach (var d in t.Snapshot())
                    Console.WriteLine(d.Mac + " | " + d.Vendor + " | ip=" + d.PrimaryIp + " others=" + string.Join(",", d.OtherIps) + " | looking=" + string.Join(",", d.Looking.Keys) +
                        " | dhcp=" + d.Dhcp + " | names=" + string.Join(" / ", d.Names) + " | via=" + string.Join(",", d.Methods));
                return 0;
            }

            bool demo = args.Contains("--demo");
            NetConfig.DemoMode = demo;
            Log.Init();

            if (!demo && U.IsWindows && !IsAdmin())
            {
                try
                {
                    Process.Start(new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = true, Verb = "runas", Arguments = string.Join(" ", args) });
                }
                catch
                {
                    MessageBox.Show("IP Finder needs administrator rights to listen on the Ethernet port.\n\nRun it again and choose Yes when Windows asks.", "IP Finder", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return 0;
            }

            bool created;
            using (var mutex = new Mutex(true, "Local\\IPFinder.SingleInstance", out created))
            {
                if (!created && !demo)
                {
                    MessageBox.Show("IP Finder is already running.", "IP Finder", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }
                if (U.IsWindows) { try { SetProcessDPIAware(); } catch { } }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += (s, e) => Log.Write("UI error: " + e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    Log.Write("FATAL: " + e.ExceptionObject);
                    try { if (!demo && Pktmon.Available) { string o; Proc.Run(Pktmon.Exe, "stop", 10000, out o); } } catch { }
                    try { if (NetConfig.Pending && !demo) NetConfig.Restore(); } catch { }
                };
                Application.Run(new MainForm(demo));
            }
            return 0;
        }
    }
}
