<#
    Verify.ps1 - the repository gate. Run it before every commit you intend to keep.

      .\tools\Verify.ps1          full: clean Release build (warnings fail), every test, CLI smoke,
                                  docs check, privacy scan
      .\tools\Verify.ps1 -Quick   incremental build, CLI smoke, the Cli tests

    Progress goes to the console. The LAST line is always one JSON object:
      {"ok":true,"mode":"full","failures":[],"tests":{...},"seconds":..}
    Each failure is {"step":..,"detail":..}. Exit code: 0 when failures is empty, else 1.
    Step logs are kept under %TEMP%\FollowerForge-verify\ when a step fails.

    Windows PowerShell 5.1 and PowerShell 7 both run it; keep it ASCII.
#>
[CmdletBinding()]
param([switch]$Quick)

$ErrorActionPreference = 'Continue'
$started = Get-Date
$repo = Split-Path $PSScriptRoot -Parent
$sln = Join-Path $repo 'src\FollowerForge.slnx'
$cliDll = Join-Path $repo 'src\Cli\bin\Release\net10.0\FollowerForge.Cli.dll'
$logDir = Join-Path ([IO.Path]::GetTempPath()) 'FollowerForge-verify'
$failures = New-Object System.Collections.Generic.List[object]
$tests = [ordered]@{ passed = 0; failed = 0; skipped = 0; total = 0 }

function Add-Failure([string]$Step, [string]$Detail) {
    $failures.Add([ordered]@{ step = $Step; detail = $Detail })
    Write-Host "  FAIL $Step - $Detail" -ForegroundColor Red
}

# Runs a process with stdout and stderr captured separately as UTF-8 (both read asynchronously so
# a full pipe cannot deadlock). Returns exit code, stdout, stderr.
function Invoke-Captured([string]$File, [string[]]$Arguments, [hashtable]$Environment = @{}) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $File
    $psi.Arguments = ($Arguments | ForEach-Object {
        if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ }
    }) -join ' '
    $psi.WorkingDirectory = $repo
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = [Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [Text.Encoding]::UTF8
    foreach ($k in $Environment.Keys) { $psi.EnvironmentVariables[$k] = $Environment[$k] }
    $p = [Diagnostics.Process]::Start($psi)
    $out = $p.StandardOutput.ReadToEndAsync()
    $err = $p.StandardError.ReadToEndAsync()
    $p.WaitForExit()
    [pscustomobject]@{ Exit = $p.ExitCode; Out = $out.Result; Err = $err.Result }
}

function Save-Log([string]$Name, [string]$Text) {
    New-Item -ItemType Directory -Force $logDir | Out-Null
    $path = Join-Path $logDir ($Name + '.log')
    [IO.File]::WriteAllText($path, $Text)
    $path
}

# The lines worth reading from a long build or test log.
function Get-Highlights([string]$Text, [int]$Max = 8) {
    $lines = $Text -split "`r?`n" | Where-Object { $_ -match '(error|warning) [A-Z]+\d+|Failed |\[FAIL\]|Assert\.|Error Message' }
    (($lines | Select-Object -Unique -First $Max) | ForEach-Object { $_.Trim() }) -join ' | '
}

function Invoke-Cli([string[]]$Arguments, [hashtable]$Environment = @{}) {
    Invoke-Captured 'dotnet' (@($cliDll) + $Arguments) $Environment
}

# Parses a --json run: exactly one envelope on stdout, nothing on stderr.
function Read-Envelope([string]$Step, $Run) {
    if ($Run.Err.Trim().Length -gt 0) { Add-Failure $Step "stderr not empty in JSON mode: $($Run.Err.Trim())"; return $null }
    try { $Run.Out | ConvertFrom-Json } catch { Add-Failure $Step "stdout is not one JSON document: $($_.Exception.Message)"; $null }
}

$mode = if ($Quick) { 'quick' } else { 'full' }
Write-Host "== FollowerForge verify ($mode) ==" -ForegroundColor Cyan

