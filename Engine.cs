using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace nr
{
    /// <summary>
    /// Runs engine\autoload.py (it waits for the headset on wifi, roots it, starts frida-server and
    /// loads the scripts whenever Gorilla Tag opens) and sends setting changes to the game over adb.
    /// </summary>
    internal sealed class Engine
    {
        public event Action<string> Line;   // a line the watcher printed (any thread)
        public event Action Exited;         // the watcher ended (any thread)

        private Process watcher;
        private readonly object gate = new object();

        public static string Folder => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "engine");

        public bool Running
        {
            get { lock (gate) return watcher != null && !watcher.HasExited; }
        }

        public void ClearLogcat(string address)
        {
            Task.Run(() =>
            {
                try
                {
                    var p = Process.Start(new ProcessStartInfo("adb", "-s " + address + " logcat -b main,system,crash,events -c")
                        { CreateNoWindow = true, UseShellExecute = false });
                    p?.WaitForExit(5000);
                }
                catch (Exception) { }
            });
        }

        /// <summary>Null when it started, otherwise what is wrong.</summary>
        public string Start(string address)
        {
            lock (gate)
            {
                if (watcher != null && !watcher.HasExited) return null;
                string script = Path.Combine(Folder, "autoload.py");
                if (!File.Exists(script)) return "engine\\autoload.py is missing next to the program";
                var info = new ProcessStartInfo("python", "-u \"" + script + "\" " + address)
                {
                    WorkingDirectory = Folder,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                info.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
                info.EnvironmentVariables["PYTHONUNBUFFERED"] = "1";
                try
                {
                    var p = new Process { StartInfo = info, EnableRaisingEvents = true };
                    p.OutputDataReceived += (s, e) => { if (e.Data != null) Line?.Invoke(e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) Line?.Invoke(e.Data); };
                    p.Exited += (s, e) => Exited?.Invoke();
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    watcher = p;
                    return null;
                }
                catch (Exception ex)
                {
                    return "could not start python: " + ex.Message;
                }
            }
        }

        /// <summary>Ends the watcher and the adb log it started.</summary>
        public void Stop()
        {
            Process p;
            lock (gate) { p = watcher; watcher = null; }
            if (p == null) return;
            try
            {
                if (!p.HasExited)
                {
                    var kill = Process.Start(new ProcessStartInfo("taskkill", "/PID " + p.Id + " /T /F")
                        { CreateNoWindow = true, UseShellExecute = false });
                    kill?.WaitForExit(3000);
                }
            }
            catch (Exception) { }
        }

        /// <summary>Sets every value in the running game. Failing is fine: they are sent again once it loads.</summary>
        public void Push(Settings settings)
        {
            string address = settings.Address, command = settings.PropCommand();
            Task.Run(() =>
            {
                try
                {
                    var p = Process.Start(new ProcessStartInfo("adb", "-s " + address + " shell \"" + command + "\"")
                        { CreateNoWindow = true, UseShellExecute = false });
                    p?.WaitForExit(8000);
                }
                catch (Exception) { }
            });
        }
    }
}
