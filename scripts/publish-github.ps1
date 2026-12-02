# pwsh -File scripts\publish-github.ps1
#
# Puts XrmRun on GitHub as two repos on the logged-in account:
#   - XrmRun-dev (private, visible to you only): the whole work, as it is. Local main and every phase* branch with their
#     full history, .scratch/ included. Its main = phase6. Locally it becomes `origin`; work continues on main and reaches
#     it by `git push`.
#   - XrmRun (public): the clean product, one commit per release, built from main's tree without .scratch/, .claude/skills
#     and git-ignored files. Locally it is the `public` remote; its commits are never checked out on a working branch.
# Before running: `winget install GitHub.cli`, then `gh auth login` (browser),
# and wait until no XrmRun agent is working (the chief of staff says when).
# To see first what it would do, changing nothing: pwsh -File scripts\publish-github.ps1 -DryRun
#
# First run (no `origin` remote yet):
#   1. checks gh is logged in, the working tree is clean, `phase6` exists, local `main` holds nothing `phase6` doesn't,
#      no XrmRun-dev repo yet; prints what XrmRun-dev would get
#   2. builds the public tree of `phase6` in a temporary index: without .scratch/, .claude/skills or any git-ignored file,
#      with OWNER in the package's repo URLs (XrmRun.nuspec projectUrl, iconUrl) replaced by your GitHub login
#   3. checks that tree: no Windows user name, no C:\Users\<name> path, no personal email (git user.email or any other
#      address that isn't made up), no real Dataverse org URL, no link in README, docs/ or skills/ to a file the tree
#      lacks; a hit stops the run with the file and line
#   4. makes the public commit "XrmRun v1", no parent, author and committer your GitHub noreply address
#   5. creates github.com/<you>/XrmRun-dev (private), moves local `main` to `phase6` and switches to it, adds `origin`,
#      pushes main and the phase* branches as they are
#   6. creates github.com/<you>/XrmRun (public), adds the `public` remote, pushes the commit as its main, sets topics,
#      disables the wiki
# Later runs (a new public version; `origin` is XrmRun-dev): the same steps 2 to 4 from `main`, which must be pushed to
# XrmRun-dev first. The commit's parent is the public main and its message -Message, else "XrmRun <version>" from the
# nuspec, so the public history is one commit per release. Then step 6 pushes it (a fast-forward, never a force).
#
# -DryRun runs the checks and steps 2 to 4, and prints what each repo would get. It reads GitHub (gh, and a fetch of the
# public main's objects when there is one) but creates and pushes nothing. The commit it makes has no branch or ref
# pointing at it (git drops it later); no branch moves, no file changes, nothing is staged, no remote is added.
param([switch]$DryRun, [string]$Message)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
Set-Location (Split-Path $PSScriptRoot -Parent)
$latest = 'phase6'
$devRepo = 'XrmRun-dev'
$publicRepo = 'XrmRun'
# The files whose repo URLs say OWNER until the repo is public (the CI publish job refuses '/OWNER/'). README names no repo URL.
$ownerFiles = @('XrmRun.nuspec')
# Made-up addresses the tests and docs use, and the commit trailers' addresses; any other email in the tree stops the run.
# Also XrmRun's state file names (spec 6.3: state@<alias>.json, state.<scenario>@<alias>.json), which only look like one.
$allowedEmail = '@(contoso\.com|[a-z0-9.-]*\.example|example\.(com|org|net)|users\.noreply\.github\.com)$|^noreply@anthropic\.com$|^state(\.[a-z0-9_-]+)?@[a-z0-9._-]+\.json$'
# Made-up org names in Dataverse URLs (whole name: contoso, contoso-dev...); '.example' after the host also makes a URL made up.
$allowedOrg = '^(contoso(-[a-z0-9]+)*|fabrikam(-[a-z0-9]+)*|yourorg|org|example)$'
# Paths that never go into the public tree, even if .gitignore forgot one: the working notes, third-party skills, local files.
$localOnly = '^(\.scratch/|\.claude/(skills/|worktrees/|settings\.local\.json$)|\.xtb/|artifacts/|\.xrmrun/|Directory\.Build\.targets$|(.*/)?(bin|obj)/)'
# The public files a reader follows links in: none may point to a file the public tree lacks (such as .scratch/).
$linkedDocs = '^(README\.md|docs/.+\.md|skills/.+\.md)$'

