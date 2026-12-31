using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace nr
{
    /// <summary>What the sliders hold, kept in %AppData%\nr\settings.ini between runs.</summary>
    internal sealed class Settings
    {
        public string Address = "192.168.0.152:5555"; // the headset on wifi
        public double Arm = 1.0;    // arm length, 1 = normal
        public double Pred = 100;   // controller prediction, ms
        public double Psa = 6;      // forward speed while the left stick is held, m/s, 0 = off
        public double Lift = 14;    // top upward speed while B is held, m/s, 0 = off

        private static string PathOf() => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "nr", "settings.ini");

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                foreach (string line in File.ReadAllLines(PathOf()))
                {
                    int eq = line.IndexOf('=');
                    if (eq < 1) continue;
                    string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                    double number;
                    bool isNumber = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
                    switch (key)
                    {
                        case "address": if (value.Length > 0) s.Address = value; break;
                        case "arm": if (isNumber) s.Arm = number; break;
                        case "pred": if (isNumber) s.Pred = number; break;
                        case "psa": if (isNumber) s.Psa = number; break;
                        case "lift": if (isNumber) s.Lift = number; break;
                    }
                }
            }
            catch (IOException) { }   // no file yet
            catch (UnauthorizedAccessException) { }
            return s;
        }

        public void Save()
        {
            try
            {
                string file = PathOf();
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
                var lines = new List<string>
                {
                    "address=" + Address,
                    "arm=" + Arm.ToString("0.###", CultureInfo.InvariantCulture),
                    "pred=" + Pred.ToString("0.###", CultureInfo.InvariantCulture),
                    "psa=" + Psa.ToString("0.###", CultureInfo.InvariantCulture),
                    "lift=" + Lift.ToString("0.###", CultureInfo.InvariantCulture)
                };
                File.WriteAllLines(file, lines);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>The adb shell command that hands every value to the scripts in the game.</summary>
        public string PropCommand()
        {
            Func<double, string> n = v => v.ToString("0.###", CultureInfo.InvariantCulture);
            return "setprop debug.gtag.arm " + n(Math.Max(Arm, 0.5)) +
                   "; setprop debug.gtag.pred " + n(Math.Max(Pred, 0)) +
                   "; setprop debug.gtag.psa " + n(Math.Max(Psa, 0)) +
                   "; setprop debug.gtag.lift " + n(Math.Max(Lift, 0));
        }
    }
}
