using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Sentry;
using Sentry.Protocol;

namespace YAPA.WPF
{
    /// <summary>
    /// Takes the user's name and the computer's name out of a crash report. A report carries file
    /// paths (where YAPA.exe and each DLL were loaded from, stack frames, error messages, log lines),
    /// and on Windows those sit under C:\Users\&lt;Windows user name&gt;, which is often the person's
    /// real name. The same goes for /Users/&lt;name&gt; on macOS and /home/&lt;name&gt; on Linux.
    ///
    /// Two layers: Scrub(SentryEvent) cleans the fields we know of before the report is saved, and
    /// ScrubEnvelope cleans every string in the saved report, so a field a later Sentry version adds
    /// is covered too. ScrubEnvelope also runs before a saved report is shown or sent, so reports an
    /// older YAPA saved are cleaned before they leave.
    ///
    /// Shared with YAPA.Shared.Tests (linked file), so it stays free of WPF and C# above 7.3.
    /// </summary>
    public sealed class CrashReportScrubber
    {
        public const string UserPlaceholder = "<user>";
        public const string ComputerPlaceholder = "<computer>";

        //The folder after Users (Windows, macOS), Documents and Settings (Windows XP) or home (Linux),
        //with or without a drive letter, either slash. The name may have spaces (Windows), so it runs
        //to the next separator or to a character a file name can't have.
        private static readonly Regex ProfilePath = new Regex(
            @"((?:\b[A-Za-z]:)?[\\/]+(?:Users|Documents and Settings|home)[\\/]+)([^\\/:*?""<>|,;'()\[\]\r\n\t]+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private readonly List<KeyValuePair<Regex, string>> _names = new List<KeyValuePair<Regex, string>>();

        /// <param name="userNames">The user's account name and profile folder name.</param>
        /// <param name="computerNames">The computer's name (and its domain, which outside a domain is the same).</param>
        public CrashReportScrubber(IEnumerable<string> userNames, IEnumerable<string> computerNames)
        {
            AddNames(userNames, UserPlaceholder);
            AddNames(computerNames, ComputerPlaceholder);
        }

        private static CrashReportScrubber _current;

        /// <summary>For the user and computer YAPA runs on.</summary>
        public static CrashReportScrubber Current
        {
            get
            {
                if (_current == null)
                {
                    _current = new CrashReportScrubber(
                        new[] { Safe(() => Environment.UserName), Safe(() => Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/'))) },
                        new[] { Safe(() => Environment.MachineName), Safe(() => Environment.UserDomainName) });
                }
                return _current;
            }
        }

        private static string Safe(Func<string> read)
        {
            try
            {
                return read();
            }
            catch
            {
                return null;
            }
        }

        private void AddNames(IEnumerable<string> names, string placeholder)
        {
            //Longest first, so "Jonas Petraitis" goes before "Jonas"
            foreach (var name in (names ?? Enumerable.Empty<string>())
                         .Where(n => !string.IsNullOrWhiteSpace(n) && n.Trim().Length > 1)
                         .Select(n => n.Trim())
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderByDescending(n => n.Length))
            {
                //A whole word only (Windows names ignore case): a user called "Dev" must not turn
                //"DevExpress" into "<user>Express". Not inside <...>, so a user called "User" leaves
                //the placeholder alone.
                var pattern = @"(?<![\p{L}\p{N}_<])" + Regex.Escape(name) + @"(?![\p{L}\p{N}_>])";
                _names.Add(new KeyValuePair<Regex, string>(new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), placeholder));
            }
        }

        public string ScrubText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text;
            }
            var result = ProfilePath.Replace(text, m => m.Groups[1].Value + UserPlaceholder);
            foreach (var name in _names)
            {
                result = name.Key.Replace(result, name.Value);
            }
            return result;
        }

        /// <summary>Cleans the fields of a report that can hold a path or a name.</summary>
        public SentryEvent Scrub(SentryEvent report)
        {
            if (report == null)
            {
                return null;
            }
            report.ServerName = null;
            if (report.Message != null)
            {
                report.Message.Formatted = ScrubText(report.Message.Formatted);
                report.Message.Message = ScrubText(report.Message.Message);
            }
            report.Logger = ScrubText(report.Logger);
            report.TransactionName = ScrubText(report.TransactionName);

            foreach (var exception in report.SentryExceptions ?? Enumerable.Empty<SentryException>())
            {
                exception.Value = ScrubText(exception.Value);
                exception.Module = ScrubText(exception.Module);
                ScrubFrames(exception.Stacktrace);
            }
            foreach (var thread in report.SentryThreads ?? Enumerable.Empty<SentryThread>())
            {
                thread.Name = ScrubText(thread.Name);
                ScrubFrames(thread.Stacktrace);
            }
            //Where YAPA.exe and each DLL were loaded from: C:\Users\<name>\AppData\Local\YAPA2\app-x\YAPA.exe
            foreach (var image in report.DebugImages ?? Enumerable.Empty<DebugImage>())
            {
                image.CodeFile = ScrubText(image.CodeFile);
                image.DebugFile = ScrubText(image.DebugFile);
            }

            //Only the random install id stays (it tells one install's reports from another's)
            report.User.Username = null;
            report.User.Email = null;
            report.User.IpAddress = null;
            report.Contexts.Device.Name = null;

            foreach (var tag in report.Tags.ToList())
            {
                report.SetTag(tag.Key, ScrubText(tag.Value));
            }
            foreach (var extra in report.Extra.ToList())
            {
                if (extra.Value is string text)
                {
                    report.SetExtra(extra.Key, ScrubText(text));
                }
            }
            return report;
        }