$ok = $true
function Assert-Exit([string]$what) { if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)." } }
function Check([string]$label, [bool]$pass, [string]$detail) {
    Write-Host ("{0} {1}{2}" -f $(if ($pass) { 'ok  ' } else { 'FAIL' }), $label, $(if ($detail) { ": $detail" }))
    if (-not $pass) { $script:ok = $false }
}
function Test-Ref([string]$ref) { git rev-parse --verify --quiet $ref *> $null; $LASTEXITCODE -eq 0 }

# A blob's exact bytes, decoded as UTF-8 (PowerShell would re-encode a native command's output).
function Read-Blob([string]$spec) {
    $psi = [Diagnostics.ProcessStartInfo]::new('git')
    'cat-file', 'blob', $spec | ForEach-Object { $psi.ArgumentList.Add($_) }
    $psi.RedirectStandardOutput = $true
    $psi.UseShellExecute = $false
    $p = [Diagnostics.Process]::Start($psi)
    $bytes = [IO.MemoryStream]::new()
    $p.StandardOutput.BaseStream.CopyTo($bytes)
    $p.WaitForExit()
    if ($p.ExitCode -ne 0) { throw "git cat-file failed for $spec" }
    [Text.Encoding]::UTF8.GetString($bytes.ToArray())
}

# Lines of $tree that git grep finds with $gitPattern (extended regex, any case), as File, Line, Text.
function Find-InTree([string]$tree, [string]$gitPattern, [switch]$Fixed) {
    $mode = if ($Fixed) { '-F' } else { '-E' }
    $out = @(git grep -n -I -i $mode -e $gitPattern $tree -- .)
    if ($LASTEXITCODE -gt 1) { throw "git grep failed for '$gitPattern' (exit code $LASTEXITCODE)." }   # 1 = no match
    foreach ($o in $out) {
        $parts = $o -split ':', 4   # <tree>:<path>:<line>:<text>
        [pscustomobject]@{ File = $parts[1]; Line = $parts[2]; Text = $parts[3] }
    }
}

# Markdown links in the public docs whose target (relative to the file, anchor dropped) is no file or folder of $tree.
function Find-BrokenLinks([string]$tree, [string[]]$files) {
    $known = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($f in $files) {
        [void]$known.Add($f)
        $d = $f
        while ($d.Contains('/')) { $d = $d.Substring(0, $d.LastIndexOf('/')); [void]$known.Add($d) }
    }
    foreach ($f in $files -match $linkedDocs) {
        $dir = if ($f.Contains('/')) { $f.Substring(0, $f.LastIndexOf('/')) } else { '' }
        $lines = (Read-Blob "${tree}:$f") -split "`n"
        for ($n = 0; $n -lt $lines.Count; $n++) {
            foreach ($m in [regex]::Matches($lines[$n], '\]\(<?([^)\s>]+)>?(\s+"[^"]*")?\)')) {
                $target = $m.Groups[1].Value
                if ($target -match '^([a-z][a-z0-9+.-]*:|#)') { continue }   # a URL, a mailto or an anchor in the same file
                $target = [Uri]::UnescapeDataString(($target -split '[#?]', 2)[0]).TrimEnd('/')
                $parts = [Collections.Generic.List[string]]::new()
                if (-not $target.StartsWith('/') -and $dir) { $parts.AddRange([string[]]($dir -split '/')) }
                foreach ($s in $target -split '/') {
                    if ($s -eq '..') { if ($parts.Count) { $parts.RemoveAt($parts.Count - 1) } else { $parts.Add('..') } }
                    elseif ($s -and $s -ne '.') { $parts.Add($s) }
                }
                if (-not $known.Contains($parts -join '/')) { [pscustomobject]@{ File = $f; Line = $n + 1; Text = $m.Value } }
            }
        }
    }
}

function Show-Hits([string]$label, $hits) {
    Check $label (-not $hits) $(if ($hits) { "$(@($hits).Count) line(s)" })
    foreach ($h in @($hits) | Select-Object -First 20) { Write-Host ("       {0}:{1}: {2}" -f $h.File, $h.Line, $h.Text.Trim().Substring(0, [Math]::Min(160, $h.Text.Trim().Length))) }
}

