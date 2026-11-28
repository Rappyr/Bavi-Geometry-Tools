using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;
using BaviGeometry.Native;
using Debug = UnityEngine.Debug;

namespace BaviGeometry.Common
{
    /// <summary>
    /// One text file per tool run, under Logs/Bavi-Geometry/[tool]/ in the Unity project.
    ///
    /// What goes in, in order: a header with the version line, the settings the run used, the
    /// Console lines the tool wrote while it ran (captured by their prefix), and at the end a
    /// Summary block with the numbers that describe the result, a Timing block, and the
    /// outcome. Summary lines carry no timestamps or durations, so the Summary blocks of two
    /// runs can be compared with any diff tool to see what a change did.
    ///
    /// Use:
    /// <code>
    /// using (RunLog log = RunLog.Begin("ShapeTransfer", sourceName, "[Shape Transfer]"))
    /// {
    ///     log.Settings(request);
    ///     ... work ...
    ///     log.Metric("meshesWritten", 3);
    ///     log.End(success: true);
    /// }
    /// </code>
    /// Logging never throws. When the switch is off or the file cannot be created, every call
    /// is a no-op and <see cref="Path"/> is null. See Docs/11-run-logs.md.
    /// </summary>
    public sealed class RunLog : IDisposable
    {
        const string EnabledPrefKey = "BaviGeometry.RunLog.Enabled";
        const string KeepPrefKey = "BaviGeometry.RunLog.KeepPerTool";
        public const int DefaultKeepPerTool = 100;

        // Test hooks (Tests/Fixtures/TestRunSetup.cs turns logging off for the whole test run).
        internal static bool? EnabledOverride;
        internal static string RootFolderOverride;
        internal static int? KeepPerToolOverride;

        /// <summary>Master switch, stored in EditorPrefs. On by default.</summary>
        public static bool Enabled
        {
            get => EnabledOverride ?? EditorPrefs.GetBool(EnabledPrefKey, true);
            set => EditorPrefs.SetBool(EnabledPrefKey, value);
        }

        /// <summary>How many files to keep per tool folder. Older ones are deleted when a new run begins.</summary>
        public static int KeepPerTool
        {
            get => Mathf.Max(1, KeepPerToolOverride ?? EditorPrefs.GetInt(KeepPrefKey, DefaultKeepPerTool));
            set => EditorPrefs.SetInt(KeepPrefKey, Mathf.Max(1, value));
        }

        /// <summary>The folder every log goes under: [Unity project]/Logs/Bavi-Geometry.</summary>
        public static string RootFolder
        {
            get
            {
                if (!string.IsNullOrEmpty(RootFolderOverride)) return RootFolderOverride;
                string project = System.IO.Path.GetDirectoryName(Application.dataPath) ?? "";
                return System.IO.Path.Combine(project, "Logs", "Bavi-Geometry");
            }
        }

        public string Tool { get; }
        public string Subject { get; }
        /// <summary>Full path of the file. Null when nothing is being written.</summary>
        public string Path { get; }
        public bool IsWriting => _writer != null;
        public int WarningCount => _warnings;
        public int ErrorCount => _errors;

        readonly StreamWriter _writer;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly object _gate = new object();
        readonly string _consolePrefix;
        readonly List<string> _summary = new List<string>();
        readonly List<(string name, long ms)> _timings = new List<(string name, long ms)>();
        int _warnings, _errors;
        bool _ended;

        RunLog(string tool, string subject, string consolePrefix, StreamWriter writer, string path)
        {
            Tool = tool;
            Subject = subject;
            _consolePrefix = consolePrefix;
            _writer = writer;
            Path = path;
            if (_writer != null && !string.IsNullOrEmpty(_consolePrefix))
            {
                Application.logMessageReceivedThreaded += OnConsoleMessage;
                lock (LiveGate) Live.Add(this);
            }
        }