        private void ScrubFrames(SentryStackTrace stacktrace)
        {
            foreach (var frame in stacktrace?.Frames ?? Enumerable.Empty<SentryStackFrame>())
            {
                frame.FileName = ScrubText(frame.FileName);
                frame.AbsolutePath = ScrubText(frame.AbsolutePath);
                frame.Module = ScrubText(frame.Module);
                frame.Package = ScrubText(frame.Package);
                frame.Function = ScrubText(frame.Function);
                frame.ContextLine = ScrubText(frame.ContextLine);
            }
        }

        public Breadcrumb Scrub(Breadcrumb breadcrumb)
        {
            if (breadcrumb == null)
            {
                return null;
            }
            var data = breadcrumb.Data?.ToDictionary(d => d.Key, d => ScrubText(d.Value));
            return new Breadcrumb(ScrubText(breadcrumb.Message), breadcrumb.Type, data, breadcrumb.Category, breadcrumb.Level);
        }

        /// <summary>
        /// Cleans every string in a saved report (a Sentry envelope: a header line, then a header line
        /// and a JSON line for each item). An item that is not JSON is dropped: YAPA adds none, and
        /// one could not be checked.
        /// </summary>
        public byte[] ScrubEnvelope(byte[] envelope)
        {
            return Encoding.UTF8.GetBytes(ScrubEnvelope(Encoding.UTF8.GetString(envelope)));
        }

        public string ScrubEnvelope(string envelope)
        {
            var lines = envelope.TrimStart('\uFEFF').Split('\n');
            var output = new StringBuilder();
            output.Append(ScrubJson(lines[0]) ?? "{}").Append('\n');
            for (var i = 1; i + 1 < lines.Length; i += 2)
            {
                if (lines[i].Trim().Length == 0)
                {
                    break;
                }
                var header = Parse(lines[i]) as JObject;
                var payload = ScrubJson(lines[i + 1], DropNamedFields);
                if (header == null || payload == null)
                {
                    continue;
                }
                if (header["length"] != null)
                {
                    header["length"] = Encoding.UTF8.GetByteCount(payload);
                }
                output.Append(ScrubToken(header).ToString(Formatting.None)).Append('\n');
                output.Append(payload).Append('\n');
            }
            return output.ToString();
        }

        private string ScrubJson(string json, Action<JToken> drop = null)
        {
            var token = Parse(json);
            if (token == null)
            {
                return null;
            }
            var scrubbed = ScrubToken(token);
            if (drop != null)
            {
                drop(scrubbed);
            }
            return scrubbed.ToString(Formatting.None);
        }

        //The same fields Scrub(SentryEvent) empties, for reports it never saw
        private static void DropNamedFields(JToken item)
        {
            var report = item as JObject;
            if (report == null)
            {
                return;
            }
            report.Remove("server_name");
            var user = report["user"] as JObject;
            if (user != null)
            {
                user.Remove("username");
                user.Remove("email");
                user.Remove("ip_address");
                user.Remove("name");
            }
            var device = (report["contexts"] as JObject)?["device"] as JObject;
            if (device != null)
            {
                device.Remove("name");
            }
        }

        private static JToken Parse(string json)
        {
            try
            {
                //Strings stay strings (no dates), so the timestamps are sent exactly as written
                using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None, FloatParseHandling = FloatParseHandling.Decimal })
                {
                    var token = JToken.ReadFrom(reader);
                    return reader.Read() ? null : token;
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private JToken ScrubToken(JToken token)
        {
            var obj = token as JObject;
            if (obj != null)
            {
                var scrubbed = new JObject();
                foreach (var property in obj.Properties())
                {
                    //Names too: "modules" is keyed by assembly name, a context by whatever the SDK chose
                    var name = ScrubText(property.Name);
                    scrubbed[name] = ScrubToken(property.Value);
                }
                return scrubbed;
            }
            var array = token as JArray;
            if (array != null)
            {
                return new JArray(array.Select(ScrubToken));
            }
            var value = token as JValue;
            if (value != null && value.Type == JTokenType.String)
            {
                return new JValue(ScrubText((string)value.Value));
            }
            return token.DeepClone();
        }
    }
}