# 1. what must hold before anything is built
gh auth status *> $null
$loggedIn = $LASTEXITCODE -eq 0
Check 'gh is logged in' $loggedIn $(if (-not $loggedIn) { 'run gh auth login' })
$dirty = @(git status --porcelain)
Check 'the working tree is clean (nothing changed, nothing staged)' ($dirty.Count -eq 0) $(if ($dirty) { "$($dirty.Count) changed file(s), e.g. $($dirty[0].Trim())" })
if ($loggedIn) {
    $login = gh api user --jq .login; Assert-Exit 'gh api user'
    $id = gh api user --jq .id; Assert-Exit 'gh api user'
} else {
    $login = 'LOGIN'
    $id = '0'
}
$noreply = "$id+$login@users.noreply.github.com"
$devUrl = "https://github.com/$login/$devRepo.git"

# The private repo: set up already when `origin` exists (then it must be XrmRun-dev, and the release comes from main).
$originUrl = git remote get-url origin 2> $null
$firstRun = $LASTEXITCODE -ne 0
$phaseBranches = @()
if ($firstRun) {
    $source = $latest
    $hasSource = Test-Ref "refs/heads/$latest"
    Check "branch $latest exists" $hasSource ''
    if ($hasSource -and (Test-Ref refs/heads/main)) {
        git merge-base --is-ancestor main $latest
        Check "local main holds nothing $latest doesn't (it is moved to $latest)" ($LASTEXITCODE -eq 0) ''
    }
    if ($loggedIn) {
        gh repo view "$login/$devRepo" *> $null
        Check "no repo $login/$devRepo yet" ($LASTEXITCODE -ne 0) ''
    }
    $phaseBranches = @(git for-each-ref --format='%(refname:short)' 'refs/heads/phase*')
} else {
    $source = 'main'
    Check "origin is the private repo $devRepo" ($originUrl -match "[/\\]$devRepo(\.git)?[/\\]?$") $originUrl
    $hasSource = Test-Ref refs/heads/main
    Check 'branch main exists' $hasSource ''
    if ($hasSource -and (Test-Ref refs/remotes/origin/main)) {
        $ahead = git rev-list --count origin/main..main; Assert-Exit 'git rev-list'
        Check "main is pushed to $devRepo" ($ahead -eq '0') $(if ($ahead -ne '0') { "$ahead commit(s) not pushed: run git push" })
    } elseif ($hasSource) {
        Check "main is pushed to $devRepo" $false 'origin/main is unknown here: run git push -u origin main'
    }
}

# The public repo: the `public` remote when there is one, else github.com/<you>/XrmRun. Its main, if any, is the parent.
$publicRemote = git remote get-url public 2> $null
if ($LASTEXITCODE -ne 0) { $publicRemote = $null }
$publicUrl = if ($publicRemote) { $publicRemote } else { "https://github.com/$login/$publicRepo.git" }
if ($publicRemote) {
    Check "the public remote is a repo named $publicRepo" ($publicRemote -match "[/\\]$publicRepo(\.git)?[/\\]?$") $publicRemote
    $publicExists = $true
} elseif ($loggedIn) {
    gh repo view "$login/$publicRepo" *> $null
    $publicExists = $LASTEXITCODE -eq 0
} else {
    $publicExists = $false
}
$parent = $null
if ($publicExists) {
    $head = @(git ls-remote $publicUrl refs/heads/main)
    Assert-Exit "git ls-remote $publicUrl"
    if ($head) {
        $parent = ($head[0] -split '\s+')[0]
        # The objects only: no remote-tracking ref and no FETCH_HEAD is written.
        git fetch -q --no-tags --no-write-fetch-head $publicUrl refs/heads/main
        Assert-Exit "git fetch of the public main from $publicUrl"
    }
}
$emails = @(git config --get-all user.email) + @(git config --global --get-all user.email) | Where-Object { $_ -and $_ -notmatch $allowedEmail } | Sort-Object -Unique
$userName = Split-Path $env:USERPROFILE -Leaf
if (-not $hasSource) { Write-Host 'Fix the FAIL lines first. Nothing was changed.'; exit 1 }

