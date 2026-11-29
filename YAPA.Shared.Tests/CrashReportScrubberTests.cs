using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using Sentry;
using Sentry.Protocol;
using Sentry.Protocol.Envelopes;
using YAPA.WPF;

namespace YAPA.Shared.Tests
{
    /// <summary>
    /// A crash report must not carry the user's name or the computer's name. 2.0.192 sent the Windows
    /// user name in debug_meta.images[].code_file (C:\Users\&lt;name&gt;\AppData\Local\YAPA2\app-2.0.192\YAPA.exe).
    /// </summary>
    [TestClass]
    public class CrashReportScrubberTests
    {
        //A Microsoft account: the account name and the profile folder differ, and the folder has a space
        private const string Account = "jonas.petraitis";
        private const string Folder = "Jonas Petraitis";
        private const string Computer = "JONAS-LAPTOP";

        private static readonly string[] Secrets = { "jonas", "petraitis", "JONAS-LAPTOP" };

        private static CrashReportScrubber Scrubber() =>
            new CrashReportScrubber(new[] { Account, Folder }, new[] { Computer, Computer });

        private static void AssertClean(string text)
        {
            foreach (var secret in Secrets)
            {
                Assert.IsFalse(text.Contains(secret, StringComparison.OrdinalIgnoreCase), $"'{secret}' is still in: {text}");
            }
        }

        [DataTestMethod]
        [DataRow(@"C:\Users\Jonas Petraitis\AppData\Local\YAPA2\app-2.0.192\YAPA.exe", @"C:\Users\<user>\AppData\Local\YAPA2\app-2.0.192\YAPA.exe")]
        [DataRow(@"c:\users\jonas\Documents\YAPA2\settings.json", @"c:\users\<user>\Documents\YAPA2\settings.json")]
        [DataRow(@"C:\Users\JONASP~1\AppData\Local\Temp\x.tmp", @"C:\Users\<user>\AppData\Local\Temp\x.tmp")]
        [DataRow(@"\\?\C:\Users\someone\AppData", @"\\?\C:\Users\<user>\AppData")]
        [DataRow("file:///C:/Users/someone/AppData/Local/YAPA2/YAPA.exe", "file:///C:/Users/<user>/AppData/Local/YAPA2/YAPA.exe")]
        [DataRow(@"C:\Documents and Settings\someone\Desktop", @"C:\Documents and Settings\<user>\Desktop")]
        [DataRow("/Users/someone/Library/Application Support/YAPA2/settings.json", "/Users/<user>/Library/Application Support/YAPA2/settings.json")]
        [DataRow("/home/someone/.local/share/YAPA2/YAPA.AppImage", "/home/<user>/.local/share/YAPA2/YAPA.AppImage")]
        [DataRow("Could not find file 'C:\\Users\\someone\\a.wav'.", "Could not find file 'C:\\Users\\<user>\\a.wav'.")]
        [DataRow(@"C:\Users\someone", @"C:\Users\<user>")]
        [DataRow(@"C:\WINDOWS\Microsoft.Net\assembly\GAC_MSIL\WindowsBase\WindowsBase.dll", @"C:\WINDOWS\Microsoft.Net\assembly\GAC_MSIL\WindowsBase\WindowsBase.dll")]
        public void ScrubText_ReplacesTheProfileFolder(string text, string expected)
        {
            Assert.AreEqual(expected, Scrubber().ScrubText(text));
        }

        [TestMethod]
        public void ScrubText_ReplacesTheNamesOutsidePaths()
        {
            var scrubber = Scrubber();
            Assert.AreEqual("Access denied for <user> on <computer>", scrubber.ScrubText("Access denied for Jonas.Petraitis on jonas-laptop"));
            Assert.AreEqual(@"\\<computer>\music\bell.wav", scrubber.ScrubText(@"\\JONAS-LAPTOP\music\bell.wav"));
        }

        [TestMethod]
        public void ScrubText_LeavesWordsThatOnlyContainTheName()
        {
            var scrubber = new CrashReportScrubber(new[] { "Dev" }, new string[0]);
            Assert.AreEqual("DevExpress.Data, Version=1.0", scrubber.ScrubText("DevExpress.Data, Version=1.0"));
            Assert.AreEqual("hello <user>", scrubber.ScrubText("hello Dev"));
        }

