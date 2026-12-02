# pwsh -File scripts\dev\generate-sdk-messages.ps1 -SdkFolder C:\path\to\XrmToolBox
# Lists every OrganizationRequest type in the Dataverse SDK that XrmToolBox ships (Microsoft.Xrm.Sdk.dll and
# Microsoft.Crm.Sdk.Proxy.dll) into tests\XrmRun.Core.Tests\Data\sdk-messages.tsv: message name, request type, assembly.
# The classifier tests check that every listed message has an explicit category (CODING_STANDARDS, spec 7.2).
# The DLLs are read as metadata only (System.Reflection.Metadata): nothing is loaded, executed or written in the SDK folder.
# The message name is the string the request's constructor passes to RequestName (read from the IL), not the type name.
param(
    [Parameter(Mandatory)][string]$SdkFolder
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent | Split-Path -Parent
$out = Join-Path $repo 'tests\XrmRun.Core.Tests\Data\sdk-messages.tsv'

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

public static class SdkMessageLister
{
    const string RequestBase = "Microsoft.Xrm.Sdk.OrganizationRequest";

    // Returns "message<TAB>requestType<TAB>assembly" rows. knownRequestTypes grows with each assembly read, so a type
    // deriving from a request type of an earlier assembly is found too.
    public static List<string> List(string path, HashSet<string> knownRequestTypes)
    {
        var rows = new List<string>();
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var pe = new PEReader(stream))
        {
            var md = pe.GetMetadataReader();
            var assembly = md.GetString(md.GetAssemblyDefinition().Name);
            var bases = new Dictionary<string, string>();
            var defs = new Dictionary<string, TypeDefinition>();
            foreach (var handle in md.TypeDefinitions)
            {
                var type = md.GetTypeDefinition(handle);
                var name = FullName(md, type);
                defs[name] = type;
                bases[name] = BaseName(md, type.BaseType);
            }
            Func<string, bool> isRequest = null;
            isRequest = n =>
            {
                if (n == null) return false;
                if (n == RequestBase || knownRequestTypes.Contains(n)) return true;
                string b;
                return bases.TryGetValue(n, out b) && isRequest(b);
            };
            foreach (var pair in defs.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var type = pair.Value;
                if (!isRequest(bases[pair.Key])) continue;
                knownRequestTypes.Add(pair.Key);
                var visibility = type.Attributes & TypeAttributes.VisibilityMask;
                if (visibility != TypeAttributes.Public || (type.Attributes & TypeAttributes.Abstract) != 0) continue;
                var message = RequestName(md, pe, type);
                if (message == null) throw new InvalidOperationException("No RequestName found in the constructor of " + pair.Key);
                rows.Add(message + "\t" + pair.Key + "\t" + assembly);
            }
        }
        return rows;
    }

    static string FullName(MetadataReader md, TypeDefinition type)
    {
        var name = md.GetString(type.Name);
        var ns = md.GetString(type.Namespace);
        if (type.GetDeclaringType().IsNil) return ns.Length == 0 ? name : ns + "." + name;
        return FullName(md, md.GetTypeDefinition(type.GetDeclaringType())) + "+" + name;
    }

    static string BaseName(MetadataReader md, EntityHandle handle)
    {
        if (handle.IsNil) return null;
        if (handle.Kind == HandleKind.TypeDefinition) return FullName(md, md.GetTypeDefinition((TypeDefinitionHandle)handle));
        if (handle.Kind == HandleKind.TypeReference)
        {
            var r = md.GetTypeReference((TypeReferenceHandle)handle);
            var ns = md.GetString(r.Namespace);
            var name = md.GetString(r.Name);
            return ns.Length == 0 ? name : ns + "." + name;
        }
        return null; // a generic base (TypeSpecification): never an OrganizationRequest in the SDK
    }

    // The string literal loaded just before a call to set_RequestName in a public parameterless constructor.
    static string RequestName(MetadataReader md, PEReader pe, TypeDefinition type)
    {
        foreach (var mh in type.GetMethods())
        {
            var method = md.GetMethodDefinition(mh);
            if (md.GetString(method.Name) != ".ctor" || method.RelativeVirtualAddress == 0) continue;
            var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes();
            string lastString = null;
            for (var i = 0; i < il.Length; )
            {
                var op = il[i];
                if (op == 0x72) { lastString = md.GetUserString(MetadataTokens.UserStringHandle(BitConverter.ToInt32(il, i + 1) & 0xFFFFFF)); i += 5; continue; }
                if (op == 0x28 || op == 0x6F)
                {
                    var token = BitConverter.ToInt32(il, i + 1);
                    if (lastString != null && MemberName(md, token) == "set_RequestName") return lastString;
                    i += 5; continue;
                }
                i += OperandSize(il, i);
            }
        }
        return null;
    }

    static string MemberName(MetadataReader md, int token)
    {
        var handle = MetadataTokens.EntityHandle(token);
        if (handle.Kind == HandleKind.MethodDefinition) return md.GetString(md.GetMethodDefinition((MethodDefinitionHandle)handle).Name);
        if (handle.Kind == HandleKind.MemberReference) return md.GetString(md.GetMemberReference((MemberReferenceHandle)handle).Name);
        return null;
    }

    // Size of one IL instruction (opcode + operand), enough for the constructors of the SDK request types.
    static int OperandSize(byte[] il, int i)
    {
        var op = il[i];
        if (op == 0xFE) // two-byte opcodes
        {
            var op2 = il[i + 1];
            if (op2 == 0x09 || op2 == 0x0A || op2 == 0x0B || op2 == 0x0C || op2 == 0x0D || op2 == 0x0E) return 4; // ldarg/starg/ldloc/stloc (int16)
            if (op2 == 0x06 || op2 == 0x07 || op2 == 0x15 || op2 == 0x16 || op2 == 0x1C) return 6; // ldftn, ldvirtftn, initobj, constrained, sizeof
            if (op2 == 0x12) return 3; // unaligned
            return 2;
        }
        if (op == 0x45) return 5 + 4 * BitConverter.ToInt32(il, i + 1); // switch
        if ((op >= 0x0E && op <= 0x13) || op == 0x1F || (op >= 0x2B && op <= 0x37) || op == 0xDE) return 2; // short forms, ldc.i4.s, br.s family, leave.s
        if (op == 0x20 || op == 0x22 || (op >= 0x38 && op <= 0x44) || op == 0xDD) return 5; // ldc.i4, ldc.r4, br family, leave
        if (op == 0x21 || op == 0x23) return 9; // ldc.i8, ldc.r8
        if (op == 0x27 || op == 0x29 || op == 0x70 || op == 0x71 || op == 0x73 || op == 0x74 || op == 0x75 || op == 0x79
            || (op >= 0x7B && op <= 0x81) || op == 0x8C || op == 0x8D || op == 0x8F || (op >= 0xA3 && op <= 0xA5)
            || op == 0xC2 || op == 0xC6 || op == 0xD0) return 5; // jmp, calli, token operands
        return 1;
    }
}
'@