# What the private repo gets (first run only): the branches as they are.
if ($firstRun) {
    Write-Host ''
    Write-Host "Private $login/${devRepo}:"
    Write-Host ("  main = {0} ({1}, {2} commits), pushed as it is, with .scratch/ and the full history" -f $latest, (git rev-parse --short $latest), (git rev-list --count $latest))
    Write-Host ("  branches pushed as they are: {0}" -f ($phaseBranches -join ', '))
    $others = @(git for-each-ref --format='%(refname:short)' refs/heads | Where-Object { $_ -ne 'main' -and $_ -notin $phaseBranches })
    foreach ($b in $others) {
        git merge-base --is-ancestor $b $latest
        Write-Host ("  not pushed: {0}{1}" -f $b, $(if ($LASTEXITCODE -eq 0) { " (its commits are in $latest)" } else { " (holds commits $latest lacks: push it by hand if you want it)" }))
    }
    $skillCommits = @(git log --format=%h $latest @phaseBranches -- .claude/skills)
    if ($skillCommits) { Write-Host ("  third-party skills (.claude/skills) are in {0} old commit(s) ({1}), not in {2}'s tree: they reach the private repo only" -f $skillCommits.Count, ($skillCommits -join ', '), $latest) }
}

# 2. the public tree, built in a temporary index (the real index and the working tree are not touched)
Write-Host ''
Write-Host ("Public $login/${publicRepo}: {0}" -f $(if ($parent) { "a new release on top of its main $($parent.Substring(0, 7))" } else { 'the first release' }))
$temp = Join-Path ([IO.Path]::GetTempPath()) "xrmrun-publish-$PID"
New-Item -ItemType Directory -Force $temp | Out-Null
$env:GIT_INDEX_FILE = Join-Path $temp 'index'
try {
    git read-tree $source
    if ($LASTEXITCODE -ne 0) { throw "git read-tree $source failed" }
    git rm -r -q --cached --ignore-unmatch -- .scratch .claude/skills
    Assert-Exit 'git rm of .scratch and .claude/skills'
    $ignored = @(git ls-files -c -i --exclude-standard)
    if ($ignored) { git rm -q --cached -- $ignored; Assert-Exit 'git rm of the git-ignored files' }
    Write-Host ("Left out of the public commit: .scratch/, .claude/skills{0}" -f $(if ($ignored) { ", $($ignored.Count) git-ignored file(s): $($ignored -join ', ')" }))
    foreach ($f in $ownerFiles) {
        $text = Read-Blob "${source}:$f"
        $lines = $text -split "`n"
        for ($n = 0; $n -lt $lines.Count; $n++) {
            if ($lines[$n].Contains('/OWNER/')) { Write-Host ("OWNER filled in {0}:{1}: {2}" -f $f, ($n + 1), $lines[$n].Trim().Replace('/OWNER/', "/$login/")) }
        }
        if ($text.Contains('/OWNER/')) {
            $file = Join-Path $temp 'blob'
            [IO.File]::WriteAllBytes($file, [Text.UTF8Encoding]::new($false).GetBytes($text.Replace('/OWNER/', "/$login/")))
            $blob = git hash-object -w --no-filters -- $file
            Assert-Exit "git hash-object of $f"
            git update-index --cacheinfo "100644,$blob,$f"
            if ($LASTEXITCODE -ne 0) { throw "Could not stage the OWNER change of $f in the temporary index" }
        }
    }
    $tree = git write-tree
    if ($LASTEXITCODE -ne 0) { throw 'git write-tree failed' }
    $leftIgnored = @(git ls-files -c -i --exclude-standard)
} finally {
    Remove-Item Env:GIT_INDEX_FILE
    Remove-Item -Recurse -Force $temp
}