        [TestMethod]
        public void ScrubText_RunTwiceGivesTheSame()
        {
            //A user called "User" (common on shop-installed Windows) must not grow the placeholder
            var scrubber = new CrashReportScrubber(new[] { "User" }, new[] { "computer" });
            var once = scrubber.ScrubText(@"C:\Users\User\AppData\Local\YAPA2\YAPA.exe on computer");
            Assert.AreEqual(@"C:\Users\<user>\AppData\Local\YAPA2\YAPA.exe on <computer>", once);
            Assert.AreEqual(once, scrubber.ScrubText(once));
        }

        private static SentryStackFrame Frame(string path) => new SentryStackFrame
        {
            Function = "void PomodoroEngine._timer_Tick(object sender, EventArgs e)",
            FileName = path,
            AbsolutePath = path,
            Module = "YAPA",
            Package = "YAPA, Version=2.0.192.0, Culture=neutral, PublicKeyToken=null",
        };

        /// <summary>Everything a real report has a path or a name in, under one of the three systems.</summary>
        private static SentryEvent Report(string home)
        {
            //Report(@"C:\Users\x") + @"\AppData", or with / on macOS and Linux
            Func<string, string> at = rest => home + (home.StartsWith("/") ? rest.Replace('\\', '/') : rest);
            var stacktrace = new SentryStackTrace();
            stacktrace.Frames.Add(Frame(at(@"\source\YAPA\Engine.cs")));
            var report = new SentryEvent
            {
                Message = new SentryMessage { Message = "Could not load " + at(@"\x.wav"), Formatted = "Could not load " + at(@"\x.wav") },
                ServerName = Computer,
                Logger = "YAPA2",
                SentryExceptions = new[]
                {
                    new SentryException
                    {
                        Type = "System.IO.FileNotFoundException",
                        Value = "Could not find file '" + at(@"\Music\bell.wav'. Computer: JONAS-LAPTOP"),
                        Module = "mscorlib, Version=4.0.0.0",
                        Stacktrace = stacktrace,
                    }
                },
                SentryThreads = new[] { new SentryThread { Name = "Main", Stacktrace = stacktrace } },
                DebugImages = new List<DebugImage>
                {
                    new DebugImage
                    {
                        Type = "pe_dotnet",
                        CodeFile = at(@"\AppData\Local\YAPA2\app-2.0.192\YAPA.exe"),
                        DebugFile = at(@"\AppData\Local\YAPA2\app-2.0.192\YAPA.pdb"),
                        CodeId = "FD91A4CA238000",
                        DebugId = "ebbcc30b-6fc0-4936-93f3-823a2e2b7b22-8b49055e",
                    },
                    new DebugImage { Type = "pe_dotnet", CodeFile = @"C:\WINDOWS\Microsoft.Net\assembly\GAC_MSIL\WindowsBase\WindowsBase.dll" },
                },
            };
            report.User.Id = "f4d099bf-d3b5-4059-80a0-e20b34466b48";
            report.User.Username = Account;
            report.User.Email = "jonas@example.com";
            report.Contexts.Device.Name = Computer;
            report.Contexts["paths"] = new Dictionary<string, string> { { "home", home } };
            report.SetTag("folder", at(@"\Documents\YAPA2"));
            report.SetExtra("settings", at(@"\Documents\YAPA2\settings.json"));
            return report;
        }

        private static async Task<string> Saved(SentryEvent report, CrashReportScrubber scrubber)
        {
            using (var memory = new MemoryStream())
            {
                await Envelope.FromEvent(report).SerializeAsync(memory, null);
                var bytes = scrubber == null ? memory.ToArray() : scrubber.ScrubEnvelope(memory.ToArray());
                return Encoding.UTF8.GetString(bytes);
            }
        }

        [DataTestMethod]
        [DataRow(@"C:\Users\Jonas Petraitis")]
        [DataRow(@"C:\Users\jonas.petraitis")]
        [DataRow("/Users/jonas")]
        [DataRow("/home/jonas")]
        public async Task Report_HasNoNameAnywhere(string profile)
        {
            var scrubber = Scrubber();
            var report = scrubber.Scrub(Report(profile));

            //The fields Scrub knows
            Assert.IsNull(report.ServerName);
            Assert.IsNull(report.User.Username);
            Assert.IsNull(report.User.Email);
            Assert.IsNull(report.Contexts.Device.Name);
            Assert.AreEqual("f4d099bf-d3b5-4059-80a0-e20b34466b48", report.User.Id, "the random install id stays");
            StringAssert.Contains(report.DebugImages[0].CodeFile, "<user>");
            StringAssert.Contains(report.DebugImages[0].DebugFile, "<user>");
            StringAssert.Contains(report.SentryExceptions.Single().Value, "<user>");
            StringAssert.Contains(report.SentryExceptions.Single().Stacktrace.Frames.Single().AbsolutePath, "<user>");

            //And the whole report as saved, including the context Scrub doesn't know
            var saved = await Saved(report, scrubber);
            AssertClean(saved);
            StringAssert.Contains(saved, "app-2.0.192");
            StringAssert.Contains(saved, "WindowsBase.dll");
        }

