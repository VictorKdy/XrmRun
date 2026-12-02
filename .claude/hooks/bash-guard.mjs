// PreToolUse hook on Bash and PowerShell. Claude Code sends {"tool_name": "Bash", "tool_input": {"command": "..."}} on stdin.
// Exit code 2 blocks the call and sends stderr to the agent; exit 0 lets it run.
import { execFileSync } from "node:child_process";
import { pathToFileURL } from "node:url";

const createInstead = "Create a file with the Write tool (shell escaping strips backslashes and apostrophes on this PC); patch an existing one with Read then Edit.";
const patchInstead = "Patch a file with Read then Edit; to rename a symbol across files run pnpm rename <file> <line> <old> <new>.";
const scriptInstead = "Write the script to .scratch/scripts/ (a reusable one to scripts/) with the Write tool, run it with node, then Read each changed file before editing it.";
const commitInstead = "On v1 and main the pre-commit hook runs pnpm check: commit through it, with git commit -F <file>.";
const readInstead = "Read source files with the Read tool (several in one message), then Edit with the same path casing as the Read; grep -n finds lines.";
const outsideInstead = "Redirect only into the worktree (logs under .scratch/), not outside it.";
const sourceFile = /(^|\s)(\.\/)?(app|tests)[\\/]\S*\.tsx?(\s|$)/;
const sourceReader = /^\s*\(?\s*(cat|head|sed\s+(-\S+\s+)*-n)\b/;

/** Replaces the content of quoted strings, so a flag or an arrow inside a message does not match. */
function withoutQuotes(text) {
  return text.replace(/"(?:[^"\\]|\\.)*"|'[^']*'/g, '""');
}

/** A redirect to a real file; `2>&1`, `> /dev/null` and a target under /tmp or $TEMP are not. */
function redirectsToFile(text) {
  const cleaned = withoutQuotes(text).replace(/\d?>&\d|&>\s*\/dev\/null|\d?>>?\s*(\/dev\/null|\/tmp\/\S*|\$\{?(TEMP|TMP)\}?\S*)/g, "");
  return /(^|[^<>=\-|])\d?>>?\s*[^\s>&|]/.test(cleaned);
}

/** The commands of a line or script, split on ;, &&, || and |, with quoted text blanked first so a quote that opens on an earlier line cannot hide or invent a redirect. */
function segmentsOf(command) {
  return withoutQuotes(command).split(/;|&&|\|\||\||\n/);
}