# 3. checks on the exact tree that would be pushed
$files = @(git ls-tree -r --name-only $tree)
Write-Host "Files in the public commit: $($files.Count)"
$local = @($files -match $localOnly)
Check 'no .scratch/, no .claude/skills, no local-only and no git-ignored file' (-not $local -and -not $leftIgnored) $(if ($local -or $leftIgnored) { (@($local) + @($leftIgnored) | Select-Object -First 5) -join ', ' })
Check 'no OWNER left in the package URLs' (-not ($ownerFiles | Where-Object { (Read-Blob "${tree}:$_").Contains('/OWNER/') })) ''
$named = @($files -match [regex]::Escape($userName))
Check "no file named after '$userName'" (-not $named) $(if ($named) { ($named | Select-Object -First 5) -join ', ' })
Show-Hits "no line naming '$userName'" (Find-InTree $tree $userName -Fixed)
Show-Hits 'no C:\Users\<name> path' (Find-InTree $tree '([a-z]:|/[a-z])[\\/]+users[\\/]+' | Where-Object { $_.Text -match '([a-z]:|(^|[^a-z0-9])/[a-z])[\\/]+users[\\/]+(?!<|%|contoso)' })
Show-Hits 'no personal email' (@(foreach ($e in $emails) { Find-InTree $tree $e -Fixed }) + @(Find-InTree $tree '[a-z0-9._%+-]+@[a-z0-9-]+\.[a-z0-9.-]+' | Where-Object {
    @([regex]::Matches($_.Text, '[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+\.[A-Za-z0-9.-]*[A-Za-z]') | Where-Object { $_.Value -notmatch $allowedEmail }).Count -gt 0 }))
Show-Hits 'no real Dataverse org URL' (Find-InTree $tree '\.crm[0-9]*\.(microsoft)?dynamics\.(com|cn|us|de)' | Where-Object {
    @([regex]::Matches($_.Text, '([A-Za-z0-9-]+)\.(api\.)?crm[0-9]*\.(microsoft)?dynamics\.(com|cn|us|de)(?!\.example)', 'IgnoreCase') | Where-Object { $_.Groups[1].Value -notmatch $allowedOrg }).Count -gt 0 })
Show-Hits 'no link in README, docs/ or skills/ to a file the public tree lacks' (Find-BrokenLinks $tree $files)

# 4. the public commit; nothing points at it until it is pushed
# The package version in a commit or tree, '' when it has no nuspec.
function Get-Version([string]$treeish) {
    git cat-file -e "${treeish}:XrmRun.nuspec" 2> $null
    if ($LASTEXITCODE -ne 0) { return '' }
    [regex]::Match((Read-Blob "${treeish}:XrmRun.nuspec"), '<version>([^<]+)</version>').Groups[1].Value
}
$version = Get-Version $tree
$subject = if ($Message) { $Message } elseif ($parent) { "XrmRun $version" } else { 'XrmRun v1' }
if ($parent) {
    $parentTree = git rev-parse "$parent^{tree}"; Assert-Exit 'git rev-parse of the public main'
    Check 'something changed since the last public release' ($parentTree -ne $tree) ''
    $lastVersion = Get-Version $parent
    Check "the version changed since the last public release ($lastVersion)" ($Message -or $version -ne $lastVersion) $(if (-not $Message -and $version -eq $lastVersion) { 'bump it (XrmRun.nuspec, the Plugin Version and AssemblyVersion), or pass -Message to publish under the same version' })
    $stat = git diff --shortstat $parent $tree
    Write-Host "Changes since $($parent.Substring(0, 7)):$stat"
}
$env:GIT_AUTHOR_NAME = $env:GIT_COMMITTER_NAME = $login
$env:GIT_AUTHOR_EMAIL = $env:GIT_COMMITTER_EMAIL = $noreply
try { $commit = if ($parent) { git commit-tree $tree -p $parent -m $subject } else { git commit-tree $tree -m $subject } } finally {
    'GIT_AUTHOR_NAME', 'GIT_COMMITTER_NAME', 'GIT_AUTHOR_EMAIL', 'GIT_COMMITTER_EMAIL' | ForEach-Object { Remove-Item "Env:$_" }
}
Check "the public commit '$subject' was made" ($LASTEXITCODE -eq 0 -and $commit) ("$commit, parent {0}, author $noreply" -f $(if ($parent) { $parent } else { 'none' }))

if ($DryRun) {
    Write-Host ''
    Write-Host 'The real run would:'
    if ($firstRun) {
        Write-Host "  create github.com/$login/$devRepo (private), move main to $latest and switch to it, add origin = $devUrl,"
        Write-Host "  push main and $($phaseBranches -join ', ') as they are;"
    }
    Write-Host ("  {0}push that commit as the public main{1}." -f $(if (-not $publicExists) { "create github.com/$login/$publicRepo (public), " } else { '' }), $(if (-not $publicRemote) { " (remote public = $publicUrl)" } else { '' }))
    Write-Host 'No branch is moved by the public release; the phase branches stay as they are.'
    Write-Host $(if ($ok) { 'Dry run: every check passed.' } else { 'Dry run: fix the FAIL lines before the real run.' })
    exit $(if ($ok) { 0 } else { 1 })
}
if (-not $ok) { throw 'A check failed (see the FAIL lines). Nothing was published.' }

