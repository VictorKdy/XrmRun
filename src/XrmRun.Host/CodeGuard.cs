using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>
    /// The code guard (spec 7.6): refuses a bridge script whose semantic model references reflection (typeof and nameof aside),
    /// Activator, Assembly.Load*, System.Net, System.ServiceModel (its exceptions and fault details aside), System.Diagnostics.Process, P/Invoke, AppDomain, Marshal, a Dataverse client
    /// of its own, XML read from a URL or path string, or XSLT with scripts enabled. Files and the registry are not guarded. Names are resolved by Roslyn, so aliases, <c>using static</c> and <c>global::</c> lead to the same symbol.
    /// It stops scripts that would get around the service wrapper by mistake or by shortcut; it is not a sandbox (spec 12).
    /// </summary>
    static class CodeGuard
    {
        /// <summary>The Dataverse clients a script may not build: they would send requests the service wrapper never sees.</summary>
        static readonly string[] DataverseClients =
        {
            "Microsoft.PowerPlatform.Dataverse.Client.ServiceClient",
            "Microsoft.Xrm.Tooling.Connector.CrmServiceClient",
            "Microsoft.Xrm.Sdk.Client.OrganizationServiceProxy",
            "Microsoft.Xrm.Sdk.WebServiceClient.OrganizationWebProxyClient",
            // Their bases and discovery siblings: a class derived from one builds a client just as well.
            "Microsoft.Xrm.Sdk.Client.ServiceProxy",
            "Microsoft.Xrm.Sdk.Client.DiscoveryServiceProxy",
            "Microsoft.Xrm.Sdk.WebServiceClient.WebProxyClient",
            "Microsoft.Xrm.Sdk.WebServiceClient.DiscoveryWebProxyClient"
        };

        /// <summary>Types outside System.Reflection that reach members or create objects by name or by Type.</summary>
        static readonly string[] ReflectionLike =
        {
            "System.ComponentModel.TypeDescriptor",
            "System.ComponentModel.PropertyDescriptor",
            "System.ComponentModel.EventDescriptor",
            "System.Runtime.Serialization.FormatterServices"
        };

        const int CodeShownMax = 100;

        /// <summary>The first reference the guard refuses, in source order, as a block with its rule and source line; null when there is none.</summary>
        /// <param name="connectionName">The connection's name, for the block's first log line; null when there is none.</param>
        public static BlockReason Check(Compilation compilation, string connectionName, string alias)
        {
            foreach (var tree in compilation.SyntaxTrees)
            {
                var model = compilation.GetSemanticModel(tree);
                foreach (var node in tree.GetRoot().DescendantNodes(n => !IsSkipped(n, model)))
                {
                    if (IsSkipped(node, model)) continue;
                    var rule = RuleForNode(node, model);
                    if (rule != null) return Block(rule, node, connectionName, alias);
                }
            }
            return null;
        }

        // A using directive names a namespace or a type without using it; typeof only gives a Type, and nameof only a name.
        static bool IsSkipped(SyntaxNode node, SemanticModel model) =>
            node is UsingDirectiveSyntax || node is TypeOfExpressionSyntax
            || (node is InvocationExpressionSyntax call && call.Expression is IdentifierNameSyntax name && name.Identifier.Text == "nameof" && model.GetConstantValue(call).HasValue);

        static string RuleForNode(SyntaxNode node, SemanticModel model)
        {
            switch (node)
            {
                // A class that derives from a Dataverse client builds one through its base constructor.
                case BaseTypeSyntax baseType:
                    return model.GetTypeInfo(baseType.Type).Type is INamedTypeSymbol type && IsDataverseClient(type) ? ClientRule(type) : null;
                // P/Invoke without the attribute: an extern method.
                case MethodDeclarationSyntax method when method.Modifiers.Any(SyntaxKind.ExternKeyword):
                    return PInvoke;
                case LocalFunctionStatementSyntax local when local.Modifiers.Any(SyntaxKind.ExternKeyword):
                    return PInvoke;
                case SimpleNameSyntax _:
                case ObjectCreationExpressionSyntax _:
                case ImplicitObjectCreationExpressionSyntax _:
                case ConstructorInitializerSyntax _:
                case AttributeSyntax _:
                case ElementAccessExpressionSyntax _:
                    var info = model.GetSymbolInfo(node);
                    var symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
                    var xml = XmlRule(node, symbol, model);
                    if (xml != null) return xml;
                    // In Assembly.Load or Process.Start the member names the rule; its type is checked with it.
                    if (symbol is ITypeSymbol && IsLeftOfMemberAccess(node)) return null;
                    return RuleForSymbol(symbol);
                default:
                    return null;
            }
        }

        /// <summary>
        /// The XML members that read from a string naming a URL or a file, with the position of that string parameter (the first,
        /// but for XmlSchemaSet.Add's schemaUri): the request leaves without the service wrapper. Their Stream and TextReader
        /// overloads stay allowed. Constructors are named <c>.ctor</c>.
        /// </summary>
        static readonly Dictionary<string, (string What, int UriParameter)> XmlFromString = new Dictionary<string, (string, int)>
        {
            { "System.Xml.Linq.XDocument.Load", ("XDocument.Load", 0) },
            { "System.Xml.Linq.XElement.Load", ("XElement.Load", 0) },
            { "System.Xml.XmlDocument.Load", ("XmlDocument.Load", 0) },
            { "System.Xml.XmlReader.Create", ("XmlReader.Create", 0) },
            { "System.Xml.XmlTextReader..ctor", ("XmlTextReader", 0) },
            { "System.Xml.XPath.XPathDocument..ctor", ("XPathDocument", 0) },
            { "System.Xml.Xsl.XslCompiledTransform.Load", ("XslCompiledTransform.Load", 0) },
            { "System.Xml.Xsl.XslCompiledTransform.Transform", ("XslCompiledTransform.Transform", 0) },
            { "System.Xml.Xsl.XslTransform.Load", ("XslTransform.Load", 0) },
            { "System.Xml.Xsl.XslTransform.Transform", ("XslTransform.Transform", 0) },
            { "System.Xml.Schema.XmlSchemaSet.Add", ("XmlSchemaSet.Add", 1) },
            // Scripts don't reference System.Data today; the rule holds if they ever do.
            { "System.Data.DataSet.ReadXml", ("DataSet.ReadXml", 0) },
            { "System.Data.DataSet.ReadXmlSchema", ("DataSet.ReadXmlSchema", 0) },
            { "System.Data.DataSet.InferXmlSchema", ("DataSet.InferXmlSchema", 0) },
            { "System.Data.DataTable.ReadXml", ("DataTable.ReadXml", 0) },
            { "System.Data.DataTable.ReadXmlSchema", ("DataTable.ReadXmlSchema", 0) }
        };

        const string XsltSettingsType = "System.Xml.Xsl.XsltSettings";
        const string XsltScripts = "XSLT with scripts enabled";

        // Spec 7.6: XML read from a string (a URL as much as a path), and XSLT with scripts enabled (the stylesheet's own C# would run).
        // EnableScript and the constructor's enableScript pass only when set to the constant false.
        static string XmlRule(SyntaxNode node, ISymbol symbol, SemanticModel model)
        {
            if (symbol is IMethodSymbol method)
            {
                var member = FullName(method.ContainingType) + "." + (method.MethodKind == MethodKind.Constructor ? ".ctor" : method.Name);
                // XmlTextReader(string xmlFragment, ...) reads XML text, not a URL.
                var uri = XmlFromString.TryGetValue(member, out var door) && method.Parameters.Length > door.UriParameter ? method.Parameters[door.UriParameter] : null;
                if (uri != null && uri.Type.SpecialType == SpecialType.System_String && uri.Name != "xmlFragment") return door.What + " with a URL or path string";
                if (method.MethodKind == MethodKind.Constructor && FullName(method.ContainingType) == XsltSettingsType && EnablesScripts(node, method, model)) return XsltScripts;
            }
            if (symbol is IPropertySymbol property && FullName(property.ContainingType) == XsltSettingsType)
            {
                if (property.Name == "TrustedXslt") return XsltScripts;
                if (property.Name == "EnableScript" && AssignedValue(node) is ExpressionSyntax value && !IsFalse(value, model)) return XsltScripts;
            }
            return null;
        }

        // The XsltSettings constructor's enableScript argument, by position or by name, unless it is the constant false.
        static bool EnablesScripts(SyntaxNode node, IMethodSymbol constructor, SemanticModel model)
        {
            var parameter = constructor.Parameters.FirstOrDefault(p => p.Name == "enableScript");
            var arguments = (node as BaseObjectCreationExpressionSyntax)?.ArgumentList?.Arguments;
            if (parameter == null || arguments == null) return false;
            for (var i = 0; i < arguments.Value.Count; i++)
            {
                var name = arguments.Value[i].NameColon?.Name.Identifier.Text;
                if (name == parameter.Name || (name == null && i == parameter.Ordinal)) return !IsFalse(arguments.Value[i].Expression, model);
            }
            return false;
        }

        // What `x.EnableScript = value`, `{ EnableScript = value }`, `(x.EnableScript) = value` or `(x.EnableScript, n) = (value, 1)`
        // assigns; the whole right side when a tuple is deconstructed from something other than a tuple literal; null when the
        // name is not assigned to.
        static ExpressionSyntax AssignedValue(SyntaxNode node)
        {
            var target = node.Parent is MemberAccessExpressionSyntax access && access.Name == node ? access : node;
            while (target.Parent is ParenthesizedExpressionSyntax parenthesized) target = parenthesized;
            if (target.Parent is AssignmentExpressionSyntax assignment && assignment.Left == target) return assignment.Right;
            if (!(target.Parent is ArgumentSyntax element && element.Parent is TupleExpressionSyntax tuple)) return null;
            var value = AssignedValue(tuple);
            while (value is ParenthesizedExpressionSyntax inner) value = inner.Expression;
            return value is TupleExpressionSyntax values && values.Arguments.Count == tuple.Arguments.Count
                ? values.Arguments[tuple.Arguments.IndexOf(element)].Expression
                : value;
        }

        static bool IsFalse(ExpressionSyntax expression, SemanticModel model)
        {
            var constant = model.GetConstantValue(expression);
            return constant.HasValue && constant.Value is bool on && !on;
        }

        // True for Process in Process.Start and in System.Diagnostics.Process.Start: a name, maybe qualified, before a dot.
        static bool IsLeftOfMemberAccess(SyntaxNode node)
        {
            var current = node;
            while (current.Parent is QualifiedNameSyntax qualified && qualified.Right == current) current = qualified;
            while (current.Parent is MemberAccessExpressionSyntax access && access.Name == current) current = access;
            return current.Parent is MemberAccessExpressionSyntax outer && outer.Expression == current;
        }

        static string RuleForSymbol(ISymbol symbol)
        {
            if (symbol == null || symbol is INamespaceSymbol) return null;
            // A type's or a member's name (ex.GetType().Name) reads a string and nothing more.
            if (symbol is IPropertySymbol named && named.Name == "Name" && FullName(named.ContainingType) == "System.Reflection.MemberInfo") return null;
            var method = symbol as IMethodSymbol;
            if (method?.MethodKind == MethodKind.Constructor && IsDataverseClient(method.ContainingType)) return ClientRule(method.ContainingType);
            if (method != null && FullName(method.ContainingType) == "System.Reflection.Assembly" && (method.Name.StartsWith("Load", StringComparison.Ordinal)
                || method.Name.StartsWith("UnsafeLoad", StringComparison.Ordinal) || method.Name.StartsWith("ReflectionOnlyLoad", StringComparison.Ordinal)))
                return "Assembly.Load";
            // Late-bound calls by name that return no System.Reflection type; Type.GetType(name) loads a type, and its assembly, by name.
            if (method != null && ((FullName(method.ContainingType) == "System.Type" && (method.Name == "InvokeMember" || method.Name.StartsWith("GetTypeFrom", StringComparison.Ordinal)
                    || (method.Name == "GetType" && method.IsStatic)))
                || (IsDelegate(method.ContainingType) && (method.Name == "CreateDelegate" || method.Name == "DynamicInvoke"))))
                return Reflection;
            foreach (var type in TypesOf(symbol))
            {
                var rule = RuleForType(type);
                if (rule != null) return rule;
            }
            return null;
        }

        static string RuleForType(ITypeSymbol type)
        {
            var name = FullName(type);
            if (name == null) return null;
            if (name == "System.Activator") return "Activator";
            if (name == "System.AppDomain") return "AppDomain";
            if (name == "System.Runtime.InteropServices.Marshal") return "Marshal";
            if (name == "System.Runtime.InteropServices.DllImportAttribute") return PInvoke;
            if (name.StartsWith("System.Diagnostics.Process", StringComparison.Ordinal)) return "System.Diagnostics.Process";
            if (InNamespace(name, "System.Net")) return "System.Net (HTTP, sockets)";
            // Channels, clients, bindings and hosts send or take requests the service wrapper never sees; a fault and its details
            // only read the error Dataverse sent back (catch FaultException<OrganizationServiceFault>).
            if (InNamespace(name, "System.ServiceModel") && !IsException(type) && !WcfFaultDetails.Contains(name)) return ServiceModel;
            // It fetches any URL an XML reader, document or stylesheet names.
            if (name == "System.Xml.XmlUrlResolver") return "XmlUrlResolver";
            if (InNamespace(name, "System.Reflection") || ReflectionLike.Contains(name)) return Reflection;
            // Expression.Call(typeof(X), "Method") then Compile() calls any member by its name.
            if (InNamespace(name, "System.Linq.Expressions")) return "Expression trees (System.Linq.Expressions)";
            return null;
        }

        const string Reflection = "Reflection";
        const string PInvoke = "P/Invoke (DllImport)";
        const string ServiceModel = "System.ServiceModel (WCF channels and clients)";

        /// <summary>The System.ServiceModel types a caught fault hands over, besides the exceptions themselves.</summary>
        static readonly string[] WcfFaultDetails =
        {
            "System.ServiceModel.FaultCode",
            "System.ServiceModel.FaultReason",
            "System.ServiceModel.FaultReasonText",
            "System.ServiceModel.ExceptionDetail"
        };

        static bool IsException(ITypeSymbol type)
        {
            for (var t = type; t != null; t = t.BaseType)
                if (FullName(t) == "System.Exception") return true;
            return false;
        }

        static string ClientRule(INamedTypeSymbol client) => "A Dataverse client of its own (new " + client.Name + ")";

        static bool InNamespace(string fullName, string ns) => fullName.StartsWith(ns + ".", StringComparison.Ordinal);

        static bool IsDelegate(INamedTypeSymbol type) =>
            type != null && (type.SpecialType == SpecialType.System_Delegate || type.SpecialType == SpecialType.System_MulticastDelegate || type.TypeKind == TypeKind.Delegate);

        // A type and every class it derives from is a Dataverse client if one of them is.
        static bool IsDataverseClient(INamedTypeSymbol type)
        {
            for (var t = type; t != null; t = t.BaseType)
                if (DataverseClients.Contains(FullName(t))) return true;
            return false;
        }

        // The types a reference brings into play: a type itself, or a member's type and the type that holds it, with their
        // element types and type arguments (List<MethodInfo>, MethodInfo[]).
        static IEnumerable<ITypeSymbol> TypesOf(ISymbol symbol)
        {
            var direct = new List<ITypeSymbol>();
            switch (symbol)
            {
                case ITypeSymbol type: direct.Add(type); break;
                case IMethodSymbol method: direct.Add(method.ContainingType); direct.Add(method.ReturnType); break;
                case IPropertySymbol property: direct.Add(property.ContainingType); direct.Add(property.Type); break;
                case IFieldSymbol field: direct.Add(field.ContainingType); direct.Add(field.Type); break;
                case IEventSymbol @event: direct.Add(@event.ContainingType); direct.Add(@event.Type); break;
                case ILocalSymbol local: direct.Add(local.Type); break;
                case IParameterSymbol parameter: direct.Add(parameter.Type); break;
            }
            return direct.SelectMany(Unwrapped);
        }

        static IEnumerable<ITypeSymbol> Unwrapped(ITypeSymbol type)
        {
            switch (type)
            {
                case null: yield break;
                case IArrayTypeSymbol array:
                    foreach (var inner in Unwrapped(array.ElementType)) yield return inner;
                    yield break;
                case IPointerTypeSymbol pointer:
                    foreach (var inner in Unwrapped(pointer.PointedAtType)) yield return inner;
                    yield break;
                case INamedTypeSymbol named:
                    yield return named;
                    foreach (var argument in named.TypeArguments)
                        foreach (var inner in Unwrapped(argument)) yield return inner;
                    if (named.ContainingType != null) yield return named.ContainingType;
                    yield break;
                default:
                    yield return type;
                    yield break;
            }
        }

        // Namespace.Outer+Inner as metadata writes it, without generic arity; null for a type with no name (an anonymous type).
        static string FullName(ITypeSymbol type)
        {
            if (!(type is INamedTypeSymbol named) || string.IsNullOrEmpty(named.Name)) return null;
            var name = named.Name;
            for (var outer = named.ContainingType; outer != null; outer = outer.ContainingType) name = outer.Name + "." + name;
            var ns = named.ContainingNamespace;
            return ns == null || ns.IsGlobalNamespace ? name : ns.ToDisplayString() + "." + name;
        }

        // Spec 7.6: the rule and the source line, in the shape of the Layer A message (spec 7.3), with the switch to turn it off. A
        // line of an included file names it first (helpers/Finders.cs line 4, ...).
        static BlockReason Block(string what, SyntaxNode node, string connectionName, string alias)
        {
            var line = node.GetLocation().GetLineSpan().StartLinePosition.Line;
            var file = node.SyntaxTree.FilePath;
            var code = (string.IsNullOrEmpty(file) ? "" : file + " ") + "line " + (line + 1) + ", " + Shown(node.SyntaxTree.GetText().Lines[line].ToString());
            var rule = what + " is not allowed in bridge runs";
            alias = alias?.Trim() ?? string.Empty;
            return new BlockReason(BlockLayer.Guard, rule, null, code, new[]
            {
                "BLOCKED by the code guard — connection \"" + (connectionName ?? alias) + "\"" + (alias.Length == 0 ? "" : " (" + alias + ")"),
                "Code: " + code,
                "Rule: " + rule,
                "Unblock: Policy › " + PolicyLabels.UnrestrictedCode + ", or run it manually. The code guard is not a sandbox: it only catches shortcuts."
            });
        }

        // The line as written, without its indent or final semicolon, cut to a length a log line can show.
        static string Shown(string line)
        {
            var text = line.Trim();
            if (text.EndsWith(";", StringComparison.Ordinal)) text = text.Substring(0, text.Length - 1).TrimEnd();
            return text.Length <= CodeShownMax ? text : text.Substring(0, CodeShownMax) + "...";
        }
    }
}
