# powershell -NoProfile -File scripts\dev\read-pipe-acl.ps1 [-Pipe xrmrun-dev]     (Windows PowerShell 5.1: the pipe ACL API is an instance method there)
# Used by run-bridge-check.ps1: connects to a bridge's pipe asking for READ_CONTROL and prints its access rules with resolved
# names, as JSON on one line. The connection sends nothing; the bridge drops it.
param([string]$Pipe = 'xrmrun-dev')
$ErrorActionPreference = 'Stop'
$rights = [System.IO.Pipes.PipeAccessRights]::ReadData -bor [System.IO.Pipes.PipeAccessRights]::WriteData -bor [System.IO.Pipes.PipeAccessRights]::ReadPermissions
$c = New-Object System.IO.Pipes.NamedPipeClientStream('.', $Pipe, $rights, [System.IO.Pipes.PipeOptions]::None, [System.Security.Principal.TokenImpersonationLevel]::Impersonation, [System.IO.HandleInheritability]::None)
try {
    $c.Connect(5000)
    $acl = $c.GetAccessControl()
    $me = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    $rules = foreach ($r in $acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier])) {
        $name = try { $r.IdentityReference.Translate([System.Security.Principal.NTAccount]).Value } catch { $r.IdentityReference.Value }
        [ordered]@{ identity = $name; sid = $r.IdentityReference.Value; type = [string]$r.AccessControlType; rights = [string]$r.PipeAccessRights; inherited = $r.IsInherited }
    }
    [ordered]@{ currentUser = $me.Name; currentSid = $me.User.Value; owner = $acl.GetOwner([System.Security.Principal.NTAccount]).Value; sddl = $acl.GetSecurityDescriptorSddlForm('Access'); rules = @($rules) } | ConvertTo-Json -Compress -Depth 5
}
finally { $c.Dispose() }
