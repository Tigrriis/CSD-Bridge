using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using CsdBridge.Core.Byda;
using Xunit;

namespace CsdBridge.Core.Tests
{
    /// <summary>The rules behind AIBYDA, the Before You Dig checklist.</summary>
    public class BydaChecklistTests
    {
        private static readonly DateTime Today = new DateTime(2026, 12, 3);

        private static BydaSettings Office() => new BydaSettings
        {
            ValidDays = 30,
            Authorities =
            {
                new BydaAuthority { Name = "TasWater", Assets = "Water, sewer" },
                new BydaAuthority { Name = "TasNetworks", Assets = "Electricity", Match = { "aurora" } },
                new BydaAuthority { Name = "Telstra", Assets = "Telecommunications" },
                new BydaAuthority { Name = "Council", Assets = "Stormwater", Match = { "city of" } },
            },
        };

        private static BydaResponseFile File(string path, int daysAgo = 5) =>
            new BydaResponseFile(path, 1000, Today.AddDays(-daysAgo));

        private static BydaChecklistFile Record(params (string seq, string name, string? status)[] referrals)
        {
            var record = new BydaChecklistFile { JobNumber = "51234567", EnquiryDate = "2026-11-28" };
            record.Referrals.AddRange(referrals.Select(r => new BydaReferral { Sequence = r.seq, Authority = r.name, Status = r.status }));
            return record;
        }

        // --- reading the confirmation

        [Fact]
        public void ConfirmationRowsSeparatedByTabs()
        {
            BydaConfirmation c = BydaConfirmation.Parse(
                "Job No: 51234567\r\nEnquiry date\t28/11/2026\r\n\r\n" +
                "Referral ID (Seq. no)\tAuthority Name\tPhone\tStatus\r\n" +
                "261100001\tTasWater\t13 6992\tReceived\r\n" +
                "261100002\tTelstra VICTAS\t1800 653 935\tWaiting\r\n");

            Assert.Equal("51234567", c.JobNumber);
            Assert.Equal(new DateTime(2026, 11, 28), c.EnquiryDate);
            Assert.Equal(new[] { "TasWater", "Telstra VICTAS" }, c.Referrals.Select(r => r.Authority));
            Assert.Equal(new[] { "261100001", "261100002" }, c.Referrals.Select(r => r.Sequence));
            Assert.Equal(new[] { "13 6992", "1800 653 935" }, c.Referrals.Select(r => r.Phone));
            Assert.Equal(new[] { "Received", "Waiting" }, c.Referrals.Select(r => r.Status));
        }

        [Fact]
        public void ConfirmationRowsSeparatedBySingleSpaces()
        {
            BydaConfirmation c = BydaConfirmation.Parse(
                "Seq. No. Authority Name Phone Status\n" +
                "261100001 TasNetworks Pty Ltd 132004 NOTIFIED\n" +
                "261100002 Hobart City Council (03) 6238 2711 NOTIFIED\n" +
                "261100003 NBN Co TasMania 1800687626\n");

            Assert.Equal(new[] { "TasNetworks Pty Ltd", "Hobart City Council", "NBN Co TasMania" }, c.Referrals.Select(r => r.Authority));
            Assert.Equal(new[] { "132004", "(03) 6238 2711", "1800687626" }, c.Referrals.Select(r => r.Phone));
            Assert.Equal(new[] { "NOTIFIED", "NOTIFIED", null }, c.Referrals.Select(r => r.Status));
        }