# 5. first run: the private repo (if creating it fails, nothing has changed here and the script can run again)
if ($firstRun) {
    gh repo create $devRepo --private --description 'XrmRun working repo: full history, phase branches and working notes.'
    if ($LASTEXITCODE -ne 0) { throw 'gh repo create failed. Nothing changed; fix the error and run this script again.' }
    $visibility = gh repo view "$login/$devRepo" --json visibility --jq .visibility
    if ($visibility -ne 'PRIVATE') {
        Write-Host "github.com/$login/$devRepo says its visibility is '$visibility', not PRIVATE. Nothing was pushed. Check it on GitHub (Settings › General › Danger Zone), or delete it: gh repo delete $login/$devRepo"
        exit 1
    }
    try {
        if ((git branch --show-current) -eq 'main') { git merge -q --ff-only $latest; Assert-Exit "git merge --ff-only $latest" }
        else { git branch -f main $latest; Assert-Exit 'git branch -f main' }
        git switch -q main; Assert-Exit 'git switch main'
        git remote add origin $devUrl; Assert-Exit 'git remote add origin'
        git push -u origin main; Assert-Exit 'git push of main'
        if ($phaseBranches) { git push origin @phaseBranches; Assert-Exit 'git push of the phase branches' }
    } catch {
        Write-Host "$_"
        Write-Host "The private repo github.com/$login/$devRepo exists; main is now $latest here (it held nothing more). To start over:"
        Write-Host "  git remote remove origin; gh repo delete $login/$devRepo; then run this script again."
        Write-Host "  Or fix the error and run: git push -u origin main; git push origin $($phaseBranches -join ' '); then this script again."
        Write-Host '  A push refused with GH007: GitHub blocks pushes of commits that show your email. Turn off "Block command line'
        Write-Host '  pushes that expose my email" in github.com › Settings › Emails, push, then turn it back on.'
        exit 1
    }
    gh repo edit "$login/$devRepo" --default-branch main --enable-wiki=false
    if ($LASTEXITCODE -ne 0) { Write-Host "Pushed, but setting main as the default branch failed. Do it on github.com/$login/$devRepo › Settings." }
    Write-Host "Private repo ready: https://github.com/$login/$devRepo (you are on main, which tracks it)."
}

# 6. the public release (if it fails, the private repo is done and the next run of this script publishes only)
if (-not $publicExists) {
    gh repo create $publicRepo --public `
        --description 'XrmToolBox tool that compiles and runs C# scripts against Dataverse, by hand or from a coding agent through a local named pipe, inside limits only you set.'
    if ($LASTEXITCODE -ne 0) { throw 'gh repo create of the public repo failed. Nothing was published; fix the error and run this script again.' }
}
try {
    if (-not $publicRemote) { git remote add public $publicUrl; Assert-Exit 'git remote add public' }
    git push public "${commit}:refs/heads/main"; Assert-Exit 'git push of the public commit'
} catch {
    Write-Host "$_"
    Write-Host "Nothing new is public yet. Fix the error and run this script again (it builds the same commit), or run: git push public ${commit}:refs/heads/main"
    exit 1
}
if (-not $parent) {
    gh repo edit "$login/$publicRepo" --enable-issues --enable-wiki=false `
        --add-topic xrmtoolbox,dataverse,dynamics-365,power-platform,csharp,roslyn,scripting,ai-agents
    if ($LASTEXITCODE -ne 0) { Write-Host "Pushed, but setting the topics and turning off the wiki failed. Do it on github.com/$login/$publicRepo › Settings." }
}

Write-Host ''
Write-Host "Published '$subject': https://github.com/$login/$publicRepo"
Write-Host "Work continues in ${devRepo}: commit on main and git push. On the other PC: git clone $devUrl"
Write-Host 'A new public version: bump the version, push main, then run this script again.'
