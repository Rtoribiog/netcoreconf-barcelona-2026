<#
.SYNOPSIS
    Builds and runs all four demos against the Azure resources in their local settings.
.DESCRIPTION
    Run provision-azure.ps1 first, or fill in each demo's configuration template.
    Live calls consume Azure OpenAI tokens. Logs and reports are written under code\output.
    A nonzero exit code from any demo fails this script, but the other demos still run.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_AIEVAL_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$codeRoot = Split-Path -Parent $PSScriptRoot
$outputRoot = Join-Path $codeRoot 'output\verification'

foreach ($relativePath in 'Telemetry\.env', 'Monitoring\hostsettings.json', 'Evaluation\Abyx.AI.EvaluationTests\testsettings.json', 'AgentEvalDemo\.env') {
    if (-not (Test-Path -LiteralPath (Join-Path $codeRoot $relativePath))) {
        throw "Missing configuration: $relativePath. Run infra\provision-azure.ps1 or fill in the template first."
    }
}

New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null
& dotnet build (Join-Path $codeRoot 'NetCoreConf2026.sln') --no-restore --nologo --verbosity minimal
if ($LASTEXITCODE -ne 0) { throw "The solution build failed (exit $LASTEXITCODE)." }

$demos = @(
    @{ Name = 'Telemetry'; Directory = 'Telemetry'; Arguments = @('run', '--no-build') },
    @{ Name = 'Monitoring'; Directory = 'Monitoring'; Arguments = @('run', '--no-build') },
    @{
        Name = 'Evaluation'; Directory = 'Evaluation\Abyx.AI.EvaluationTests'
        Arguments = @('test', '--no-build', '--logger', 'trx;LogFileName=evaluation.trx', '--results-directory', $outputRoot)
    },
    @{
        Name = 'AgentEval'; Directory = 'AgentEvalDemo'
        Arguments = @('run', '--no-build', '--', '--all', '--output', (Join-Path $codeRoot 'output\agenteval'))
    }
)

$startedAt = [DateTime]::UtcNow
$results = foreach ($demo in $demos) {
    Write-Host "`n== $($demo.Name)" -ForegroundColor Cyan
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $log = Join-Path $outputRoot "$($demo.Name).log"
    Push-Location (Join-Path $codeRoot $demo.Directory)
    try {
        $arguments = $demo.Arguments
        # Capture native stderr on Windows PowerShell 5.1; the exit code below decides success.
        $ErrorActionPreference = 'Continue'
        & dotnet @arguments 2>&1 | ForEach-Object { $_.ToString() } | Tee-Object -Variable runOutput | Out-Host
        $exitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = 'Stop'
        Pop-Location
        $timer.Stop()
    }
    $runOutput | Set-Content -LiteralPath $log -Encoding UTF8
    [pscustomobject]@{
        Demo = $demo.Name
        ExitCode = $exitCode
        Passed = $exitCode -eq 0
        Seconds = [math]::Round($timer.Elapsed.TotalSeconds, 1)
        Log = $log
    }
}

@{
    StartedAtUtc = $startedAt.ToString('o')
    FinishedAtUtc = [DateTime]::UtcNow.ToString('o')
    Results = @($results)
} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $outputRoot 'summary.json') -Encoding UTF8
$results | Format-Table Demo, Passed, ExitCode, Seconds

$failed = @($results | Where-Object { -not $_.Passed })
if ($failed.Count -gt 0) {
    throw "Demos failed: $($failed.Demo -join ', '). See the logs in $outputRoot."
}
Write-Host "All four demos passed. Reports: $outputRoot" -ForegroundColor Green