$known = [System.Collections.Generic.HashSet[string]]::new()
$rows = [System.Collections.Generic.List[string]]::new()
foreach ($dll in 'Microsoft.Xrm.Sdk.dll', 'Microsoft.Crm.Sdk.Proxy.dll') {
    $path = Join-Path $SdkFolder $dll
    if (-not (Test-Path $path)) { throw "Not found: $path" }
    $version = (Get-Item $path).VersionInfo.FileVersion
    $found = [SdkMessageLister]::List($path, $known)
    Write-Host ("{0} {1}: {2} request types" -f $dll, $version, $found.Count)
    $rows.AddRange($found)
}
$duplicates = $rows | ForEach-Object { ($_ -split "`t")[0] } | Group-Object | Where-Object Count -gt 1
# A few messages have two request types (GetAutoNumberSeed and GetAutoNumberSeed1...); the classifier goes by message name, so both rows stay.
if ($duplicates) { Write-Host "Messages with more than one request type: $($duplicates.Name -join ', ')" }
# Messages Dataverse has that these DLLs have no request type for, classified on purpose (spec 7.2). Their assembly column says so.
$notInSdk = 'not in SDK DLLs'
$extra = @(
    "Predict`t-`t$notInSdk" # AI Builder / Copilot Studio prompt, bound to msdyn_aimodel
)
$lines = @("# Generated by scripts/dev/generate-sdk-messages.ps1 from the Dataverse SDK shipped with XrmToolBox (Microsoft.Xrm.Sdk and Microsoft.Crm.Sdk.Proxy $version), then the messages marked '$notInSdk'. Do not edit by hand.", "message`trequestType`tassembly") + [string[]]($rows | Sort-Object -Culture '') + $extra
New-Item -ItemType Directory (Split-Path $out) -Force | Out-Null
[System.IO.File]::WriteAllText($out, ($lines -join "`n") + "`n", [System.Text.UTF8Encoding]::new($false))
Write-Host "$($rows.Count) request types written to $out"
