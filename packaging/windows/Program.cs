// Entry point of PowerGlance.exe. Takes the same switches as PowerGlance.ps1, plus -Exit for the installer.
using System;
using System.Linq;
using System.Reflection;

namespace PowerGlance
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Func<string, bool> has = delegate(string name) { return args.Any(a => a.TrimStart('-', '/').Equals(name, StringComparison.OrdinalIgnoreCase)); };
            if (has("Exit")) return Launcher.Exit() ? 0 : 1;
            if (has("Test"))
            {
                string[] result = SelfTest.Run();
                foreach (string line in result) Console.WriteLine(line);
                return result.Any(l => l.StartsWith("FAIL")) ? 1 : 0;
            }
            if (has("Scan")) { foreach (string line in Launcher.Scan()) Console.WriteLine(line); return 0; }

            Launcher.StartupCommand = "\"" + Assembly.GetExecutingAssembly().Location + "\" -Quiet";
            Launcher.Run(has("Quiet"));
            return 0;
        }
    }
}
