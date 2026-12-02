# Serve the agent bridge on a named pipe restricted to the current Windows user

The bridge is a named pipe `\\.\pipe\xrmrun-<alias>` carrying newline-delimited JSON, with `%LOCALAPPDATA%\XrmRun\bridges\<alias>.json` as the discovery file (deleted when the pipe stops). The client is a PowerShell script, `xrmrun.ps1`, which runs in Windows PowerShell 5.1 and PowerShell 7 and needs no executable. The alternative, loopback HTTP with a per-session token file, was kept as a fallback and was not needed.

Why a pipe: there is no network port at all, and Windows enforces who may connect. Loopback HTTP would expose a port to every local process and would need its own token handling.

## Rules

- The pipe's DACL grants FullControl to the current user only, plus an explicit Deny for network logons. .NET Framework cannot set the pipe's reject-remote-clients flag, so the Deny stands in for it. The DACL is read back in the self-test; a connection from a second Windows user was not tried.
- The server runs on its own threads, never on XrmToolBox's `WorkAsync`, which would tie it to the lifetime and cancellation of a single tool operation.
- Log lines are written and flushed as they happen: the client sees the first line about five seconds before the run ends.
- Exit codes follow the run statuses; 10 means no bridge or the connection was lost. With the bridge off, the client lists the bridges it found. Killing XrmToolBox mid-stream makes the client exit 10 within a fraction of a second, with no hang. Stale discovery files are flagged.
- Two XrmToolBox instances cannot serve the same alias: the second reports the conflict and does not start its pipe.