        [Fact]
        public void ALongRunOfDigitsInAPastedRowIsReadAtOnce()
        {
            // The old phone pattern took hours on this; it must finish straight away.
            var watch = System.Diagnostics.Stopwatch.StartNew();
            BydaConfirmation.Parse("261100001 A " + new string('1', 40) + " x\n");
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1));
        }

        [Fact]
        public void ConfirmationWithOneCellPerLine()
        {
            BydaConfirmation c = BydaConfirmation.Parse(
                "Enquiry date\n28/11/2026\nStart date\n05/12/2026\n" +
                "261100001\nTasWater\n136992\nNOTIFIED\n261100002\nTasGas Networks\n1802111\nNOTIFIED\n");

            Assert.Equal(new DateTime(2026, 11, 28), c.EnquiryDate);
            Assert.Equal(new[] { "TasWater", "TasGas Networks" }, c.Referrals.Select(r => r.Authority));
            Assert.Equal("1802111", c.Referrals[1].Phone);
        }

        [Fact]
        public void TextWithoutATableGivesNoReferrals()
        {
            Assert.Empty(BydaConfirmation.Parse("Thanks for your enquiry. Call 1100 with any questions.").Referrals);
            Assert.Empty(BydaConfirmation.Parse(null).Referrals);
            // The job number alone, or a repeated row, is not another referral.
            BydaConfirmation c = BydaConfirmation.Parse("Job number 51234567\n51234567 Job number\n261100001 TasWater\n261100001 TasWater\n");
            Assert.Single(c.Referrals);
        }

        // --- the checklist

        [Fact]
        public void NothingRecordedMeansNoEnquiry()
        {
            BydaChecklist list = BydaChecklist.Build(Office(), null, null, Today);
            Assert.Equal(BydaOverall.NoEnquiry, list.Overall);
            Assert.Equal(4, list.Rows.Count);
            Assert.All(list.Rows, r => Assert.Equal(BydaRowState.NothingFound, r.State));
            Assert.StartsWith("No Before You Dig enquiry", list.Headline);
        }

        [Fact]
        public void FilesAreMatchedByReferralIdThenByName()
        {
            BydaChecklistFile record = Record(
                ("261100001", "TasWater", "Received"),
                ("261100002", "Telstra VICTAS", "Waiting"),
                ("261100003", "TasNetworks Pty Ltd", null),
                ("261100004", "Hobart City Council", null));
            var files = new[]
            {
                File("261100001/plan.pdf"),
                File("Telstra/Telstra Cable Plan.pdf"),
                File("Response_261100004.pdf"),
                File("cover sheet.pdf"),
            };

            BydaChecklist list = BydaChecklist.Build(Office(), record, files, Today);

            BydaRow Row(string name) => list.Rows.Single(r => r.Authority == name);
            Assert.Equal(BydaRowState.Received, Row("TasWater").State);
            Assert.Equal("matched by referral ID", Row("TasWater").Note);
            Assert.Equal("Water, sewer", Row("TasWater").Assets);
            Assert.Equal(BydaRowState.Received, Row("Telstra VICTAS").State);
            Assert.Equal("matched by name", Row("Telstra VICTAS").Note);
            Assert.Equal(BydaRowState.Waiting, Row("TasNetworks Pty Ltd").State);
            Assert.Equal(BydaRowState.Received, Row("Hobart City Council").State);
            Assert.Equal(new[] { "cover sheet.pdf" }, list.Unmatched.Select(f => f.RelativePath));
            Assert.Equal(BydaOverall.Incomplete, list.Overall);
            Assert.Equal("Waiting on 1 of 4 authorities", list.Headline);
            Assert.Equal(4, list.Rows.Count); // every office entry is covered by a referral
        }

        [Fact]
        public void AnExpectedOwnerBydaDidNotReferToIsFlagged()
        {
            BydaChecklistFile record = Record(("261100001", "TasWater", null));
            BydaChecklist list = BydaChecklist.Build(Office(), record, new[] { File("TasWater.pdf") }, Today);

            Assert.Equal(BydaRowState.NotReferred, list.Rows.Single(r => r.Authority == "Telstra").State);
            Assert.Equal(BydaOverall.Incomplete, list.Overall);
            Assert.Equal("3 expected authorities have no response", list.Headline);

            record.NotApplicable["Telstra"] = "No Telstra assets in the street";
            record.NotApplicable["TasNetworks"] = "";
            record.NotApplicable["Council"] = "";
            list = BydaChecklist.Build(Office(), record, new[] { File("TasWater.pdf") }, Today);
            Assert.Equal(BydaRowState.NotApplicable, list.Rows.Single(r => r.Authority == "Telstra").State);
            Assert.Contains("No Telstra assets", list.Rows.Single(r => r.Authority == "Telstra").Note);
            Assert.Equal(BydaOverall.Complete, list.Overall);
            Assert.Equal("All 1 responses received", list.Headline);
        }

        [Fact]
        public void ReceivedOnBydaButNoFileIsStillWaiting()
        {
            BydaChecklistFile record = Record(("261100001", "TasWater", "Received"));
            BydaRow row = BydaChecklist.Build(new BydaSettings(), record, new BydaResponseFile[0], Today).Rows.Single();
            Assert.Equal(BydaRowState.Waiting, row.State);
            Assert.Contains("no file from them", row.Note);
        }

        [Fact]
        public void TwoCouncilsAreNotConfusedByTheWordCouncil()
        {
            BydaChecklistFile record = Record(
                ("261100001", "Hobart City Council", null),
                ("261100002", "Glenorchy City Council", null));
            BydaChecklist list = BydaChecklist.Build(Office(), record, new[] { File("Glenorchy City Council/stormwater.pdf") }, Today);

            Assert.Equal(BydaRowState.Waiting, list.Rows.Single(r => r.Authority == "Hobart City Council").State);
            Assert.Equal(BydaRowState.Received, list.Rows.Single(r => r.Authority == "Glenorchy City Council").State);
            Assert.All(list.Rows.Where(r => r.Referred), r => Assert.Equal("Stormwater", r.Assets));
        }

        [Fact]
        public void WithNoConfirmationTheOfficeListIsCheckedAgainstTheFiles()
        {
            var files = new[] { File("Aurora - HV plan.pdf"), File("city of hobart.pdf"), File("unknown.pdf") };
            BydaChecklist list = BydaChecklist.Build(Office(), new BydaChecklistFile(), files, Today);

            Assert.Equal(BydaRowState.Received, list.Rows.Single(r => r.Authority == "TasNetworks").State);
            Assert.Equal(BydaRowState.Received, list.Rows.Single(r => r.Authority == "Council").State);
            Assert.Equal(BydaRowState.NothingFound, list.Rows.Single(r => r.Authority == "TasWater").State);
            Assert.Equal(BydaOverall.Incomplete, list.Overall);
            Assert.True(list.DateFromFiles);
            Assert.Equal(5, list.AgeDays);
        }

        [Fact]
        public void AFileOrFolderCanBeAssignedByHand()
        {
            BydaChecklistFile record = Record(("261100001", "TasWater", null));
            record.Assigned["Scans"] = "TasWater";
            record.Assigned["misc/gas.pdf"] = "TasGas";
            var files = new[] { File("Scans/page1.pdf"), File("Scans/sub/page2.pdf"), File("misc/gas.pdf"), File("misc/other.pdf") };

            BydaChecklist list = BydaChecklist.Build(new BydaSettings(), record, files, Today);

            Assert.Equal(2, list.Rows.Single(r => r.Authority == "TasWater").Files.Count);
            Assert.Equal("assigned by hand", list.Rows.Single(r => r.Authority == "TasWater").Note);
            Assert.Equal(BydaRowState.Received, list.Rows.Single(r => r.Authority == "TasGas").State);
            Assert.Equal(new[] { "misc/other.pdf" }, list.Unmatched.Select(f => f.RelativePath));
        }

        [Fact]
        public void AnOldEnquiryIsStaleEvenWhenComplete()
        {
            BydaChecklistFile record = Record(("261100001", "TasWater", null));
            record.EnquiryDate = "2026-10-01";
            BydaChecklist list = BydaChecklist.Build(new BydaSettings(), record, new[] { File("TasWater.pdf") }, Today);

            Assert.Equal(BydaOverall.Complete, list.Overall);
            Assert.True(list.Stale);
            Assert.Equal(63, list.AgeDays);
            Assert.Equal("All responses received, but the enquiry is 63 days old", list.Headline);
            Assert.Contains("lodge a new enquiry", list.Detail);

            record.EnquiryDate = "2026-11-03"; // exactly 30 days: still current
            Assert.False(BydaChecklist.Build(new BydaSettings(), record, new[] { File("TasWater.pdf") }, Today).Stale);
        }

        [Fact]
        public void TheShippedOfficeListLoads()
        {
            BydaSettings settings = BydaSettings.Load(Path.Combine(AppContext.BaseDirectory, "byda-authorities.json"));
            Assert.Equal(30, settings.ValidDays);
            Assert.Contains(settings.Authorities, a => a.Name == "TasWater" && a.Assets == "Water, sewer");

            // BYDA's own names for them land on the office's entries.
            BydaChecklistFile record = Record(
                ("261100001", "Tas Water Corporation", null),
                ("261100002", "NBN Co TasMania", null),
                ("261100003", "Tas Gas Networks", null),
                ("261100004", "City of Launceston", null),
                ("261100005", "Vocus Communications", null));
            BydaChecklist list = BydaChecklist.Build(settings, record, new BydaResponseFile[0], Today);
            Assert.Equal(new[] { true, true, true, true, false }, list.Rows.Where(r => r.Referred).Select(r => r.Expected));
            Assert.Equal(new[] { "TasNetworks", "Telstra" }, list.Rows.Where(r => r.State == BydaRowState.NotReferred).Select(r => r.Authority));
        }

        // --- the record and the files on disk

        [Fact]
        public void TheRecordIsFoundFromFoldersBelowItAndKeepsARelativeResponsesPath()
        {
            string root = Path.Combine(Path.GetTempPath(), "byda-" + Guid.NewGuid().ToString("N"));
            try
            {
                string cad = Directory.CreateDirectory(Path.Combine(root, "Job", "CAD", "Sheets")).FullName;
                string responses = Directory.CreateDirectory(Path.Combine(root, "Job", "BYDA", "51234567")).FullName;
                System.IO.File.WriteAllText(Path.Combine(responses, "TasWater.pdf"), "x");
                Assert.Null(BydaChecklistFile.Find(cad));

                var record = new BydaChecklistFile();
                record.SetConfirmation(BydaConfirmation.Parse("Job 51234567\nEnquiry date 28/11/2026\n261100001\tTasWater\t136992\tNotified"));
                record.SetResponses(responses);
                record.Save(Path.Combine(root, "Job", "CAD"));

                string? found = BydaChecklistFile.Find(cad);
                Assert.Equal(Path.Combine(root, "Job", "CAD", BydaChecklistFile.FileName), found);
                BydaChecklistFile loaded = BydaChecklistFile.Load(found!);
                Assert.Equal(Path.Combine("..", "BYDA", "51234567"), loaded.Responses);
                Assert.Equal(responses, loaded.ResponsesFullPath);
                Assert.Equal("51234567", loaded.JobNumber);
                Assert.Equal(new DateTime(2026, 11, 28), loaded.EnquiryDateValue);
                Assert.Equal("TasWater", loaded.Referrals.Single().Authority);

                // Moved up a folder, it still points at the same responses.
                loaded.Save(Path.Combine(root, "Job"));
                Assert.Equal(Path.Combine("BYDA", "51234567"), loaded.Responses);
                Assert.Equal(responses, BydaChecklistFile.Load(loaded.Path!).ResponsesFullPath);

                List<BydaResponseFile> files = BydaResponses.List(responses, out bool truncated);
                Assert.False(truncated);
                Assert.Equal("TasWater.pdf", files.Single().RelativePath);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Fact]
        public void AZipIsListedAndExtractedWithoutLeavingItsFolder()
        {
            string root = Path.Combine(Path.GetTempPath(), "byda-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string zipPath = Path.Combine(root, "responses.zip");
                using (ZipArchive zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    foreach (string name in new[] { "Telstra/plan.pdf", "TasWater.pdf", "../escaped.pdf" })
                    {
                        using (var writer = new StreamWriter(zip.CreateEntry(name).Open()))
                        {
                            writer.Write("pdf");
                        }
                    }

                    zip.CreateEntry("Empty/");
                }

                List<BydaResponseFile> files = BydaResponses.List(zipPath, out _);
                Assert.Equal(3, files.Count);
                Assert.Contains(files, f => f.RelativePath == "Telstra/plan.pdf" && f.TopFolder == "Telstra" && f.Name == "plan.pdf");

                string target = Path.Combine(root, "out");
                Assert.Equal(2, BydaResponses.Extract(zipPath, target));
                Assert.True(System.IO.File.Exists(Path.Combine(target, "Telstra", "plan.pdf")));
                Assert.False(System.IO.File.Exists(Path.Combine(root, "escaped.pdf")));
                Assert.Equal(0, BydaResponses.Extract(zipPath, target)); // nothing is overwritten
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }
    }
}
