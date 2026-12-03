using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace AbsorberServiceTool
{
    internal sealed class CoreRunner
    {
        private readonly string _baseDir;
        private readonly string _corePath;
        private readonly string _workDir;

        public string WorkDirectory { get { return _workDir; } }

        public CoreRunner()
        {
            _baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AbsorberServiceTool");
            _corePath = Path.Combine(_baseDir, "core", "AbsorberServiceCore.exe");
            _workDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AbsorberServiceTool");
            Directory.CreateDirectory(Path.GetDirectoryName(_corePath));
            Directory.CreateDirectory(_workDir);
            EnsureCore();
        }

        private void EnsureCore()
        {
            using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream("AbsorberServiceCore.exe"))
            {
                if (input == null)
                    throw new InvalidOperationException("Вбудоване USB-ядро не знайдено у ресурсах програми.");

                bool write = true;
                if (File.Exists(_corePath))
                {
                    try { write = new FileInfo(_corePath).Length != input.Length; }
                    catch { write = true; }
                }
                if (!write) return;

                using (var output = new FileStream(_corePath, FileMode.Create, FileAccess.Write, FileShare.Read))
                    input.CopyTo(output);
            }
        }

        public async Task<CoreResult> RunAsync(params string[] args)
        {
            var psi = new ProcessStartInfo
            {
                FileName = _corePath,
                Arguments = JoinArguments(args),
                WorkingDirectory = _workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using (var p = new Process { StartInfo = psi })
            {
                if (!p.Start()) throw new InvalidOperationException("Не вдалося запустити USB-ядро.");
                var stdout = p.StandardOutput.ReadToEndAsync();
                var stderr = p.StandardError.ReadToEndAsync();
                await Task.Run(() => p.WaitForExit()).ConfigureAwait(false);
                await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
                return new CoreResult { ExitCode = p.ExitCode, StdOut = stdout.Result, StdErr = stderr.Result };
            }
        }

        private static string JoinArguments(IEnumerable<string> args)
        {
            var parts = new List<string>();
            foreach (var arg in args)
            {
                if (arg == null) continue;
                var s = arg;
                if (s.Length == 0 || s.IndexOfAny(new[] { ' ', '\t', '"' }) >= 0)
                    s = "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
                parts.Add(s);
            }
            return string.Join(" ", parts.ToArray());
        }

        public async Task<List<PrinterDevice>> ListDevicesAsync()
        {
            var r = await RunAsync("--list");
            if (r.ExitCode != 0) throw new InvalidOperationException(ExtractError(r));
            return ParseDevices(r.StdOut);
        }

        public async Task<List<string>> ListProfilesAsync()
        {
            var r = await RunAsync("--profiles");
            if (r.ExitCode != 0) throw new InvalidOperationException(ExtractError(r));
            var result = new List<string>();
            using (var sr = new StringReader(r.StdOut ?? ""))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (line.Length == 0 || line.StartsWith("Absorber Service Tool") || line.StartsWith("Maintenance note:")) continue;
                    int p = line.IndexOf(' ');
                    string name = p > 0 ? line.Substring(0, p).Trim() : line;
                    if (!string.IsNullOrWhiteSpace(name)) result.Add(name);
                }
            }
            return result;
        }

        public async Task<Tuple<PrinterInfo, CoreResult>> ReadInfoAsync(int device, string modelOverride, bool trace)
        {
            var args = new List<string> { "--info", "--device", device.ToString(CultureInfo.InvariantCulture) };
            AddModelTrace(args, modelOverride, trace);
            var r = await RunAsync(args.ToArray());
            if (r.ExitCode != 0) throw new InvalidOperationException(ExtractError(r));
            return Tuple.Create(ParseInfo(r.StdOut), r);
        }

        public async Task<CoreResult> DumpAsync(int device, string modelOverride, bool trace)
        {
            var args = new List<string> { "--dump", "--device", device.ToString(CultureInfo.InvariantCulture) };
            AddModelTrace(args, modelOverride, trace);
            return await RunAsync(args.ToArray());
        }

        public async Task<CoreResult> ResetAsync(int device, string modelOverride, bool realWrite, bool trace)
        {
            var args = new List<string> { "--reset", "--device", device.ToString(CultureInfo.InvariantCulture) };
            if (realWrite) args.Add("--yes");
            AddModelTrace(args, modelOverride, trace);
            return await RunAsync(args.ToArray());
        }

        private static void AddModelTrace(List<string> args, string modelOverride, bool trace)
        {
            if (!string.IsNullOrWhiteSpace(modelOverride) && !modelOverride.Equals("Авто", StringComparison.OrdinalIgnoreCase))
            {
                args.Add("--model");
                args.Add(modelOverride);
            }
            if (trace) args.Add("--trace");
        }

        private static string ExtractError(CoreResult r)
        {
            var text = (r.StdErr ?? "").Trim();
            if (text.Length == 0) text = (r.StdOut ?? "").Trim();
            if (text.Length == 0) text = "Невідома помилка USB-ядра.";
            return text;
        }

        private static List<PrinterDevice> ParseDevices(string text)
        {
            var result = new List<PrinterDevice>();
            var lines = (text ?? "").Replace("\r", "").Split('\n');
            var first = new Regex(@"^\[(\d+)\]\s*(.*)$");
            var details = new Regex(@"^\s*(.*?)\s+profile:\s*(.*?)\s*\|\s*(.*)$", RegexOptions.IgnoreCase);
            for (int i = 0; i < lines.Length; i++)
            {
                var m = first.Match(lines[i]);
                if (!m.Success) continue;
                var d = new PrinterDevice { Index = int.Parse(m.Groups[1].Value), Manufacturer = m.Groups[2].Value.Trim() };
                if (i + 1 < lines.Length)
                {
                    var md = details.Match(lines[i + 1]);
                    if (md.Success)
                    {
                        d.Model = md.Groups[1].Value.Trim();
                        d.Profile = md.Groups[2].Value.Trim();
                        d.Commands = md.Groups[3].Value.Trim();
                    }
                }
                if (i + 2 < lines.Length) d.Path = lines[i + 2].Trim();
                result.Add(d);
            }
            return result;
        }

        private static PrinterInfo ParseInfo(string text)
        {
            var info = new PrinterInfo();
            var lines = (text ?? "").Replace("\r", "").Split('\n');
            var counter = new Regex(@"^\s{2}(.+?)\s+([0-9]+(?:\.[0-9]+)?)%\s+raw=(\d+)\s+bytes=\[(.*?)\]\s+addr=\[(.*?)\]", RegexOptions.IgnoreCase);
            foreach (var rawLine in lines)
            {
                var line = rawLine ?? "";
                if (line.StartsWith("Device:")) info.DevicePath = line.Substring("Device:".Length).Trim();
                else if (line.StartsWith("IEEE1284:"))
                {
                    var mfg = Regex.Match(line, @"MFG=(.*?)\s+MDL=");
                    var mdl = Regex.Match(line, @"MDL=(.*?)\s+CMD=");
                    var cmd = Regex.Match(line, @"CMD=(.*)$");
                    if (mfg.Success) info.Manufacturer = mfg.Groups[1].Value.Trim();
                    if (mdl.Success) info.Model = mdl.Groups[1].Value.Trim();
                    if (cmd.Success) info.Commands = cmd.Groups[1].Value.Trim();
                }
                else if (line.StartsWith("Profile:"))
                {
                    var s = line.Substring("Profile:".Length).Trim();
                    var p = s.IndexOf(" (");
                    info.Profile = p > 0 ? s.Substring(0, p).Trim() : s;
                }
                else if (line.StartsWith("Note:")) info.Note = line.Substring("Note:".Length).Trim();
                else
                {
                    var mc = counter.Match(line);
                    if (mc.Success)
                    {
                        double pct;
                        long raw;
                        double.TryParse(mc.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out pct);
                        long.TryParse(mc.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out raw);
                        info.Counters.Add(new WasteCounter
                        {
                            Name = mc.Groups[1].Value.Trim(),
                            Percent = pct,
                            Raw = raw,
                            Bytes = mc.Groups[4].Value.Trim(),
                            Addresses = mc.Groups[5].Value.Trim()
                        });
                    }
                }
            }
            return info;
        }
    }
}
