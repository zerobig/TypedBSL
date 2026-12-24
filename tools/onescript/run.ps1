<#
.SYNOPSIS
    Прогоняет сгенерированный TypedBSL-код в среде OneScript.

.DESCRIPTION
    Собирает TypedBsl.Cli и запускает `typedbsl test`: компилятор компилирует
    проект из манифеста (по умолчанию examples/tests/typedbsl.json — тесты
    примеров из examples/src), раскладывает сгенерированные модули как
    библиотеку OneScript (./lib/<Модуль>.os) и прогоняет сценарии из поля tests
    манифеста (общий лаунчер tools/onescript/smoke.os). Код выхода сценария
    становится кодом выхода скрипта: 0 — все проверки прошли, 1 — есть провалы,
    2 — ошибка запуска, 3 — ошибка компиляции.

    Требования: .NET SDK (сборка CLI) и OneScript 2.x (oscript в PATH).

.PARAMETER Project
    Каталог проекта или файл typedbsl.json. По умолчанию — examples/tests
    (тесты примеров из examples/src).

.PARAMETER Configuration
    Конфигурация сборки CLI: Debug (по умолчанию) или Release.

.PARAMETER SkipBuild
    Не пересобирать TypedBsl.Cli — использовать уже собранный.

.PARAMETER Keep
    Не удалять временный каталог прогона (его путь печатается в конце).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\onescript\run.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\onescript\run.ps1 -Project examples\tests\typedbsl.json -SkipBuild
#>
[CmdletBinding()]
param(
    [string]$Project = '',

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [switch]$SkipBuild,

    [switch]$Keep
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$scriptDir = $PSScriptRoot
$repoRoot = (Resolve-Path -LiteralPath (Join-Path $scriptDir '..\..')).Path
$cliProject = Join-Path $repoRoot 'src\TypedBsl.Cli\TypedBsl.Cli.csproj'
$cliDll = Join-Path $repoRoot ('src\TypedBsl.Cli\bin\' + $Configuration + '\net8.0\TypedBsl.Cli.dll')

# Проект по умолчанию — тесты примеров; свой проект задаётся через -Project.
$projectArg = if ([string]::IsNullOrWhiteSpace($Project)) {
    Join-Path $repoRoot 'examples\tests'
}
else {
    $Project
}

function Write-Fail {
    param([Parameter(Mandatory = $true)][string]$Message)
    [Console]::Error.WriteLine($Message)
}

# Запуск внешней программы с перехватом вывода и кода возврата.
# В Windows PowerShell 5.1 вывод в stderr при ErrorActionPreference=Stop
# становится завершающей ошибкой, поэтому внутри вызова режим смягчается,
# а код возврата проверяется вручную.
function Invoke-Native {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [string[]]$Arguments = @()
    )

    $saved = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & $FilePath @Arguments 2>&1 | ForEach-Object { "$_" }
        $exitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $saved
    }

    return [pscustomobject]@{ ExitCode = $exitCode; Output = @($output) }
}

# ── 1. Сборка CLI ────────────────────────────────────────────────────────────

if (-not $SkipBuild) {
    Write-Host 'Сборка TypedBsl.Cli...'
    $build = Invoke-Native -FilePath 'dotnet' -Arguments @(
        'build', $cliProject, '-c', $Configuration, '--nologo', '-v', 'minimal')
    if ($build.ExitCode -ne 0) {
        $build.Output | ForEach-Object { Write-Host $_ }
        Write-Fail ('Сборка TypedBsl.Cli завершилась с кодом ' + $build.ExitCode)
        exit $build.ExitCode
    }
}

if (-not (Test-Path -LiteralPath $cliDll)) {
    Write-Fail ('Не найден ' + $cliDll + '. Запустите run.ps1 без -SkipBuild.')
    exit 2
}

# ── 2. Прогон: компиляция проекта + запуск сценариев в OneScript ────────────
#
# Всю раскладку (lib/<Модуль>.os, плоские сценарии, поиск oscript) делает
# команда `typedbsl test` — см. src/TypedBsl.Cli/TestCommand.cs.

Write-Host 'Прогон тестов OneScript...'
$testArgs = @($cliDll, 'test', '--project', $projectArg)
if ($Keep) { $testArgs += '--keep' }

$run = Invoke-Native -FilePath 'dotnet' -Arguments $testArgs
$run.Output | ForEach-Object { Write-Host $_ }

exit $run.ExitCode
