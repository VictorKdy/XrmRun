using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using XrmRun.Host.Fake;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 5 (Csv, Json, SaveFile, DownloadFileColumn, Link, Log), 8.4 (files) through ScriptHost.Run. Paths are relative to the
    // repo root, which is a throwaway folder per test.
    public class ScriptHostOutputTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostOutputTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        RunResult RunScript(string body, RecordingOrganizationService service = null, RunStatus expected = RunStatus.Success, string consts = "", string webUrl = null)
        {
            var source = "using System;\nusing System.Collections.Generic;\nusing System.IO;\nusing System.Linq;\nusing Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Query;\nusing XrmRun;\n"
                + "public class S : IScript\n{\n    " + TestScripts.TargetDev + "\n" + consts
                + "    public void Run(Ctx ctx)\n    {\n" + body + "\n    }\n}";
            var request = new RunRequest(source, _repo) { Alias = "dev", Service = service ?? TestTarget.Service(), WebUrl = webUrl };
            var run = Task.Run(() => ScriptHost.Run(request));
            Assert.True(run.Wait(TimeSpan.FromSeconds(30)), "The run did not end within 30 s.");
            var result = run.Result;
            Assert.True(result.Status == expected, result.Summary() + string.Join(" | ", result.CompileErrors));
            return result;
        }

        static JObject RunJson(RunResult result) => JObject.Parse(File.ReadAllText(Path.Combine(result.RunFolder, "run.json")));

        static string[] Files(RunResult result) => RunJson(result)["files"].Select(f => (string)f["path"]).ToArray();

        static string[] ScriptLines(RunResult result) => result.Log.Skip(1).ToArray();

        string RepoFile(string path) => Path.Combine(_repo, path);

        [Fact]
        public void SaveFile_writes_the_bytes_under_the_repo_root_and_lists_the_file_in_run_json()
        {
            var result = RunScript(@"
        ctx.SaveFile(""out/blob.bin"", new byte[] { 0, 1, 2, 255 });");

            Assert.Equal(new byte[] { 0, 1, 2, 255 }, File.ReadAllBytes(RepoFile(@"out\blob.bin")));
            Assert.Equal(new[] { "out/blob.bin" }, Files(result));
            Assert.Equal(new[] { "out/blob.bin" }, result.Files.Select(f => f.Path));
            Assert.Contains("SaveFile · out/blob.bin (4 bytes)", ScriptLines(result));
        }

        const string ContosoId = "6f1c2b9e-3a4d-4e5f-8a7b-0c1d2e3f4a01", ParentId = "6f1c2b9e-3a4d-4e5f-8a7b-0c1d2e3f4a02";

        [Fact]
        public void Json_writes_indented_utf8_without_bom_and_sdk_values_as_plain_objects()
        {
            var result = RunScript(@"
        var id = new Guid(""" + ContosoId + @""");
        ctx.Json(""out/data.json"", new
        {
            name = ""Contoso Ltd"", count = 3, at = new DateTime(2026, 12, 1, 9, 30, 0, DateTimeKind.Utc),
            account = new EntityReference(""account"", id) { Name = ""Contoso"" },
            record = new Entity(""account"", id)
            {
                [""name""] = ""Contoso"", [""industrycode""] = new OptionSetValue(3), [""revenue""] = new Money(1250.5m),
                [""parentaccountid""] = new EntityReference(""account"", new Guid(""" + ParentId + @"""))
            }
        });");

            var bytes = File.ReadAllBytes(RepoFile(@"out\data.json"));
            Assert.Equal((byte)'{', bytes[0]);
            var text = Encoding.UTF8.GetString(bytes);
            Assert.Contains("\n  \"name\"", text.Replace("\r", ""));
            var expected = ParseExact(@"{
                ""name"": ""Contoso Ltd"", ""count"": 3, ""at"": ""2026-12-01T09:30:00Z"",
                ""account"": { ""logicalName"": ""account"", ""id"": """ + ContosoId + @""", ""name"": ""Contoso"" },
                ""record"": { ""logicalName"": ""account"", ""id"": """ + ContosoId + @""", ""attributes"": {
                    ""name"": ""Contoso"", ""industrycode"": { ""option"": 3 }, ""revenue"": { ""money"": 1250.5 },
                    ""parentaccountid"": { ""logicalName"": ""account"", ""id"": """ + ParentId + @""" } } }
            }");
            Assert.True(JToken.DeepEquals(expected, ParseExact(text)), text);
            Assert.Equal(new[] { "out/data.json" }, Files(result));
            Assert.Contains("Json · out/data.json", ScriptLines(result));
        }

        static readonly byte[] Bom = { 0xEF, 0xBB, 0xBF };

        // The file's text after its BOM, which it must have (Excel reads UTF-8 only with it).
        string CsvText(string path)
        {
            var bytes = File.ReadAllBytes(RepoFile(path));
            Assert.Equal(Bom, bytes.Take(3));
            return new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
        }

        [Fact]
        public void Csv_of_entities_has_a_header_from_every_column_quotes_where_needed_and_writes_raw_values_invariantly()
        {
            var result = RunScript(@"
        var id = new Guid(""" + ContosoId + @""");
        var parent = new Guid(""" + ParentId + @""");
        var rows = new List<Entity>
        {
            new Entity(""account"", id)
            {
                [""accountid""] = id, [""name""] = ""Contoso, Ltd"", [""description""] = ""Says \""hi\""\nline 2"", [""industrycode""] = new OptionSetValue(3),
                [""revenue""] = new Money(1250.5m), [""parentaccountid""] = new EntityReference(""account"", parent) { Name = ""Fabrikam"" },
                [""createdon""] = new DateTime(2026, 12, 1, 9, 30, 0, DateTimeKind.Utc), [""donotemail""] = true, [""exchangerate""] = 1.25m
            },
            new Entity(""account"", parent) { [""accountid""] = parent, [""name""] = ""Élan Café"", [""fax""] = "" 555-0100"" }
        };
        rows[0].FormattedValues[""industrycode""] = ""Consulting"";
        ctx.Csv(""out/accounts.csv"", rows);");

            Assert.Equal(
                "accountid,name,description,industrycode,revenue,parentaccountid,createdon,donotemail,exchangerate,fax\r\n"
                + ContosoId + ",\"Contoso, Ltd\",\"Says \"\"hi\"\"\nline 2\",3,1250.5," + ParentId + ",2026-12-01T09:30:00Z,true,1.25,\r\n"
                + ParentId + ",Élan Café,,,,,,,,\" 555-0100\"\r\n",
                CsvText(@"out\accounts.csv"));
            Assert.Equal(new[] { "out/accounts.csv" }, Files(result));
            Assert.Contains("Csv · out/accounts.csv (2 rows)", ScriptLines(result));
        }

        [Fact]
        public void Csv_of_objects_takes_its_header_from_their_properties_and_dictionary_keys()
        {
            RunScript(@"
        var rows = new List<object> { new { Name = ""Ana"", Age = 31 }, new { Name = ""Bo"", Age = (int?)null }, new Dictionary<string, object> { { ""Name"", ""Cy"" }, { ""City"", ""Lyon"" } } };
        ctx.Csv(""out/people.csv"", rows);");

            Assert.Equal("Name,Age,City\r\nAna,31,\r\nBo,,\r\nCy,,Lyon\r\n", CsvText(@"out\people.csv"));
        }

        [Fact]
        public void A_csv_whose_rows_fail_part_way_leaves_the_previous_file_and_no_temporary_file()
        {
            var result = RunScript(@"
        ctx.SaveFile(""out/keep.csv"", new byte[] { 65 });
        IEnumerable<object> Rows() { yield return new { A = 1 }; throw new InvalidOperationException(""the query failed""); }
        ctx.Csv(""out/keep.csv"", Rows());", expected: RunStatus.Failed);

            Assert.Equal("InvalidOperationException: the query failed", result.Message);
            Assert.Equal(new[] { "keep.csv" }, Directory.GetFiles(RepoFile("out")).Select(Path.GetFileName));
            Assert.Equal(new byte[] { 65 }, File.ReadAllBytes(RepoFile(@"out\keep.csv")));
        }

        const string WebUrl = "https://contoso-dev.crm.example/";
        const string ContosoForm = "https://contoso-dev.crm.example/main.aspx?etn=account&id=" + ContosoId + "&pagetype=entityrecord";

        [Theory]
        [InlineData(WebUrl)]
        [InlineData("https://contoso-dev.crm.example")]
        public void Link_is_the_record_form_url_of_the_connection(string webUrl)
        {
            var result = RunScript("        ctx.Log(\"link \", ctx.Link(new EntityReference(\"account\", new Guid(\"" + ContosoId + "\"))));", webUrl: webUrl);

            Assert.Equal(new[] { "link " + ContosoForm }, ScriptLines(result));
        }

        [Fact]
        public void Log_writes_an_entity_reference_with_its_record_link()
        {
            var result = RunScript(@"
        var id = new Guid(""" + ContosoId + @""");
        ctx.Log(""created "", new EntityReference(""account"", id), "" then "", new EntityReference(""account"", id) { Name = ""Contoso"" });", webUrl: WebUrl);

            Assert.Equal(new[] { "created account " + ContosoId + " <" + ContosoForm + "> then account \"Contoso\" " + ContosoId + " <" + ContosoForm + ">" }, ScriptLines(result));
        }

        [Fact]
        public void Without_the_connection_web_address_Log_writes_the_record_alone_and_Link_fails_the_step()
        {
            var result = RunScript(@"
        var record = new EntityReference(""account"", new Guid(""" + ContosoId + @"""));
        ctx.Log(""record "", record);
        ctx.Link(record);", expected: RunStatus.Failed);

            Assert.Equal(new[] { "record account " + ContosoId }, ScriptLines(result));
            Assert.Equal("InvalidOperationException: Link: this connection's web address is unknown, so XrmRun can't build a record link.", result.Message);
        }

        const int BlockSize = 4 * 1024 * 1024;

        // A file column's content, sent with the SDK's upload messages, as on any environment with that column.
        static void Upload(RecordingOrganizationService service, Microsoft.Xrm.Sdk.EntityReference record, string column, string fileName, byte[] content)
        {
            var start = new Microsoft.Xrm.Sdk.OrganizationRequest("InitializeFileBlocksUpload") { ["Target"] = record, ["FileAttributeName"] = column, ["FileName"] = fileName };
            var token = (string)service.Execute(start).Results["FileContinuationToken"];
            var blocks = new System.Collections.Generic.List<string>();
            for (var offset = 0; offset < content.Length; offset += BlockSize)
            {
                var blockId = Convert.ToBase64String(Guid.NewGuid().ToByteArray());
                var data = content.Skip(offset).Take(BlockSize).ToArray();
                service.Execute(new Microsoft.Xrm.Sdk.OrganizationRequest("UploadBlock") { ["BlockId"] = blockId, ["BlockData"] = data, ["FileContinuationToken"] = token });
                blocks.Add(blockId);
            }
            service.Execute(new Microsoft.Xrm.Sdk.OrganizationRequest("CommitFileBlocksUpload")
            {
                ["FileContinuationToken"] = token, ["FileName"] = fileName, ["MimeType"] = "application/pdf", ["BlockList"] = blocks.ToArray()
            });
        }

        [Fact]
        public void DownloadFileColumn_reads_the_file_in_4_MB_blocks_in_DryRun_and_writes_it()
        {
            var service = TestTarget.Service();
            var content = Enumerable.Range(0, 2 * BlockSize + 123).Select(i => (byte)(i * 31 % 251)).ToArray();
            var id = service.Create(new Microsoft.Xrm.Sdk.Entity("new_contract") { ["new_name"] = "Contoso contract" });
            try
            {
                Upload(service, new Microsoft.Xrm.Sdk.EntityReference("new_contract", id), "new_document", "contract.pdf", content);
                var sentBefore = service.Requests.Count;

                var result = RunScript("        ctx.DownloadFileColumn(new EntityReference(\"new_contract\", new Guid(\"" + id + "\")), \"new_document\", \"out/contract.pdf\");",
                    service, consts: "    const bool DryRun = true; // @host\n");

                Assert.Equal(content, File.ReadAllBytes(RepoFile(@"out\contract.pdf")));
                var sent = service.Requests.Skip(sentBefore).ToArray();
                Assert.Equal(new[] { "InitializeFileBlocksDownload", "DownloadBlock", "DownloadBlock", "DownloadBlock" }, sent.Select(r => r.RequestName));
                Assert.Equal(new object[] { 0L, (long)BlockSize, 2L * BlockSize }, sent.Skip(1).Select(r => r.Parameters["Offset"]));
                Assert.Empty(result.Writes);
                Assert.Equal(new[] { "out/contract.pdf" }, Files(result));
                Assert.Contains("DownloadFileColumn · new_contract " + id + " new_document → out/contract.pdf (" + content.Length + " bytes, 3 blocks)", ScriptLines(result));
            }
            finally
            {
                service.Delete("new_contract", id);
            }
        }

        [Fact]
        public void DownloadFileColumn_of_a_column_without_a_file_fails_the_step_and_writes_nothing()
        {
            var service = TestTarget.Service();
            var id = service.Create(new Microsoft.Xrm.Sdk.Entity("new_contract") { ["new_name"] = "Contoso contract" });
            try
            {
                var result = RunScript("        ctx.DownloadFileColumn(new EntityReference(\"new_contract\", new Guid(\"" + id + "\")), \"new_document\", \"out/contract.pdf\");",
                    service, expected: RunStatus.Failed);

                Assert.Equal(RunErrorType.Dataverse, Assert.Single(result.Errors).Type);
                Assert.False(Directory.Exists(RepoFile("out")) && Directory.EnumerateFileSystemEntries(RepoFile("out")).Any());
                Assert.Empty(Files(result));
            }
            finally
            {
                service.Delete("new_contract", id);
            }
        }

        // Dates stay text, so the test sees the exact JSON written.
        static JToken ParseExact(string json)
        {
            using (var reader = new Newtonsoft.Json.JsonTextReader(new StringReader(json)) { DateParseHandling = Newtonsoft.Json.DateParseHandling.None })
                return JToken.ReadFrom(reader);
        }

        [Fact]
        public void Log_links_are_urls_and_repo_files_that_exist_under_the_repo_root()
        {
            var result = RunScript("        ctx.SaveFile(\"out/blob.bin\", new byte[] { 1 });\n        ctx.SaveFile(\"report.pdf\", new byte[] { 2 });");
            var line = "wrote out/blob.bin, report.pdf, out/missing.bin, ctx.Log and <" + ContosoForm + ">";

            var links = ScriptHost.FindLogLinks(_repo, line);

            Assert.Equal(new[] { "File " + RepoFile(@"out\blob.bin"), "File " + RepoFile("report.pdf"), "Url " + ContosoForm },
                links.Select(l => l.Opens + " " + l.Target));
            Assert.Equal("out/blob.bin", line.Substring(links[0].Start, links[0].Length));
            Assert.Empty(ScriptHost.FindLogLinks(null, "out/blob.bin"));
            Assert.Equal(new[] { "out/blob.bin", "report.pdf" }, Files(result));
        }

        [Fact]
        public void A_logged_path_through_a_junction_that_leads_out_of_the_repo_is_not_a_link()
        {
            var outside = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "secret.txt"), "x");
            try
            {
                MakeJunction(RepoFile("linked"), outside);

                Assert.Empty(ScriptHost.FindLogLinks(_repo, "see linked/secret.txt"));
            }
            finally
            {
                if (Directory.Exists(RepoFile("linked"))) Directory.Delete(RepoFile("linked"));
                Directory.Delete(outside, true);
            }
        }

        // C# verbatim text for a path inside a script.
        static string Literal(string path) => "@\"" + path.Replace("\"", "\"\"") + "\"";

        [Theory]
        [InlineData(@"..\outside.bin", "is outside the repo root")]
        [InlineData("out/../../outside.bin", "is outside the repo root")]
        [InlineData(".xrmrun/runs/S/forged.json", "is inside .xrmrun, which XrmRun keeps for itself")]
        [InlineData(".XRMRUN/x.bin", "is inside .xrmrun, which XrmRun keeps for itself")]
        [InlineData(".git/config", "is inside .git, which XrmRun keeps for itself")]
        [InlineData(".git./hooks/x", "is inside .git, which XrmRun keeps for itself")]
        [InlineData("out/a.bin:hidden", "is not a valid file path")]
        [InlineData("", "is not a valid file path")]
        [InlineData(".", "is not a valid file path")]
        [InlineData("out/NUL", "names a Windows device, not a file")]
        [InlineData("out/con.csv", "names a Windows device, not a file")]
        [InlineData("COM1.txt", "names a Windows device, not a file")]
        public void A_path_outside_the_repo_root_or_inside_its_reserved_folders_fails_the_step_and_writes_nothing(string path, string reason)
        {
            var result = RunScript("        ctx.SaveFile(" + Literal(path) + ", new byte[] { 1 });", expected: RunStatus.Failed);

            Assert.Contains("SaveFile: \"" + path + "\" " + reason, result.Message);
            Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_repo), "outside.bin")));
            Assert.Empty(Files(result));
        }

        [Fact]
        public void A_full_path_elsewhere_fails_the_step()
        {
            var elsewhere = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N") + ".bin");

            var result = RunScript("        ctx.SaveFile(" + Literal(elsewhere) + ", new byte[] { 1 });", expected: RunStatus.Failed);

            Assert.Contains("is outside the repo root", result.Message);
            Assert.False(File.Exists(elsewhere));
        }

        [Fact]
        public void A_full_path_inside_the_repo_root_is_written_and_listed_relative()
        {
            var result = RunScript("        ctx.SaveFile(" + Literal(RepoFile(@"out\full.bin")) + ", new byte[] { 7 });");

            Assert.Equal(new[] { "out/full.bin" }, Files(result));
        }

        [Fact]
        public void A_junction_inside_the_repo_that_points_elsewhere_is_refused()
        {
            var outside = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(outside);
            try
            {
                MakeJunction(RepoFile("linked"), outside);

                var result = RunScript("        ctx.SaveFile(\"linked/escaped.bin\", new byte[] { 1 });", expected: RunStatus.Failed);

                Assert.Contains("SaveFile: \"linked/escaped.bin\" is outside the repo root", result.Message);
                Assert.False(File.Exists(Path.Combine(outside, "escaped.bin")));
            }
            finally
            {
                // Removing the junction leaves its target alone.
                if (Directory.Exists(RepoFile("linked"))) Directory.Delete(RepoFile("linked"));
                Directory.Delete(outside, true);
            }
        }

        [Fact]
        public void A_junction_inside_the_repo_that_points_into_the_run_root_is_refused()
        {
            Directory.CreateDirectory(RepoFile(".xrmrun"));
            MakeJunction(RepoFile("innocent"), RepoFile(".xrmrun"));

            var result = RunScript("        ctx.SaveFile(\"innocent/forged.json\", new byte[] { 1 });", expected: RunStatus.Failed);

            Assert.Contains("SaveFile: \"innocent/forged.json\" is inside .xrmrun", result.Message);
            Directory.Delete(RepoFile("innocent"));
        }

        // A directory junction needs no admin rights; mklink is a cmd built-in.
        static void MakeJunction(string link, string target)
        {
            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (var process = System.Diagnostics.Process.Start(start))
            {
                process.StandardOutput.ReadToEnd();
                Assert.True(process.WaitForExit(10000) && process.ExitCode == 0, "mklink /J failed.");
            }
        }
    }
}