const linkInstead = "Run pnpm install --frozen-lockfile in the worktree (scripts/dev/new-worktree.ps1 does it): a junction or symlink to node_modules makes vite refuse the files (403).";
const linkCommand = /\bmklink\b|\bln\s+(-\S+\s+)*-\S*s|-ItemType\s+["']?(Junction|SymbolicLink)\b|\bcmd\b[^\n]*\/c\s+mklink/i;

/** A junction or symlink whose command names node_modules. */
const linksNodeModules = (command) => /node_modules/i.test(command) && linkCommand.test(command);

const inlineWrite =/writeFile|appendFile|createWriteStream|\.write\(|\bopen\([^)]*,\s*["'][wax]|write_text|write_bytes/;

/** The command without the bodies of its heredocs, whose text may hold any `>`. */
function withoutHeredocBodies(command) {
  const kept = [];
  let delimiter;
  for (const line of command.split("\n")) {
    if (delimiter !== undefined) {
      if (line.trim() === delimiter) delimiter = undefined;
      continue;
    }
    kept.push(line);
    delimiter = /<<-?\s*['"]?(\w+)/.exec(line)?.[1];
  }
  return kept.join("\n");
}

/** A target as a lower-case path with `/` (`/c/work` and `C:\work` are both `c:/work`), or undefined for a form that stays inside by itself. */
function absolutePath(target, projectDir) {
  const text = target.replaceAll("\\", "/").replace(/^\/([a-zA-Z])\//, "$1:/");
  const isAbsolute = /^([a-zA-Z]:)?\//.test(text);
  const parts = (isAbsolute ? text : `${projectDir.replaceAll("\\", "/")}/${text}`).split("/");
  const resolved = [];
  for (const part of parts) {
    if (part === "..") resolved.pop();
    else if (part !== "." && part !== "") resolved.push(part);
  }
  return resolved.join("/").toLowerCase();
}

/** The target of a redirection that lands outside the worktree, or undefined. /dev/*, /tmp and $TEMP stay allowed (a scratch file for one command). */
function redirectOutside(command, projectDir) {
  const cleaned = withoutQuotes(withoutHeredocBodies(command)).replace(/\d?>&\d|&>\s*\/dev\/null/g, "");
  const inside = absolutePath(".", projectDir);
  for (const [, target] of cleaned.matchAll(/(?:^|[^<>=\-|])\d?>>?\s*([^\s>&|;()]+)/g)) {
    if (/^(\/dev\/|\/tmp\/|\$\{?(TEMP|TMP)\}?)/.test(target) || target.startsWith("$")) continue;
    if (target.startsWith("~")) return target;
    const resolved = absolutePath(target, projectDir);
    if (resolved !== inside && !resolved.startsWith(`${inside}/`)) return target;
  }
  return undefined;
}

/** Returns the one-line reason to refuse a command, or undefined when it may run. `projectDir` is the worktree the redirections must stay in. */
export function refusal(command, projectDir = process.env.CLAUDE_PROJECT_DIR ?? process.cwd()) {
  const lines = command.split("\n");
  const heredocLine = lines.find((line) => /<<-?\s*['"]?\w+/.test(line));
  const flat = withoutQuotes(command);

  // Only a write: a read such as `git config core.hooksPath` or `--get` passes.
  if (/\bgit\b[^\n;&|]*(-c\s+core\.hooksPath=|--unset\s+core\.hooksPath|core\.hooksPath[ \t]+[^\s;&|])/i.test(command)) return commitInstead;
  if (/\bgit\b[^\n;&|]*\bcommit\b[^\n;&|]*\s(--no-verify\b|-[a-zA-Z]*n[a-zA-Z]*(\s|$))/.test(flat)) return commitInstead;

  if (linksNodeModules(command)) return linkInstead;
  if (heredocLine && redirectsToFile(heredocLine)) return createInstead;
  if (/(^|[;&|(]\s*|\s)cat\s+>/.test(flat)) return createInstead;
  if (/(^|[;&|(]\s*)tee(\s|$)/.test(flat) || /\|\s*tee\b/.test(flat)) return createInstead;
  if (segmentsOf(command).some((segment) => /(^|\(\s*)\s*(echo|printf)\b/.test(segment) && redirectsToFile(segment))) return createInstead;
  if (/\bsed\b[^\n;&|]*\s(-[a-zA-Z]*i[a-zA-Z]*|--in-place)\b/.test(flat)) return patchInstead;
  if (/\b(python3?|py)\s+(-c\b|-(\s|$))/.test(command) && inlineWrite.test(command)) return scriptInstead;
  if (/\bnode\s+(-e\b|--eval\b|-(\s|$))/.test(command) && inlineWrite.test(command)) return scriptInstead;
  if (segmentsOf(command).some((segment) => sourceReader.test(segment) && sourceFile.test(segment))) return readInstead;
  if (redirectOutside(command, projectDir) !== undefined) return outsideInstead;
  return undefined;
}

const psWrite = /\b(Set-Content|Add-Content|Out-File|Tee-Object)\b|\[(System\.)?IO\.File\]::(Write|Append|Create)/i;
const psTemp = /\$env:(TEMP|TMP)\b|GetTempPath/i;
// A redirect to a file; `> $null`, `2>&1` and a comparison such as -gt are not.
const psRedirect = /(^|[^<>=\-|\d])\d?>>?\s*(?!\$null\b)[^\s>&|]/i;

/** The PowerShell tool: the same rule as the Bash guard, with PowerShell's write commands. A line that names $env:TEMP may write (the target is under it). */
export function powershellRefusal(command) {
  if (linksNodeModules(command)) return linkInstead;
  const offending = command.split("\n").some((line) => {
    if (psTemp.test(line)) return false;
    return psWrite.test(line) || psRedirect.test(withoutQuotes(line).replace(/\d?>&\d/g, ""));
  });
  return offending ? "Create files with Write and patch them with Read + Edit: Set-Content and the like save without a BOM and bypass this guard. Only a target under $env:TEMP may be written from the shell." : undefined;
}

/** The worktree a command runs in: the git top level of the call's folder (the session's project folder may be the main folder while an agent works in a worktree). */
function worktreeOf(cwd) {
  if (!cwd) return process.env.CLAUDE_PROJECT_DIR ?? process.cwd();
  try {
    return execFileSync("git", ["rev-parse", "--show-toplevel"], { cwd, encoding: "utf8" }).trim();
  } catch {
    return cwd;
  }
}

async function main() {
  let input = "";
  for await (const chunk of process.stdin) input += chunk;
  let command;
  let tool;
  let cwd;
  try {
    const parsed = JSON.parse(input);
    command = parsed?.tool_input?.command;
    tool = parsed?.tool_name;
    cwd = typeof parsed?.cwd === "string" ? parsed.cwd : undefined;
  } catch {
    return;
  }
  if (typeof command !== "string") return;
  const reason = tool === "PowerShell" ? powershellRefusal(command) : refusal(command, worktreeOf(cwd));
  if (reason) {
    process.stderr.write(`${reason}\n`);
    process.exit(2);
  }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) await main();