        // The logs open now that copy Console lines: a detail line kept out of the Console
        // (BaviLog.Detail) is handed to them directly, so the file still has it.
        static readonly List<RunLog> Live = new List<RunLog>();
        static readonly object LiveGate = new object();

        /// <summary>A detail line the Console does not show: into every open log whose prefix it carries.</summary>
        internal static void CaptureDetail(string message)
        {
            RunLog[] logs;
            lock (LiveGate)
            {
                if (Live.Count == 0) return;
                logs = Live.ToArray();
            }
            foreach (RunLog log in logs) log.OnConsoleMessage(message, null, LogType.Log);
        }

        /// <summary>
        /// Start a run log. <paramref name="tool"/> names the folder ("ShapeTransfer"),
        /// <paramref name="subject"/> goes into the file name (the source mesh, say), and
        /// <paramref name="consolePrefix"/> is the log prefix whose Console lines are copied in.
        /// </summary>
        /// <summary>A log that writes nothing and copies nothing (2.0.107: the viewer's preview runs keep no file).</summary>
        public static RunLog Nowhere(string tool) => new RunLog(tool, "", null, null, null);

        public static RunLog Begin(string tool, string subject, string consolePrefix = null)
        {
            tool = string.IsNullOrWhiteSpace(tool) ? "Run" : tool.Trim();
            if (!Enabled) return new RunLog(tool, subject, consolePrefix, null, null);
            try
            {
                string folder = System.IO.Path.Combine(RootFolder, Sanitize(tool));
                Directory.CreateDirectory(folder);
                string stem = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)
                              + "_" + Sanitize(tool) + "_" + Sanitize(subject);
                string path = System.IO.Path.Combine(folder, stem + ".log");
                for (int n = 2; File.Exists(path); n++)
                    path = System.IO.Path.Combine(folder, stem + "_" + n + ".log");

                var writer = new StreamWriter(path, false, new UTF8Encoding(false)) { AutoFlush = true };
                var log = new RunLog(tool, subject, consolePrefix, writer, path);
                log.WriteHeader();
                Prune(folder, KeepPerTool);
                return log;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Bavi-Geometry] Could not create the run log for " + tool + ": " + e.Message);
                return new RunLog(tool, subject, consolePrefix, null, null);
            }
        }

        // ── the running part ──

        /// <summary>A line stamped with the time since Begin.</summary>
        public void Line(string text)
        {
            if (_writer == null) return;
            WriteRaw(Stamp() + " " + text);
        }

        public void Warning(string text)
        {
            Interlocked.Increment(ref _warnings);
            Line("WARN " + text);
        }

        public void Error(string text)
        {
            Interlocked.Increment(ref _errors);
            Line("ERROR " + text);
        }

        /// <summary>A "## title" heading.</summary>
        public void Section(string title)
        {
            if (_writer == null) return;
            WriteRaw("");
            WriteRaw("## " + title);
        }

        /// <summary>"key = value", for settings and inputs.</summary>
        public void Setting(string key, object value)
        {
            if (_writer == null) return;
            WriteRaw(Pair(key, value));
        }

        /// <summary>
        /// Every public field of <paramref name="settings"/> as a "key = value" line. Unity
        /// objects print their name, collections their count, everything else its value.
        /// Meant for request objects, so a log always carries the full configuration.
        /// </summary>
        public void Settings(object settings)
        {
            if (_writer == null || settings == null) return;
            foreach (FieldInfo field in settings.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                object value;
                try { value = field.GetValue(settings); }
                catch (Exception) { continue; }
                WriteRaw(Pair(field.Name, value));
            }
        }

        /// <summary>Record a duration for the Timing block. Also written in the running part.</summary>
        public void Timing(string name, long milliseconds)
        {
            lock (_gate) _timings.Add((name, milliseconds));
            Line("timing " + name + ": " + milliseconds + " ms");
        }

        /// <summary>Time a block: <c>using (log.Stage("solve")) { ... }</c>.</summary>
        public IDisposable Stage(string name) => new StageScope(this, name);

        // ── the Summary block (written at End, no timestamps, diff-friendly) ──

        /// <summary>"key = value" in the Summary block.</summary>
        public void Metric(string key, object value)
        {
            lock (_gate) _summary.Add(Pair(key, value));
        }

        /// <summary>A free-form line in the Summary block.</summary>
        public void Summary(string line)
        {
            lock (_gate) _summary.Add(line ?? "");
        }

        /// <summary>An aligned table in the Summary block: first column left-aligned, the rest right-aligned.</summary>
        public void SummaryTable(string[] header, IEnumerable<string[]> rows)
        {
            if (header == null || header.Length == 0) return;
            var all = new List<string[]> { header };
            if (rows != null)
                foreach (string[] row in rows)
                    if (row != null) all.Add(row);

            var widths = new int[header.Length];
            foreach (string[] row in all)
                for (int c = 0; c < widths.Length && c < row.Length; c++)
                    widths[c] = Math.Max(widths[c], (row[c] ?? "").Length);

            lock (_gate)
            {
                for (int i = 0; i < all.Count; i++)
                {
                    var sb = new StringBuilder("  ");
                    for (int c = 0; c < widths.Length; c++)
                    {
                        string cell = c < all[i].Length ? all[i][c] ?? "" : "";
                        sb.Append(c == 0 ? cell.PadRight(widths[c]) : cell.PadLeft(widths[c]));
                        if (c < widths.Length - 1) sb.Append("  ");
                    }
                    _summary.Add(sb.ToString().TrimEnd());
                    if (i == 0) _summary.Add("  " + new string('-', Math.Max(0, sb.Length - 2)));
                }
            }
        }

        /// <summary>Text to append to a Console line so the reader can find this file. Empty when not writing.</summary>
        public string ConsoleReference => _writer == null ? "" : " Log: " + DisplayPath(Path);

        // ── finishing ──

        /// <summary>Write Summary, Timing and the outcome, then close the file. Safe to call twice.</summary>
        public void End(bool success)
        {
            lock (_gate)
            {
                if (_ended) return;
                _ended = true;
            }
            if (_writer == null) return;
            if (!string.IsNullOrEmpty(_consolePrefix))
            {
                Application.logMessageReceivedThreaded -= OnConsoleMessage;
                lock (LiveGate) Live.Remove(this);
            }
            try
            {
                WriteRaw("");
                WriteRaw("## Summary");
                lock (_gate) foreach (string line in _summary) WriteRaw(line);
                WriteRaw("");
                WriteRaw("## Timing");
                lock (_gate) foreach ((string name, long ms) in _timings) WriteRaw(Pair(name, ms + " ms"));
                WriteRaw(Pair("total", _clock.ElapsedMilliseconds + " ms"));
                WriteRaw("");
                WriteRaw("## End");
                WriteRaw(Pair("result", success ? "success" : "failed"));
                WriteRaw(Pair("warnings", _warnings));
                WriteRaw(Pair("errors", _errors));
                WriteRaw(Pair("finished", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
                _writer.Flush();
                _writer.Dispose();
            }
            catch (Exception)
            {
                // Logging never throws.
            }
        }

        /// <summary>Ends the log if it is still open. Counts as a success unless an error line was written.</summary>
        public void Dispose() => End(_errors == 0);

        // ── internals ──

        void WriteHeader()
        {
            WriteRaw("# Bavi-Geometry run log");
            WriteRaw(Pair("tool", Tool));
            WriteRaw(Pair("subject", Subject));
            WriteRaw(Pair("started", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
            WriteRaw(Pair("version", BaviGeometryVersion.Describe()));
            WriteRaw(Pair("native", NativeSolvers.IsAvailable ? "available" : "unavailable: " + NativeSolvers.UnavailableReason));
            WriteRaw(Pair("project", System.IO.Path.GetDirectoryName(Application.dataPath)));
            WriteRaw(Pair("batchMode", Application.isBatchMode));
        }

        void OnConsoleMessage(string condition, string stackTrace, LogType type)
        {
            if (condition == null || !condition.StartsWith(_consolePrefix, StringComparison.Ordinal)) return;
            string tag;
            switch (type)
            {
                case LogType.Warning:
                    tag = "WARN ";
                    Interlocked.Increment(ref _warnings);
                    break;
                case LogType.Error:
                case LogType.Exception:
                case LogType.Assert:
                    tag = "ERROR ";
                    Interlocked.Increment(ref _errors);
                    break;
                default:
                    tag = "";
                    break;
            }
            string text = condition.Replace("\r", "").Replace("\n", "\n" + new string(' ', 12));
            WriteRaw(Stamp() + " " + tag + text);
        }

        void WriteRaw(string line)
        {
            if (_writer == null) return;
            lock (_gate)
            {
                try { _writer.WriteLine(line); }
                catch (Exception) { /* logging never throws */ }
            }
        }

        string Stamp() => "[+" + (_clock.ElapsedMilliseconds / 1000.0).ToString("0.000", CultureInfo.InvariantCulture).PadLeft(8) + "s]";

        static string Pair(string key, object value) => (key ?? "").PadRight(28) + " = " + Format(value);

        /// <summary>Culture-free, single-line text for any value.</summary>
        public static string Format(object value)
        {
            switch (value)
            {
                case null: return "null";
                case string s: return s;
                case bool b: return b ? "true" : "false";
                case float f: return f.ToString("G6", CultureInfo.InvariantCulture);
                case double d: return d.ToString("G8", CultureInfo.InvariantCulture);
                case Vector3 v3: return "(" + Format(v3.x) + ", " + Format(v3.y) + ", " + Format(v3.z) + ")";
                case Vector2 v2: return "(" + Format(v2.x) + ", " + Format(v2.y) + ")";
                case Enum e: return e.ToString();
                case UnityEngine.Object o: return o == null ? "null" : o.name + " [" + o.GetType().Name + "]";
                case Delegate _: return "(callback)";
                case string[] strings: return string.Join(", ", strings);
                case IDictionary dictionary: return dictionary.Count + " entries";
                case ICollection collection: return collection.Count + " items";
                case IConvertible convertible: return convertible.ToString(CultureInfo.InvariantCulture);
                default: return value.ToString();
            }
        }

        static string Sanitize(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "run";
            char[] invalid = System.IO.Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(text.Length);
            foreach (char ch in text.Trim())
                sb.Append(Array.IndexOf(invalid, ch) >= 0 || char.IsWhiteSpace(ch) ? '_' : ch);
            string result = sb.ToString();
            return result.Length > 60 ? result.Substring(0, 60) : result;
        }

        static string DisplayPath(string path)
        {
            try
            {
                string project = System.IO.Path.GetDirectoryName(Application.dataPath);
                if (!string.IsNullOrEmpty(project) && path.StartsWith(project, StringComparison.OrdinalIgnoreCase))
                    return path.Substring(project.Length).TrimStart('\\', '/').Replace('\\', '/');
            }
            catch (Exception) { }
            return path;
        }

        /// <summary>File names start with the timestamp, so ordinal order is time order.</summary>
        static void Prune(string folder, int keep)
        {
            try
            {
                string[] files = Directory.GetFiles(folder, "*.log");
                if (files.Length <= keep) return;
                Array.Sort(files, StringComparer.Ordinal);
                for (int i = 0; i < files.Length - keep; i++) File.Delete(files[i]);
            }
            catch (Exception) { }
        }

        sealed class StageScope : IDisposable
        {
            readonly RunLog _log;
            readonly string _name;
            readonly Stopwatch _stopwatch = Stopwatch.StartNew();

            public StageScope(RunLog log, string name)
            {
                _log = log;
                _name = name;
            }

            public void Dispose()
            {
                _stopwatch.Stop();
                _log.Timing(_name, _stopwatch.ElapsedMilliseconds);
            }
        }
    }
}
