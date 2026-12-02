using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 7.6: a bridge validate refuses a script whose semantic model references reflection (typeof and nameof aside),
    // Activator, Assembly.Load*, System.Net, System.ServiceModel (but for its faults), System.Diagnostics.Process, P/Invoke, AppDomain, Marshal, or builds a Dataverse client
    // of its own; Blocked with blocked.layer Guard, the rule and the source line. Off with Layer A's "Unrestricted code"; never for
    // manual runs.
    public class ScriptHostCodeGuardTests : IDisposable
    {
        readonly string _repo = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostCodeGuardTests() => Directory.CreateDirectory(_repo);

        public void Dispose() => Directory.Delete(_repo, true);

        // The body goes on line 9, a member on line 6; extra usings come first on line 1, extra types after the class.
        static string Script(string body, string member = "", string usings = "", string types = "") =>
            usings + "\n"
            + "using XrmRun;\n"
            + "public class S : IScript\n"
            + "{\n"
            + "    const string TargetEnv = \"dev\"; // @host\n"
            + "    " + member + "\n"
            + "    public void Run(Ctx ctx)\n"
            + "    {\n"
            + "        " + body + "\n"
            + "    }\n"
            + "}\n"
            + types;

        static LayerAPolicy Dev(bool unrestricted = false, bool confirmed = true)
        {
            var policy = LayerAPolicy.Defaults(EnvironmentTag.Dev);
            policy.TagConfirmed = confirmed;
            policy.UnrestrictedCodeViaBridge = unrestricted;
            return policy;
        }

        ValidateResult Validate(string source, RunMode mode = RunMode.Bridge, LayerAPolicy policy = null) =>
            ScriptHost.Validate(new ValidateRequest(source, mode) { Alias = "dev", ConnectionName = "Contoso Dev", Policy = policy ?? Dev(), RepoRoot = _repo });

        void AssertGuarded(ValidateResult result, string rule, int line, string code)
        {
            Assert.True(result.Status == ValidateStatus.Blocked, result.Summary);
            Assert.Equal(BlockLayer.Guard, result.Blocked.Layer);
            Assert.Equal(rule + " is not allowed in bridge runs", result.Blocked.Rule);
            Assert.Equal("line " + line + ", " + code, result.Blocked.Request);
        }

        [Theory]
        [InlineData("var m = typeof(string).GetMethod(\"Trim\", new System.Type[0]);", "Reflection", "var m = typeof(string).GetMethod(\"Trim\", new System.Type[0])")]
        [InlineData("var name = ctx.GetType().Assembly.FullName;", "Reflection", "var name = ctx.GetType().Assembly.FullName")]
        [InlineData("typeof(string).InvokeMember(\"Trim\", 0, null, \"x\", null);", "Reflection", "typeof(string).InvokeMember(\"Trim\", 0, null, \"x\", null)")]
        [InlineData("var d = System.Delegate.CreateDelegate(typeof(System.Action), ctx, \"CheckCancel\");", "Reflection", "var d = System.Delegate.CreateDelegate(typeof(System.Action), ctx, \"CheckCancel\")")]
        [InlineData("var t = System.Type.GetType(\"System.Diagnostics.Process, System\");", "Reflection", "var t = System.Type.GetType(\"System.Diagnostics.Process, System\")")]
        [InlineData("var o = System.ComponentModel.TypeDescriptor.CreateInstance(null, typeof(object), null, null);", "Reflection", "var o = System.ComponentModel.TypeDescriptor.CreateInstance(null, typeof(object), null, null)")]
        [InlineData("var o = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(object));", "Reflection", "var o = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(object))")]
        [InlineData("System.Linq.Expressions.Expression.Lambda<System.Action>(System.Linq.Expressions.Expression.Call(typeof(System.Console), \"Beep\", null)).Compile()();", "Expression trees (System.Linq.Expressions)", "System.Linq.Expressions.Expression.Lambda<System.Action>(System.Linq.Expressions.Expression.Call(typ...")]
        [InlineData("System.Reflection.Assembly.Load(\"System.Web\");", "Assembly.Load", "System.Reflection.Assembly.Load(\"System.Web\")")]
        [InlineData("System.Reflection.Assembly.LoadFrom(@\"C:\\tools\\x.dll\");", "Assembly.Load", "System.Reflection.Assembly.LoadFrom(@\"C:\\tools\\x.dll\")")]
        [InlineData("var o = System.Activator.CreateInstance(typeof(System.Text.StringBuilder));", "Activator", "var o = System.Activator.CreateInstance(typeof(System.Text.StringBuilder))")]
        [InlineData("var web = new System.Net.WebClient();", "System.Net (HTTP, sockets)", "var web = new System.Net.WebClient()")]
        [InlineData("var request = System.Net.WebRequest.Create(\"https://contoso.example/\");", "System.Net (HTTP, sockets)", "var request = System.Net.WebRequest.Create(\"https://contoso.example/\")")]
        [InlineData("var tcp = new System.Net.Sockets.TcpClient();", "System.Net (HTTP, sockets)", "var tcp = new System.Net.Sockets.TcpClient()")]
        [InlineData("System.Diagnostics.Process.Start(\"notepad.exe\");", "System.Diagnostics.Process", "System.Diagnostics.Process.Start(\"notepad.exe\")")]
        [InlineData("var info = new System.Diagnostics.ProcessStartInfo(\"cmd.exe\");", "System.Diagnostics.Process", "var info = new System.Diagnostics.ProcessStartInfo(\"cmd.exe\")")]
        [InlineData("var domain = System.AppDomain.CurrentDomain;", "AppDomain", "var domain = System.AppDomain.CurrentDomain")]
        [InlineData("var memory = System.Runtime.InteropServices.Marshal.AllocHGlobal(16);", "Marshal", "var memory = System.Runtime.InteropServices.Marshal.AllocHGlobal(16)")]
        public void Each_guarded_reference_blocks_with_its_rule_and_source_line(string body, string rule, string code)
        {
            AssertGuarded(Validate(Script(body)), rule, 9, code);
        }

        // Spec 7.6: XML read from a string, which may be a URL (an HTTP request the service wrapper never sees).
        [Theory]
        [InlineData("var x = System.Xml.Linq.XDocument.Load(\"https://contoso.example/feed.xml\");", "XDocument.Load")]
        [InlineData("var x = System.Xml.Linq.XElement.Load(@\"C:\\data\\feed.xml\", System.Xml.Linq.LoadOptions.None);", "XElement.Load")]
        [InlineData("new System.Xml.XmlDocument().Load(\"https://contoso.example/feed.xml\");", "XmlDocument.Load")]
        [InlineData("var r = System.Xml.XmlReader.Create(\"https://contoso.example/feed.xml\");", "XmlReader.Create")]
        [InlineData("var r = new System.Xml.XmlTextReader(\"https://contoso.example/feed.xml\");", "XmlTextReader")]
        [InlineData("var d = new System.Xml.XPath.XPathDocument(\"https://contoso.example/feed.xml\");", "XPathDocument")]
        [InlineData("new System.Xml.Xsl.XslCompiledTransform().Load(\"https://contoso.example/style.xslt\");", "XslCompiledTransform.Load")]
        [InlineData("new System.Xml.Xsl.XslCompiledTransform().Transform(\"https://contoso.example/a.xml\", \"out.xml\");", "XslCompiledTransform.Transform")]
        [InlineData("new System.Xml.Schema.XmlSchemaSet().Add(null, \"https://contoso.example/a.xsd\");", "XmlSchemaSet.Add")]
        [InlineData("var s = System.Xml.Schema.XmlSchema.Read(System.Xml.XmlReader.Create(\"a.xsd\"), null);", "XmlReader.Create")]
        [InlineData("new System.Xml.Xsl.XslTransform().Load(\"https://contoso.example/style.xslt\");", "XslTransform.Load")]
        [InlineData("new System.Xml.Xsl.XslTransform().Transform(\"https://contoso.example/a.xml\", \"out.xml\");", "XslTransform.Transform")]
        public void XML_read_from_a_URL_or_path_string_blocks(string body, string what)
        {
            var result = Validate(Script(body));

            AssertGuarded(result, what + " with a URL or path string", 9, body.TrimEnd(';'));
        }

        // Scripts don't reference System.Data today; classes of the same full name stand in for DataSet and DataTable.
        const string DataTypes = "namespace System.Data {"
            + " public class DataSet { public void ReadXml(string fileName) { } public void ReadXml(System.IO.Stream stream) { }"
            + " public void ReadXmlSchema(string fileName) { } public void ReadXmlSchema(System.IO.TextReader reader) { } public void InferXmlSchema(string fileName, string[] nsArray) { } }"
            + " public class DataTable { public void ReadXml(string fileName) { } public void ReadXml(System.IO.Stream stream) { } public void ReadXmlSchema(string fileName) { } } }";

        [Theory]
        [InlineData("new System.Data.DataSet().ReadXml(\"https://contoso.example/a.xml\");", "DataSet.ReadXml")]
        [InlineData("new System.Data.DataSet().ReadXmlSchema(\"https://contoso.example/a.xsd\");", "DataSet.ReadXmlSchema")]
        [InlineData("new System.Data.DataSet().InferXmlSchema(\"https://contoso.example/a.xml\", null);", "DataSet.InferXmlSchema")]
        [InlineData("new System.Data.DataTable().ReadXml(\"https://contoso.example/a.xml\");", "DataTable.ReadXml")]
        [InlineData("new System.Data.DataTable().ReadXmlSchema(\"https://contoso.example/a.xsd\");", "DataTable.ReadXmlSchema")]
        public void A_DataSet_or_DataTable_read_from_a_URL_or_path_string_blocks(string body, string what)
        {
            var result = Validate(Script(body, types: DataTypes));

            AssertGuarded(result, what + " with a URL or path string", 9, body.TrimEnd(';'));
        }

        [Theory]
        [InlineData("new System.Data.DataSet().ReadXml(new System.IO.MemoryStream());")]
        [InlineData("new System.Data.DataSet().ReadXmlSchema(new System.IO.StringReader(\"<a/>\"));")]
        [InlineData("new System.Data.DataTable().ReadXml(new System.IO.MemoryStream());")]
        public void A_DataSet_or_DataTable_read_from_a_stream_or_a_reader_is_allowed(string body)
        {
            var result = Validate(Script(body, types: DataTypes));

            Assert.True(result.Status == ValidateStatus.Valid, result.Summary);
        }

        [Fact]
        public void An_XmlUrlResolver_blocks()
        {
            AssertGuarded(Validate(Script("var resolver = new System.Xml.XmlUrlResolver();")), "XmlUrlResolver", 9, "var resolver = new System.Xml.XmlUrlResolver()");
        }

        [Theory]
        [InlineData("var x = System.Xml.Linq.XDocument.Load(new System.IO.StringReader(\"<a/>\"));")]
        [InlineData("var x = System.Xml.Linq.XDocument.Parse(\"<a/>\");")]
        [InlineData("var r = System.Xml.XmlReader.Create(new System.IO.MemoryStream());")]
        [InlineData("new System.Xml.XmlDocument().LoadXml(\"<a/>\");")]
        [InlineData("var r = new System.Xml.XmlTextReader(\"<a/>\", System.Xml.XmlNodeType.Element, null);")]
        [InlineData("var s = new System.Xml.Xsl.XsltSettings(true, false);")]
        [InlineData("var s = new System.Xml.Xsl.XsltSettings { EnableDocumentFunction = true, EnableScript = false };")]
        [InlineData("var on = System.Xml.Xsl.XsltSettings.Default.EnableScript;")]
        [InlineData("new System.Xml.Schema.XmlSchemaSet().Add(null, System.Xml.XmlReader.Create(new System.IO.StringReader(\"<a/>\")));")]
        [InlineData("var s = System.Xml.Schema.XmlSchema.Read(new System.IO.StringReader(\"<a/>\"), null);")]
        [InlineData("new System.Xml.Xsl.XslTransform().Load(System.Xml.XmlReader.Create(new System.IO.MemoryStream()));")]
        [InlineData("var s = new System.Xml.Xsl.XsltSettings(); int n; (s.EnableScript, n) = (false, 1);")]
        [InlineData("var s = new System.Xml.Xsl.XsltSettings(); int n, m; ((s.EnableScript, n), m) = ((false, 1), 2);")]
        public void XML_from_a_stream_a_reader_or_a_string_of_XML_and_XSLT_without_scripts_are_allowed(string body)
        {
            var result = Validate(Script(body));

            Assert.True(result.Status == ValidateStatus.Valid, result.Summary);
        }

        // Spec 7.6: XSLT with scripts enabled compiles and runs C# from the stylesheet, out of the guard's sight.
        [Theory]
        [InlineData("var s = new System.Xml.Xsl.XsltSettings(false, true);")]
        [InlineData("var s = new System.Xml.Xsl.XsltSettings(enableScript: true, enableDocumentFunction: false);")]
        [InlineData("var s = new System.Xml.Xsl.XsltSettings(); s.EnableScript = true;")]
        [InlineData("var s = new System.Xml.Xsl.XsltSettings { EnableScript = ctx != null };")]
        [InlineData("var s = System.Xml.Xsl.XsltSettings.TrustedXslt;")]
        [InlineData("var s = new System.Xml.Xsl.XsltSettings(); int n; (s.EnableScript, n) = (true, 1);")]
        [InlineData("var s = new System.Xml.Xsl.XsltSettings(); int n; (s.EnableScript, n) = (ctx != null, 1);")]
        [InlineData("var s = new System.Xml.Xsl.XsltSettings(); int n, m; ((s.EnableScript, n), m) = ((true, 1), 2);")]
        [InlineData("var s = new System.Xml.Xsl.XsltSettings(); int n; var pair = (true, 1); (s.EnableScript, n) = pair;")]
        [InlineData("var s = new System.Xml.Xsl.XsltSettings(); (s.EnableScript) = true;")]
        public void XSLT_with_scripts_enabled_blocks(string body)
        {
            var result = Validate(Script(body));

            Assert.True(result.Status == ValidateStatus.Blocked, result.Summary);
            Assert.Equal("XSLT with scripts enabled is not allowed in bridge runs", result.Blocked.Rule);
        }

        [Fact]
        public void Files_and_the_registry_stay_allowed()
        {
            var result = Validate(Script("System.IO.File.WriteAllText(System.IO.Path.GetTempFileName(), \"x\"); var key = Microsoft.Win32.Registry.CurrentUser;"));

            Assert.True(result.Status == ValidateStatus.Valid, result.Summary);
        }

        [Fact]
        public void A_DllImport_method_blocks_on_its_declaration_line()
        {
            var result = Validate(Script("", "[System.Runtime.InteropServices.DllImport(\"kernel32.dll\")] static extern int GetTickCount();"));

            AssertGuarded(result, "P/Invoke (DllImport)", 6, "[System.Runtime.InteropServices.DllImport(\"kernel32.dll\")] static extern int GetTickCount()");
        }

        [Theory]
        [InlineData("Microsoft.PowerPlatform.Dataverse.Client", "ServiceClient")]
        [InlineData("Microsoft.Xrm.Tooling.Connector", "CrmServiceClient")]
        [InlineData("Microsoft.Xrm.Sdk.Client", "OrganizationServiceProxy")]
        [InlineData("Microsoft.Xrm.Sdk.WebServiceClient", "OrganizationWebProxyClient")]
        public void Building_a_Dataverse_client_of_its_own_blocks(string ns, string client)
        {
            // The real clients need assemblies scripts don't reference; a class of the same full name stands in for them.
            var types = "namespace " + ns + " { public class " + client + " { public " + client + "(string connection) { } } }";

            var result = Validate(Script("var client = new " + ns + "." + client + "(\"AuthType=OAuth\");", types: types));

            AssertGuarded(result, "A Dataverse client of its own (new " + client + ")", 9, "var client = new " + ns + "." + client + "(\"AuthType=OAuth\")");
        }

        [Fact]
        public void A_class_that_derives_from_a_Dataverse_client_blocks()
        {
            var types = "namespace Microsoft.Xrm.Tooling.Connector { public class CrmServiceClient { } }\npublic class Mine : Microsoft.Xrm.Tooling.Connector.CrmServiceClient { }";

            var result = Validate(Script("", types: types));

            AssertGuarded(result, "A Dataverse client of its own (new CrmServiceClient)", 13, "public class Mine : Microsoft.Xrm.Tooling.Connector.CrmServiceClient { }");
        }

        [Fact]
        public void A_class_that_derives_from_a_client_base_blocks()
        {
            var types = "namespace Microsoft.Xrm.Sdk.Client { public class ServiceProxy<T> { } }\npublic class Mine : Microsoft.Xrm.Sdk.Client.ServiceProxy<object> { }";

            var result = Validate(Script("", types: types));

            AssertGuarded(result, "A Dataverse client of its own (new ServiceProxy)", 13, "public class Mine : Microsoft.Xrm.Sdk.Client.ServiceProxy<object> { }");
        }

        // Spec 7.6: a WCF channel, client, binding or host sends requests the service wrapper never sees.
        [Theory]
        [InlineData("var f = new System.ServiceModel.ChannelFactory<Microsoft.Xrm.Sdk.IOrganizationService>(\"endpoint\");")]
        [InlineData("object b = new System.ServiceModel.BasicHttpBinding();")]
        [InlineData("object a = new System.ServiceModel.EndpointAddress(\"https://contoso.example/svc\");")]
        public void A_WCF_channel_or_binding_blocks(string body)
        {
            AssertGuarded(Validate(Script(body)), "System.ServiceModel (WCF channels and clients)", 9, body.TrimEnd(';'));
        }

        [Fact]
        public void A_class_that_derives_from_ClientBase_blocks()
        {
            var types = "public class Mine : System.ServiceModel.ClientBase<Microsoft.Xrm.Sdk.IOrganizationService> { }";

            AssertGuarded(Validate(Script("", types: types)), "System.ServiceModel (WCF channels and clients)", 12, types);
        }

        // The usual way to read a Dataverse error code: the fault and its details stay allowed.
        const string CatchFault =
            "try { ctx.Service.Retrieve(\"account\", Guid.NewGuid(), new ColumnSet(\"name\")); }"
            + " catch (FaultException<OrganizationServiceFault> fault) { ctx.Log(\"caught \", fault.Detail != null, \" \", fault.Code != null, \" \", fault.Reason.ToString().Length > 0); }"
            + " catch (CommunicationException) { ctx.Log(\"no fault\"); }";

        const string FaultUsings = "using System;\nusing System.ServiceModel;\nusing Microsoft.Xrm.Sdk;\nusing Microsoft.Xrm.Sdk.Query;";

        [Fact]
        public void A_script_that_catches_FaultException_of_OrganizationServiceFault_validates_in_a_bridge_validate()
        {
            var result = Validate(Script(CatchFault, usings: FaultUsings));

            Assert.True(result.Status == ValidateStatus.Valid, result.Summary + " " + string.Join(" | ", result.Log));
        }

        RunResult BridgeRun(string source) =>
            ScriptHost.Run(new RunRequest(source, _repo) { Alias = "dev", ConnectionName = "Contoso Dev", Service = TestTarget.Service(), Policy = Dev(), Mode = RunMode.Bridge });

        [Fact]
        public void A_bridge_run_that_catches_FaultException_of_OrganizationServiceFault_reads_the_fault()
        {
            var result = BridgeRun(Script(CatchFault, usings: FaultUsings));

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Contains("caught True True True", result.Log);
        }

        [Fact]
        public void A_bridge_run_that_builds_a_ChannelFactory_is_blocked_by_the_guard_before_any_request()
        {
            var result = BridgeRun(Script("var f = new System.ServiceModel.ChannelFactory<Microsoft.Xrm.Sdk.IOrganizationService>(\"endpoint\");"));

            Assert.Equal(RunStatus.Blocked, result.Status);
            Assert.Equal(BlockLayer.Guard, result.Blocked.Layer);
            Assert.Equal("System.ServiceModel (WCF channels and clients) is not allowed in bridge runs", result.Blocked.Rule);
            Assert.Empty(result.Writes);
        }

        [Fact]
        public void A_LINQ_query_with_lambdas_is_allowed()
        {
            var result = Validate(Script("var names = new[] { \"a\", \"b\" }.AsQueryable().Where(n => n != \"a\").Select(n => n.ToUpper()).ToList();", usings: "using System.Linq;"));

            Assert.Equal(ValidateStatus.Valid, result.Status);
        }

        [Fact]
        public void A_type_alias_is_still_caught()
        {
            var result = Validate(Script("P.Start(\"notepad.exe\");", usings: "using P = System.Diagnostics.Process;"));

            AssertGuarded(result, "System.Diagnostics.Process", 9, "P.Start(\"notepad.exe\")");
        }

        [Fact]
        public void A_namespace_alias_is_still_caught()
        {
            var result = Validate(Script("var web = new Web.WebClient();", usings: "using Web = System.Net;"));

            AssertGuarded(result, "System.Net (HTTP, sockets)", 9, "var web = new Web.WebClient()");
        }

        [Fact]
        public void A_using_static_is_still_caught()
        {
            var result = Validate(Script("Start(\"notepad.exe\");", usings: "using static System.Diagnostics.Process;"));

            AssertGuarded(result, "System.Diagnostics.Process", 9, "Start(\"notepad.exe\")");
        }

        [Fact]
        public void A_global_qualified_name_is_still_caught()
        {
            var result = Validate(Script("global::System.Activator.CreateInstance(typeof(object));"));

            AssertGuarded(result, "Activator", 9, "global::System.Activator.CreateInstance(typeof(object))");
        }

        [Fact]
        public void A_reflection_type_hidden_behind_var_is_still_caught()
        {
            var result = Validate(Script("var methods = typeof(string).GetMethods();"));

            AssertGuarded(result, "Reflection", 9, "var methods = typeof(string).GetMethods()");
        }

        [Theory]
        [InlineData("var t = typeof(System.Diagnostics.Process);")]
        [InlineData("var n = nameof(System.Diagnostics.Process.Start) + nameof(System.Reflection.Assembly);")]
        [InlineData("ctx.Log(ctx.GetType().Name, typeof(S).FullName);")]
        [InlineData("if (ctx.Service.GetType() == typeof(string)) ctx.Log(\"never\");")]
        public void Typeof_and_nameof_are_allowed(string body)
        {
            Assert.Equal(ValidateStatus.Valid, Validate(Script(body)).Status);
        }

        [Fact]
        public void An_unused_using_of_a_guarded_namespace_is_allowed()
        {
            var result = Validate(Script("ctx.Log(\"hello\");", usings: "using System.Net;\nusing System.Reflection;"));

            Assert.Equal(ValidateStatus.Valid, result.Status);
        }

        [Fact]
        public void The_first_guarded_line_in_source_order_is_the_one_reported()
        {
            var result = Validate(Script("System.Diagnostics.Process.Start(\"a.exe\"); var web = new System.Net.WebClient();", "static readonly object Domain = System.AppDomain.CurrentDomain;"));

            AssertGuarded(result, "AppDomain", 6, "static readonly object Domain = System.AppDomain.CurrentDomain");
        }

        [Fact]
        public void A_guarded_validate_logs_the_block_with_the_switch_that_turns_the_guard_off()
        {
            var result = Validate(Script("System.Diagnostics.Process.Start(\"notepad.exe\");"));

            Assert.Equal(new[]
            {
                "BLOCKED by the code guard — connection \"Contoso Dev\" (dev)",
                "Code: line 9, System.Diagnostics.Process.Start(\"notepad.exe\")",
                "Rule: System.Diagnostics.Process is not allowed in bridge runs",
                "Unblock: Policy › Unrestricted code, or run it manually. The code guard is not a sandbox: it only catches shortcuts.",
                "Blocked: System.Diagnostics.Process is not allowed in bridge runs: line 9, System.Diagnostics.Process.Start(\"notepad.exe\")."
            }, result.Log);
        }

        [Fact]
        public void A_guarded_result_s_json_has_layer_Guard_the_rule_and_the_source_line()
        {
            var json = JObject.Parse(Validate(Script("System.Diagnostics.Process.Start(\"notepad.exe\");")).ToJson());

            Assert.Equal("Blocked", (string)json["status"]);
            Assert.Equal(JToken.Parse("{\"layer\":\"Guard\",\"rule\":\"System.Diagnostics.Process is not allowed in bridge runs\",\"category\":null,"
                + "\"request\":\"line 9, System.Diagnostics.Process.Start(\\\"notepad.exe\\\")\"}"), json["blocked"]);
            Assert.Equal("System.Diagnostics.Process is not allowed in bridge runs: line 9, System.Diagnostics.Process.Start(\"notepad.exe\").", (string)json["reason"]);
        }

        [Fact]
        public void A_long_source_line_is_cut_in_the_block()
        {
            var result = Validate(Script("System.Diagnostics.Process.Start(\"" + new string('a', 200) + "\");"));

            Assert.Equal("line 9, System.Diagnostics.Process.Start(\"" + new string('a', 100 - 34) + "...", result.Blocked.Request);
        }

        [Fact]
        public void Unrestricted_code_turns_the_guard_off()
        {
            var result = Validate(Script("System.Diagnostics.Process.Start(\"notepad.exe\");"), policy: Dev(unrestricted: true));

            Assert.Equal(ValidateStatus.Valid, result.Status);
        }

        [Fact]
        public void Unrestricted_code_does_nothing_while_the_tag_is_only_a_guess()
        {
            var result = Validate(Script("System.Diagnostics.Process.Start(\"notepad.exe\");"), policy: Dev(unrestricted: true, confirmed: false));

            Assert.Equal(BlockLayer.Guard, result.Blocked?.Layer);
        }

        [Fact]
        public void A_manual_validate_is_never_guarded()
        {
            var result = Validate(Script("System.Diagnostics.Process.Start(\"notepad.exe\");"), RunMode.Manual);

            Assert.Equal(ValidateStatus.Valid, result.Status);
        }

        [Fact]
        public void A_TargetEnv_mismatch_is_reported_before_the_guard()
        {
            var result = Validate(Script("System.Diagnostics.Process.Start(\"notepad.exe\");").Replace("\"dev\"; // @host", "\"prod\"; // @host"));

            Assert.Equal(BlockLayer.TargetEnv, result.Blocked.Layer);
        }

        [Fact]
        public void A_manual_run_is_never_guarded()
        {
            var service = TestTarget.Service();
            var source = Script("ctx.Log(System.Activator.CreateInstance(typeof(System.Text.StringBuilder)).GetType().Name, \" \", typeof(string).GetMethods().Length > 0);");

            var result = ScriptHost.Run(new RunRequest(source, _repo) { Alias = "dev", Service = service, Policy = Dev() });

            Assert.Equal(RunStatus.Success, result.Status);
            Assert.Contains("StringBuilder True", result.Log);
            Assert.Null(result.Blocked);
        }
    }
}
