using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace nr
{
    /// <summary>
    /// Keeps nr and its engine scripts current. A feed holds a newer nr.exe, the
    /// engine scripts, a version.txt naming the build, and a files.txt listing what else to fetch.
    /// The built-in feed is the GitHub repo's raw update/ folder (see DefaultFeed): a Release
    /// build stages update/ in the repo, and `git push` publishes it to every install. Override
    /// for one install by putting a folder, drive share or other URL in %AppData%\nr\feed.txt.
    /// Nothing is fetched from, or published to, anywhere else on its own.
    /// </summary>
    internal static class Updater
    {
        private static readonly string Data = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "nr");

        private static readonly string Exe = Assembly.GetExecutingAssembly().Location;
        private static readonly string ExeDir = Path.GetDirectoryName(Exe);

        /// <summary>This build's stamp, yyyyMMdd.HHmmss, so a later build always sorts after it.</summary>
        public static readonly string Version =
            Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";

        private static readonly string Folder = Path.Combine(Data, "update");

        /// <summary>Built-in feed: the repo's update/ folder served raw by GitHub. feed.txt overrides it.</summary>
        private const string DefaultFeed = "https://raw.githubusercontent.com/natqh/nr/main/update";

        public static event Action<string> Ready; // a newer build is downloaded and waiting for a restart

        private static string source;
        private static bool checking, installing;
        private static FileSystemWatcher watcher;

        public static void Start()
        {
            try { ClearAside(Exe); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            timer.Tick += (s, e) => Check();
            timer.Start();
            Watch();
            Check();
        }

        /// <summary>Windows says so the moment version.txt changes in a folder feed, so a local feed is noticed at once.</summary>
        private static void Watch()
        {
            try
            {
                string feed = Array.Find(Feeds(), f => !IsWeb(f));
                if (feed == null) return;
                Directory.CreateDirectory(feed);
                var soon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                soon.Tick += (s, e) => { soon.Stop(); Check(); };
                FileSystemEventHandler changed = (s, e) => soon.Dispatcher.BeginInvoke(new Action(() => { soon.Stop(); soon.Start(); }));
                watcher = new FileSystemWatcher(feed, "version.txt") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
                watcher.Changed += changed;
                watcher.Created += changed;
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception) { } // the look every 30 seconds still finds it
        }

        private static async void Check()
        {
            if (checking || installing) return;
            checking = true;
            string latest = null;
            foreach (string feed in Feeds())
            {
                try
                {
                    string version = (await Task.Run(() => ReadText(feed, "version.txt"))).Trim();
                    if (!IsVersion(version) || string.CompareOrdinal(version, latest ?? "") <= 0) continue;
                    latest = version;
                    source = feed;
                }
                catch (Exception) { } // nothing there yet, or it cannot be reached
            }
            checking = false;
            if (string.IsNullOrEmpty(latest) || string.CompareOrdinal(latest, Version) <= 0) return;
            Ready?.Invoke(latest);
        }

        /// <summary>Fetches every listed file and puts it in place, nr.exe included, then restarts.</summary>
        public static async Task Install()
        {
            if (installing) return;
            installing = true;
            string feed = source ?? Feeds()[0];
            string[] files = (await Task.Run(() => ReadText(feed, "files.txt")))
                .Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();

            foreach (string relative in files.Where(f => f != "nr.exe")) // the exe is swapped last, below
            {
                string to = Path.Combine(ExeDir, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                await Task.Run(() => Fetch(feed, relative, to + ".new"));
                File.Copy(to + ".new", to, true);
                File.Delete(to + ".new");
            }

            if (files.Contains("nr.exe"))
            {
                string fresh = Exe + ".new";
                await Task.Run(() => Fetch(feed, "nr.exe", fresh));
                string old = MoveAside(Exe);
                try { File.Move(fresh, Exe); }
                catch { File.Move(old, Exe); throw; }
                Process.Start(Exe, "--no-watch");
                Application.Current.Shutdown();
                return;
            }
            installing = false; // only the scripts changed: nothing to restart, the next game open picks them up
        }

        internal static string MoveAside(string exe)
        {
            for (int i = 0; ; i++)
            {
                string old = exe + ".old" + (i == 0 ? "" : i.ToString());
                try { File.Delete(old); }
                catch (UnauthorizedAccessException) when (i < 50) { continue; }
                catch (IOException) when (i < 50) { continue; }
                File.Move(exe, old);
                return old;
            }
        }

        internal static void ClearAside(string exe)
        {
            foreach (string old in Directory.GetFiles(Path.GetDirectoryName(exe), Path.GetFileName(exe) + ".old*"))
                try { File.Delete(old); } catch (UnauthorizedAccessException) { } catch (IOException) { }
        }

        /// <summary>feed.txt if it names one, otherwise the built-in GitHub feed.</summary>
        private static string[] Feeds()
        {
            string file = Path.Combine(Data, "feed.txt");
            string feed = File.Exists(file) ? File.ReadAllText(file).Trim() : "";
            return feed.Length > 0 ? new[] { feed } : new[] { DefaultFeed };
        }

        private static bool IsVersion(string text)
        {
            if (text.Length != 15 || text[8] != '.') return false;
            for (int i = 0; i < text.Length; i++) if (i != 8 && !char.IsDigit(text[i])) return false;
            return true;
        }

        private static bool IsWeb(string feed) => feed.StartsWith("http", StringComparison.OrdinalIgnoreCase);

        private static string ReadText(string feed, string name) =>
            IsWeb(feed) ? Web(web => web.DownloadString(Address(feed, name))) : File.ReadAllText(Path.Combine(feed, name));

        private static void Fetch(string feed, string name, string to)
        {
            if (IsWeb(feed)) Web(web => { web.DownloadFile(Address(feed, name), to); return 0; });
            else File.Copy(Path.Combine(feed, name), to, true);
            if (new FileInfo(to).Length == 0) throw new IOException("The update came through empty.");
        }

        private static T Web<T>(Func<WebClient, T> use)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            using (var web = new WebClient()) return use(web);
        }

        private static string Address(string feed, string name) => feed.TrimEnd('/') + "/" + name + "?t=" + DateTime.UtcNow.Ticks;
    }
}