# ---- 1. Build -----------------------------------------------------------------------------------
Write-Host '-- build'
$buildOk = $false
if (-not $Quick) {
    $clean = Invoke-Captured 'dotnet' @('clean', $sln, '-c', 'Release', '--nologo', '-v', 'q')
    if ($clean.Exit -ne 0) { Add-Failure 'build' "dotnet clean exited $($clean.Exit)" }
}
$buildArgs = @('build', $sln, '-c', 'Release', '--nologo', '-v', 'q')
if (-not $Quick) { $buildArgs += '-p:TreatWarningsAsErrors=true' }
$build = Invoke-Captured 'dotnet' $buildArgs
$buildLog = $build.Out + $build.Err
$warnings = [regex]::Match($buildLog, '(\d+) Warning\(s\)')
if ($build.Exit -ne 0) {
    $log = Save-Log 'build' $buildLog
    Add-Failure 'build' "exit $($build.Exit): $(Get-Highlights $buildLog) (log: $log)"
} elseif (-not $Quick -and $warnings.Success -and [int]$warnings.Groups[1].Value -gt 0) {
    $log = Save-Log 'build' $buildLog
    Add-Failure 'build' "$($warnings.Groups[1].Value) warning(s): $(Get-Highlights $buildLog) (log: $log)"
} else {
    $buildOk = $true
    Write-Host '  ok'
}

# ---- 2. Tests -----------------------------------------------------------------------------------
if ($buildOk) {
    Write-Host ('-- tests' + $(if ($Quick) { ' (Cli)' } else { '' }))
    $testArgs = @('test', (Join-Path $repo 'src\Tests'), '-c', 'Release', '--no-build', '--nologo')
    if ($Quick) { $testArgs += @('--filter', 'FullyQualifiedName~Cli') }
    $test = Invoke-Captured 'dotnet' $testArgs
    $testLog = $test.Out + $test.Err
    foreach ($m in [regex]::Matches($testLog, 'Failed:\s+(\d+),\s+Passed:\s+(\d+),\s+Skipped:\s+(\d+),\s+Total:\s+(\d+)')) {
        $tests.failed += [int]$m.Groups[1].Value
        $tests.passed += [int]$m.Groups[2].Value
        $tests.skipped += [int]$m.Groups[3].Value
        $tests.total += [int]$m.Groups[4].Value
    }
    if ($test.Exit -ne 0 -or $tests.total -eq 0) {
        $log = Save-Log 'tests' $testLog
        Add-Failure 'tests' "exit $($test.Exit), $($tests.failed) failed of $($tests.total): $(Get-Highlights $testLog) (log: $log)"
    } else {
        Write-Host "  ok: $($tests.passed) passed, $($tests.skipped) skipped"
    }
}