        [TestMethod]
        public async Task ScrubEnvelope_AloneCleansAReportScrubDidNotSee()
        {
            //A report saved by 2.0.192, which cleaned only the message and the exception
            var saved = await Saved(Report(@"C:\Users\Jonas Petraitis"), null);
            StringAssert.Contains(saved, "Jonas Petraitis");
            StringAssert.Contains(saved, "jonas.petraitis");
            StringAssert.Contains(saved, "JONAS-LAPTOP");

            AssertClean(Scrubber().ScrubEnvelope(saved));
        }

        [TestMethod]
        public async Task ScrubEnvelope_KeepsAReportTheServerCanRead()
        {
            var original = Report(@"C:\Users\Jonas Petraitis");
            var saved = Encoding.UTF8.GetBytes(await Saved(original, Scrubber()));

            using (var stream = new MemoryStream(saved))
            {
                var envelope = await Envelope.DeserializeAsync(stream);
                Assert.AreEqual(original.EventId.ToString(), envelope.TryGetEventId()?.ToString());
                Assert.AreEqual(1, envelope.Items.Count);
            }

            var lines = Encoding.UTF8.GetString(saved).Split('\n');
            var header = JObject.Parse(lines[1]);
            if (header["length"] != null)
            {
                Assert.AreEqual(Encoding.UTF8.GetByteCount(lines[2]), (int)header["length"]);
            }
        }

        [TestMethod]
        public void ScrubEnvelope_KeepsTimestampsAndNumbersAsWritten()
        {
            var envelope = "{\"event_id\":\"72b8f7f3486f4e188a104371112c0144\",\"sent_at\":\"2026-11-21T20:20:21.6141741+00:00\"}\n" +
                           "{\"type\":\"event\",\"length\":1}\n" +
                           "{\"timestamp\":\"2026-11-21T20:20:21.6141741+00:00\",\"debug_meta\":{\"images\":[{\"code_file\":\"C:\\\\Users\\\\Jonas Petraitis\\\\AppData\\\\Local\\\\YAPA2\\\\app-2.0.192\\\\YAPA.exe\",\"image_size\":1.50}]}}\n";

            var lines = Scrubber().ScrubEnvelope(envelope).Split('\n');

            StringAssert.Contains(lines[0], "\"sent_at\":\"2026-11-21T20:20:21.6141741+00:00\"");
            StringAssert.Contains(lines[2], "\"timestamp\":\"2026-11-21T20:20:21.6141741+00:00\"");
            StringAssert.Contains(lines[2], "\"image_size\":1.50");
            StringAssert.Contains(lines[2], @"C:\\Users\\<user>\\AppData\\Local\\YAPA2\\app-2.0.192\\YAPA.exe");
            Assert.AreEqual(Encoding.UTF8.GetByteCount(lines[2]), (int)JObject.Parse(lines[1])["length"]);
        }

        [TestMethod]
        public void ScrubEnvelope_DropsAnItemThatIsNotJson()
        {
            var envelope = "{\"event_id\":\"72b8f7f3486f4e188a104371112c0144\"}\n" +
                           "{\"type\":\"attachment\",\"length\":20}\n" +
                           "C:\\Users\\jonas\\a.log\n" +
                           "{\"type\":\"event\"}\n" +
                           "{\"message\":\"/home/jonas/x\"}\n";

            var scrubbed = Scrubber().ScrubEnvelope(envelope);

            AssertClean(scrubbed);
            Assert.IsFalse(scrubbed.Contains("attachment"));
            StringAssert.Contains(scrubbed, "/home/<user>/x");
        }

        [TestMethod]
        public void Breadcrumb_MessageAndDataAreCleaned()
        {
            var breadcrumb = new Breadcrumb(@"Updating from: C:\Users\Jonas Petraitis\AppData\Local\YAPA2", "log",
                new Dictionary<string, string> { { "file", "/home/jonas/a.wav" } }, "YAPA2", BreadcrumbLevel.Info);

            var scrubbed = Scrubber().Scrub(breadcrumb);

            AssertClean(scrubbed.Message + string.Join(" ", scrubbed.Data.Values));
            Assert.AreEqual("YAPA2", scrubbed.Category);
        }
    }
}
