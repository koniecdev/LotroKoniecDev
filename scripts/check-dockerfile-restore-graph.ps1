#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Docker restore-graph guard (PowerShell twin of check-dockerfile-restore-graph.sh).

.DESCRIPTION
    Every image Dockerfile copies the .csproj files first, runs `dotnet restore`, and only then
    copies the sources — so NuGet restore lands in a layer keyed on the project graph alone and a
    C# edit never re-downloads packages. That optimisation has a silent failure mode:

        dotnet restore -> "Skipping project '.../Foo.csproj' because it was not found." -> exit 0

    A ProjectReference whose .csproj was never COPY'd does NOT fail the build. Restore quietly
    skips it, the cached layer is incomplete, and the later `dotnet build` re-restores the gap on
    every image build — reaching for the network in a step that is supposed to be offline. It stays
    green forever, so nobody notices; it is how Projections, Hateoas and Logging fell out of three
    Dockerfiles at once.

    For each Dockerfile that copies .csproj files explicitly, this derives the restore roots from
    the Dockerfile's own `dotnet restore` commands, walks the real ProjectReference graph on disk,
    and demands the COPY list cover the full transitive closure. Dockerfiles that copy whole source
    trees (Dockerfile.migrator.prod, Dockerfile.tests) have no list to go stale and are skipped.

    A run that checks no Dockerfile at all is not a pass (#1079). A wrong folder, or a Dockerfile
    renamed out of the `Dockerfile*` pattern, would otherwise switch the guard off.

    Exit codes: 0 = every checked COPY list is complete, 1 = a COPY list is incomplete,
    2 = cannot run, or nothing was checked.

    CI runs the .sh; this .ps1 is the local twin for Windows devs — keep the two in sync.
    Tests for both: scripts/tests/check-dockerfile-restore-graph.tests.sh.
#>

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot

# The patterns are written as in the .sh twin, so the two stay easy to compare. There, [[:space:]]
# means the six ASCII spaces (the C locale), and [^!-~] means any character that is not visible
# ASCII. Docker splits an instruction on ASCII spaces only. .NET has no [:space:] class, and its \s
# also takes a Unicode space, so each pattern turns [:space:] into the ASCII spaces. Only [:space:]
# is turned: write any other class in .NET syntax. Where Docker trims Unicode spaces too, the
# patterns use \s, which matches the same characters as Go's unicode.IsSpace.
$asciiSpace = ' \t\n\v\f\r'

# A COPY or ADD keyword in any case (Docker lowers it), then one flag word, such as `--link` or
# `--chown="app user"`, at a time.
$copyKeywordPattern = '^\s*([Cc][Oo][Pp][Yy]|[Aa][Dd][Dd])[[:space:]]+' -replace '\[:space:\]', $asciiSpace
$copyFlagPattern = '^--([^[:space:]"'']|"[^"]*"|''[^'']*'')*[[:space:]]+' -replace '\[:space:\]', $asciiSpace
$copyJsonPairPattern = '^\[[[:space:]]*"(?<source>[^"]*)"[[:space:]]*,[[:space:]]*"(?<destination>[^"]*)"[[:space:]]*\]$' -replace '\[:space:\]', $asciiSpace
$asciiSpaceRunPattern = '[[:space:]]+' -replace '\[:space:\]', $asciiSpace
# `dotnet restore` as the shell runs it: any spaces or tabs between the two words, and quotes around
# either word. Or an exec-form RUN ["dotnet", "restore", ...] list.
$restorePattern = 'dotnet["'']?([[:space:]]+["'']?|[[:space:]]*,[[:space:]]*")restore' -replace '\[:space:\]', $asciiSpace
# When an escape directive at the top of the file sets a backtick, Docker joins the lines that end in
# a backtick instead of a backslash. Used with -match, which ignores case, like grep -i in the .sh twin.
$escapeBacktickPattern = '^[^!-~]*#[^!-~]*escape[[:space:]]*=[[:space:]]*`' -replace '\[:space:\]', $asciiSpace
# Docker reads the lines after `RUN <<EOF` up to `EOF` as the content of the instruction, with or
# without ONBUILD in front.
$heredocPattern = '^[^!-~]*([Oo][Nn][Bb][Uu][Ii][Ll][Dd][[:space:]]+)?([Rr][Uu][Nn]|[Cc][Oo][Pp][Yy]|[Aa][Dd][Dd])[[:space:]].*<<-?[^[:space:]<]' -replace '\[:space:\]', $asciiSpace

function Get-NormalizedPath {
    # Collapse "a/b/../c" to "a/c" without touching the filesystem — the referenced project may
    # legitimately not exist (that is what we are hunting).
    param([Parameter(Mandatory)][string] $Path)

    $parts = [System.Collections.Generic.List[string]]::new()
    foreach ($segment in ($Path -replace '\\', '/') -split '/') {
        if ($segment -eq '' -or $segment -eq '.') { continue }
        if ($segment -eq '..') {
            # RemoveAt, never $parts[0..($parts.Count - 2)]: on a one-element list that slice is
            # 0..-1, which PowerShell reads as the index pair {0, -1} and DUPLICATES the element
            # instead of emptying the list — "App/../Lib" would normalise to "App/App/Lib".
            if ($parts.Count -gt 0) { $parts.RemoveAt($parts.Count - 1) }
            continue
        }
        $parts.Add($segment)
    }
    return ($parts -join '/')
}

function Get-ProjectReference {
    param([Parameter(Mandatory)][string] $Project)

    $full = Join-Path $repoRoot $Project
    if (-not (Test-Path -LiteralPath $full)) { return @() }

    # A project the guard cannot read must not pass as a leaf: it would hide its whole subtree (#1079).
    try {
        $referenceLines = @(Select-String -LiteralPath $full -Pattern 'ProjectReference\s+Include="([^"]+)"' -AllMatches -ErrorAction Stop)
    }
    catch {
        Write-Host "Docker restore-graph guard: could not read ${Project}: $($_.Exception.Message)"
        exit 2
    }

    $dir = Split-Path -Parent $Project
    $refs = @()
    foreach ($match in $referenceLines) {
        foreach ($m in $match.Matches) {
            $refs += Get-NormalizedPath "$dir/$($m.Groups[1].Value)"
        }
    }
    return $refs
}

function Get-RestoreClosure {
    param([Parameter(Mandatory)][string[]] $Roots)

    $seen = [System.Collections.Generic.HashSet[string]]::new()
    $missingOnDisk = [System.Collections.Generic.List[string]]::new()
    $queue = [System.Collections.Generic.Queue[string]]::new()
    foreach ($root in $Roots) { $queue.Enqueue((Get-NormalizedPath $root)) }

    while ($queue.Count -gt 0) {
        $project = $queue.Dequeue()
        if (-not $seen.Add($project)) { continue }
        if (-not (Test-Path -LiteralPath (Join-Path $repoRoot $project))) {
            $missingOnDisk.Add($project)
            continue
        }
        foreach ($ref in (Get-ProjectReference $project)) { $queue.Enqueue($ref) }
    }

    return [pscustomobject]@{ Needed = $seen; MissingOnDisk = $missingOnDisk }
}

function Join-Continuation {
    # Returns the Dockerfile one instruction per line. It follows the rules of Docker's own parser that
    # decide where an instruction starts and ends (BuildKit, frontend/dockerfile/parser/parser.go).
    # The COPY list and the restore roots are both read from this output, so they cannot disagree on
    # what a comment or a continuation is. The caller has already split the lines on LF and dropped
    # each CR at a line end.
    #   - A line whose first character after any spaces is `#` is a comment. Comments go first: a
    #     commented-out `# dotnet restore Foo.csproj` must not add a restore root to a Dockerfile
    #     that restores nothing.
    #   - A `\` at the end of a line, with any spaces or tabs after it, joins the next line on. A `\\`
    #     there does not, as in Docker.
    #   - Inside such a join, a line of only spaces is skipped and the join goes on.
    # AllowEmptyString: a Mandatory string[] otherwise rejects the blank lines every Dockerfile has.
    param(
        [Parameter(Mandatory)]
        [AllowEmptyString()]
        [AllowEmptyCollection()]
        [string[]] $Lines
    )

    $joined = @()
    $buffer = ''
    $joining = $false
    foreach ($line in $Lines) {
        if ($line -match '^\s*#') { continue }
        if ($joining -and $line -match '^\s*$') { continue }
        if ($line -match '(^|[^\\])\\[ \t]*$') { $buffer += $line -replace '\\[ \t]*$', ''; $joining = $true; continue }
        $joined += ($buffer + $line)
        $buffer = ''
        $joining = $false
    }
    if ($joining) { $joined += $buffer }
    return $joined
}

function Get-CopiedProject {
    # Returns each .csproj that a COPY or ADD puts at its own path, the path the restore reads,
    # normalised. A COPY is read the way Docker reads it: flag words, then a JSON list or the shell
    # form, without the quotes around a word. Docker splits the shell form on ASCII spaces only.
    #   - A COPY with --from= copies from another stage or image, not from this repo: left out.
    #   - A COPY with --parents puts the source's folders under the destination: left out.
    #   - A COPY with more than one source puts every file straight into the destination folder: left
    #     out.
    #   - The destination must be the source's own folder with a trailing `/` (or `.` for the root),
    #     or the source's full path. `src/Lib` without the `/` writes a file of that name when the
    #     folder does not exist yet. An absolute destination is left out: the guard does not track
    #     WORKDIR.
    param(
        [Parameter(Mandatory)]
        [AllowEmptyString()]
        [AllowEmptyCollection()]
        [string[]] $Instructions
    )

    foreach ($line in $Instructions) {
        if ($line -cnotmatch $copyKeywordPattern) { continue }
        $rest = $line.Substring($Matches[0].Length)
        $elsewhere = $false
        while ($rest -cmatch $copyFlagPattern) {
            if ($rest.StartsWith('--from=', [System.StringComparison]::Ordinal) -or
                $rest.StartsWith('--parents', [System.StringComparison]::Ordinal)) { $elsewhere = $true }
            $rest = $rest.Substring($Matches[0].Length)
        }
        if ($elsewhere) { continue }

        # Trim drops the same characters as Go's unicode.IsSpace, which Docker trims here.
        $rest = $rest.Trim()
        if ($rest.StartsWith('[', [System.StringComparison]::Ordinal)) {
            if ($rest -cnotmatch $copyJsonPairPattern) { continue }
            $source = $Matches['source']
            $destination = $Matches['destination']
        }
        else {
            $words = @($rest -csplit $asciiSpaceRunPattern)
            if ($words.Count -ne 2) { continue }
            $source = $words[0] -creplace '^"(.*)"$|^''(.*)''$', '$1$2'
            $destination = $words[1] -creplace '^"(.*)"$|^''(.*)''$', '$1$2'
        }
        # An empty destination is no path at all, and Get-NormalizedPath refuses an empty string.
        if (-not $source.EndsWith('.csproj', [System.StringComparison]::Ordinal) -or $destination -eq '') { continue }

        $source = Get-NormalizedPath $source
        $folder = if ($source.Contains('/')) { $source.Substring(0, $source.LastIndexOf('/')) } else { '' }
        if ($destination.StartsWith('/', [System.StringComparison]::Ordinal)) { continue }
        if ($destination.EndsWith('/', [System.StringComparison]::Ordinal) -or $destination -ceq '.') {
            if ((Get-NormalizedPath $destination) -cne $folder) { continue }
        }
        elseif ((Get-NormalizedPath $destination) -cne $source) {
            continue
        }
        $source
    }
}

function Find-Dockerfile {
    # Walks the tree the way the .sh twin's find does, so both twins check the same files.
    # -Force: without it, PowerShell on Linux and macOS skips every dot-folder (.docker, .github),
    # which find enters. .git and .claude at the root, and every node_modules, bin and obj, are never
    # entered, so a loop worktree or a build folder that changes during the walk cannot fail it.
    # Symbolic links and junctions are not followed, as with find's default -P. Other reparse points,
    # like OneDrive placeholders, are ordinary files and folders here. -clike matches the name with
    # case, as find -name does.
    param(
        [Parameter(Mandatory)][string] $Directory,
        [switch] $IsRoot
    )

    foreach ($item in Get-ChildItem -LiteralPath $Directory -Force -ErrorAction Stop) {
        if ($item.LinkType -eq 'SymbolicLink' -or $item.LinkType -eq 'Junction') { continue }
        if ($item.PSIsContainer) {
            if ($item.Name -ceq 'node_modules' -or $item.Name -ceq 'bin' -or $item.Name -ceq 'obj') { continue }
            if ($IsRoot -and ($item.Name -ceq '.git' -or $item.Name -ceq '.claude')) { continue }
            Find-Dockerfile -Directory $item.FullName
        }
        elseif ($item.Name -clike 'Dockerfile*') {
            $item
        }
    }
}

# @(...) keeps this an array even for 0 or 1 hits — `foreach` over a bare $null iterates ONCE with
# a null item, which would blow up on .FullName below.
# A listing error stops the guard with exit 2, like a failed find in the .sh twin: a folder the
# guard cannot read may hold the Dockerfile it should check.
try {
    $dockerfiles = @(Find-Dockerfile -Directory $repoRoot -IsRoot | Sort-Object FullName)
}
catch {
    Write-Host "Docker restore-graph guard: could not list the Dockerfiles under ${repoRoot}: $($_.Exception.Message)"
    exit 2
}

$script:fail = $false
$checked = 0

foreach ($dockerfile in $dockerfiles) {
    $relative = $dockerfile.FullName.Substring($repoRoot.Length + 1) -replace '\\', '/'
    try {
        # -Raw, because Get-Content would also end a line at a lone CR, and Docker ends one only at LF.
        # [string] turns the $null of an empty file into ''.
        [string] $text = Get-Content -LiteralPath $dockerfile.FullName -Raw -ErrorAction Stop
    }
    catch {
        Write-Host "Docker restore-graph guard: could not read ${relative}: $($_.Exception.Message)"
        exit 2
    }
    # As in the .sh twin: NUL characters go, and so does the CR of a CRLF line end.
    $lines = @((($text -replace "`0", '') -split "`n") -replace '\r+$', '')
    $instructions = @(Join-Continuation $lines)

    # Docker takes the directive only at the top of the file. The guard refuses it on any comment
    # line: a false alarm costs less than a restore root that Join-Continuation would hide.
    if ($lines -match $escapeBacktickPattern) {
        Write-Host "Docker restore-graph guard: $relative sets a backtick as its escape character, and this guard joins lines only on a backslash."
        exit 2
    }

    $copied = @(Get-CopiedProject $instructions)
    if ($copied.Count -eq 0) { continue }

    # Docker reads a heredoc body as text, but the guard would read a COPY line in it as an instruction.
    if ($instructions -cmatch $heredocPattern) {
        Write-Host "Docker restore-graph guard: $relative uses a heredoc (<<), and this guard cannot tell its lines from instructions."
        exit 2
    }

    # -cnotmatch: the shell runs `dotnet`, never `DOTNET`, and the .sh twin's grep keeps the case too.
    $roots = @()
    foreach ($line in $instructions) {
        if ($line -cnotmatch $restorePattern) { continue }
        foreach ($m in [regex]::Matches($line, '[A-Za-z0-9_./-]+\.csproj')) { $roots += $m.Value }
    }
    # -CaseSensitive, as the .sh twin's `sort -u` compares bytes: two roots that differ only in case
    # are two paths on the Linux image build.
    $roots = $roots | Sort-Object -Unique -CaseSensitive

    if ($roots.Count -eq 0) {
        $script:fail = $true
        Write-Host "X $relative copies .csproj files but never runs ``dotnet restore`` on one.`n"
        continue
    }

    $checked++
    $closure = Get-RestoreClosure -Roots $roots

    if ($closure.MissingOnDisk.Count -gt 0) {
        $script:fail = $true
        Write-Host "X $relative restores a project graph that references files which do not exist:"
        foreach ($project in $closure.MissingOnDisk) { Write-Host "    $project" }
        Write-Host ""
    }

    # Ordinal, because the Linux image build is case-sensitive: a COPY ["lib/lib.csproj"] that
    # should read "Lib/Lib.csproj" lands no file there and restore skips it. PowerShell's
    # -notcontains would compare case-insensitively and wave that Dockerfile through, while the
    # .sh twin (byte-exact `comm`) fails it. The twins must return the same verdict.
    $copiedSet = [System.Collections.Generic.HashSet[string]]::new([string[]] $copied, [System.StringComparer]::Ordinal)
    $missing = @($closure.Needed | Where-Object { -not $copiedSet.Contains($_) } | Sort-Object)
    if ($missing) {
        $script:fail = $true
        Write-Host "X $relative does not COPY every .csproj its restore graph needs:"
        foreach ($project in $missing) { Write-Host "    missing: $project" }
        Write-Host "    (dotnet restore SKIPS these silently - the restore layer is cached incomplete)"
        Write-Host ""
    }
}

if ($script:fail) {
    Write-Host "----------------------------------------------------------------------"
    Write-Host "Docker restore-graph guard FAILED."
    Write-Host 'Add the missing COPY ["...csproj", ".../"] lines, mirroring the sibling entries.'
    Write-Host "See CLAUDE.md -> 'Docker restore layers are loud and gated': a new project must join"
    Write-Host "every Dockerfile whose restore graph reaches it."
    exit 1
}

if ($checked -eq 0) {
    Write-Host "Docker restore-graph guard: no Dockerfile under $repoRoot copies a .csproj list, so nothing was checked."
    Write-Host "Check the path, and that the image Dockerfiles still match 'Dockerfile*'."
    exit 2
}

Write-Host "OK Docker restore-graph guard passed - $checked Dockerfile(s) copy their full .csproj closure."