# ---- 3. CLI smoke -------------------------------------------------------------------------------
if ($buildOk) {
    Write-Host '-- cli smoke'
    $before = $failures.Count

    $r = Invoke-Cli @('--help')
    if ($r.Exit -ne 0 -or $r.Out -notmatch 'doctor') { Add-Failure 'cli --help' "exit $($r.Exit); expected 0 and the command list" }

    $caps = $null
    $r = Invoke-Cli @('capabilities', '--json')
    if ($r.Exit -ne 0) { Add-Failure 'cli capabilities' "exit $($r.Exit)" }
    else {
        $caps = Read-Envelope 'cli capabilities' $r
        if ($caps -and (-not $caps.ok -or @($caps.data.commands).Count -lt 20)) { Add-Failure 'cli capabilities' 'envelope not ok or command list short' }
    }

    $r = Invoke-Cli @('schema', 'profile', '--json')
    if ($r.Exit -ne 0) { Add-Failure 'cli schema' "exit $($r.Exit)" }
    else {
        $s = Read-Envelope 'cli schema' $r
        if ($s -and -not $s.data.schema.properties) { Add-Failure 'cli schema' 'profile schema has no properties' }
    }

    # Doctor reports the machine; a machine without the game or a catalogue is a valid answer (4).
    $r = Invoke-Cli @('doctor', '--json')
    if ($r.Exit -ne 0 -and $r.Exit -ne 4) { Add-Failure 'cli doctor' "exit $($r.Exit); expected 0 or 4" }
    else {
        $d = Read-Envelope 'cli doctor' $r
        if ($d -and @($d.data.checks).Count -eq 0) { Add-Failure 'cli doctor' 'no checks in data.checks' }
    }

    # The fast paths must not load the game libraries (cold start stays small).
    $r = Invoke-Cli @('capabilities', '--json') @{ FFORGE_TRACE_ASSEMBLIES = '1' }
    $heavy = ($r.Err -split "`r?`n") | Where-Object { $_ -match 'Mutagen|Sqlite|SQLite|Nifly' }
    if ($heavy) { Add-Failure 'cli cold start' "capabilities loaded: $(($heavy | ForEach-Object { $_.Trim() }) -join ', ')" }

    $tmp = Join-Path ([IO.Path]::GetTempPath()) ('ff-verify-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force $tmp | Out-Null
    try {
        $smokeProfile = Join-Path $tmp 'smoke.json'
        $r = Invoke-Cli @('character', 'new', '--name', 'Smoke Test', '--archetype', 'mage', '--out', $smokeProfile, '--json')
        if ($r.Exit -ne 0 -or -not (Test-Path $smokeProfile)) { Add-Failure 'cli character new' "exit $($r.Exit); $($r.Out)" }
        else {
            $r = Invoke-Cli @('character', 'validate', '--file', $smokeProfile, '--json')
            $v = Read-Envelope 'cli character validate' $r
            if ($r.Exit -ne 0) {
                $why = if ($v -and $v.error) { $v.error.message } else { $r.Out }
                Add-Failure 'cli character validate' "exit $($r.Exit) on a fresh template: $why"
            }
        }
    } finally {
        Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
    }
    if ($failures.Count -eq $before) { Write-Host '  ok' }
}

# ---- 4. Docs ------------------------------------------------------------------------------------
if (-not $Quick) {
    Write-Host '-- docs'
    $before = $failures.Count
    $cliMd = Join-Path $repo 'docs\CLI.md'
    if (-not (Test-Path $cliMd)) { Add-Failure 'docs' 'docs/CLI.md is missing' }
    elseif ($buildOk) {
        $doc = ([IO.File]::ReadAllText($cliMd)) -replace "`r`n", "`n"
        if ($caps) {
            foreach ($c in @($caps.data.commands)) {
                if ($doc.IndexOf('`' + $c.name + '`') -lt 0) { Add-Failure 'docs' "docs/CLI.md does not document '$($c.name)'" }
            }
        }
        $gen = (Invoke-Cli @('help', '--markdown')).Out -replace "`r`n", "`n"
        if ($doc.IndexOf($gen.Trim()) -lt 0) { Add-Failure 'docs' "docs/CLI.md reference is stale: regenerate with 'fforge help --markdown'" }
    }
    $agents = Join-Path $repo 'AGENTS.md'
    $skill = Join-Path $repo 'docs\skill\SKILL.md'
    if (-not (Test-Path $agents)) { Add-Failure 'docs' 'AGENTS.md is missing' }
    elseif ((Get-Item $agents).Length -gt 3072) { Add-Failure 'docs' "AGENTS.md is $((Get-Item $agents).Length) bytes; the budget is 3072" }
    if (-not (Test-Path $skill)) { Add-Failure 'docs' 'docs/skill/SKILL.md is missing' }
    else {
        if ((Get-Item $skill).Length -gt 4096) { Add-Failure 'docs' "SKILL.md is $((Get-Item $skill).Length) bytes; the budget is 4096" }
        $head = [IO.File]::ReadAllText($skill)
        if ($head -notmatch '^---\r?\nname: followerforge\r?\ndescription: .+') { Add-Failure 'docs' 'SKILL.md front matter must start with name: followerforge and a description' }
    }
    if ($failures.Count -eq $before) { Write-Host '  ok' }
}

# ---- 5. Privacy ---------------------------------------------------------------------------------
# Tracked text must not carry a home folder, the login or machine name of whoever runs this, a
# personal e-mail address, an AI model name or a credential. Patterns are generic; nothing personal is written here.
# Per-version folders, should one ever come back, are reported as a count, not failed. The old
# ones were removed from the tree; the tag history-version-folders holds them.
if (-not $Quick) {
    Write-Host '-- privacy'
    $before = $failures.Count
    $history = @(':(glob,exclude)Follower Forge */**', ':(glob,exclude)FollowerForge [0-9]*/**')
    $rules = @(
        @{ name = 'home folder'; args = @('-i', '-E', '-e', '[a-z]:[\\/]+(users|documents and settings)[\\/]+[a-z0-9._ -]*[a-z0-9]') },
        @{ name = 'private key'; args = @('-E', '-e', '-----BEGIN ([A-Z]+ )?PRIVATE KEY-----') },
        @{ name = 'model name'; args = @('-i', '-E', '-e', '(claude-[a-z]+|gpt|gemini|grok|kimi)-[0-9]') },
        @{ name = 'token'; args = @('-E', '-e', '(ghp|gho|ghu|ghs)_[A-Za-z0-9]{36}|github_pat_[A-Za-z0-9_]{40,}|AKIA[0-9A-Z]{16}|xox[abpr]-[A-Za-z0-9-]{10,}|sk-[A-Za-z0-9]{32,}') }
    )
    $names = @($env:USERNAME, $env:COMPUTERNAME) | Where-Object { $_ -and $_.Length -ge 4 }
    if ($names) { $rules += @{ name = 'login or machine name'; args = @('-i', '-w', '-F') + ($names | ForEach-Object { @('-e', $_) }) } }
    # A home folder named for a generic placeholder (<you>, Public, Default, ...) is documentation.
    $placeholder = '(?i)users[\\/]+(<[^>]+>|%[a-z]+%|\$[a-z]+|public|default|example|someone|name|you|user|username|yourname)\b'

    # git grep exits 0 on a match, 1 on none and above 1 when it could not search (bad pattern or
    # pathspec). The last case must fail the gate, or a broken scan would read as clean.
    function Invoke-GitGrep([string]$Rule, [string[]]$GrepArgs) {
        $lines = & git -C $repo grep @GrepArgs 2>&1
        if ($LASTEXITCODE -gt 1) { Add-Failure 'privacy' "scan '$Rule' could not run (git grep exit $LASTEXITCODE): $($lines -join ' ')"; return @() }
        @($lines | ForEach-Object { "$_" })
    }

    $historyHits = 0
    foreach ($rule in $rules) {
        $hits = Invoke-GitGrep $rule.name (@('-I', '-n') + $rule.args + @('--', '.') + $history) | Where-Object { $_ -notmatch $placeholder }
        foreach ($h in @($hits | Select-Object -First 10)) { Add-Failure 'privacy' "$($rule.name): $($h.Substring(0, [Math]::Min(160, $h.Length)))" }
        $old = Invoke-GitGrep $rule.name (@('-I', '-l') + $rule.args + @('--', 'Follower Forge *', 'FollowerForge [0-9]*'))
        $historyHits += @($old).Count
    }
    # E-mail addresses other than GitHub noreply ones (edid:Name@Plugin.esp is not an address).
    $mails = Invoke-GitGrep 'e-mail' (@('-I', '-n', '-o', '-E', '-e', '[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}', '--', '.') + $history) |
        Where-Object { $_ -notmatch '@users\.noreply\.github\.com$|\.(esp|esm|esl)$|@example\.(com|org)$' }
    foreach ($h in @($mails | Select-Object -First 10)) { Add-Failure 'privacy' "e-mail address: $h" }
    if ($historyHits -gt 0) { Write-Host "  note: $historyHits file(s) in the frozen version folders match; history, not failed" -ForegroundColor Yellow }
    if ($failures.Count -eq $before) { Write-Host '  ok' }
}

# ---- Verdict ------------------------------------------------------------------------------------
$ok = $failures.Count -eq 0
Write-Host $(if ($ok) { 'VERIFY PASSED' } else { "VERIFY FAILED ($($failures.Count))" }) -ForegroundColor $(if ($ok) { 'Green' } else { 'Red' })
$verdict = [ordered]@{
    ok = $ok
    mode = $mode
    failures = [object[]]$failures.ToArray()
    tests = $tests
    seconds = [Math]::Round(((Get-Date) - $started).TotalSeconds, 1)
}
if (-not $Quick) { $verdict.privacyHistoryFiles = $historyHits }
$verdict | ConvertTo-Json -Compress -Depth 5
if ($ok) { exit 0 } else { exit 1 }
