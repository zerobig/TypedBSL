<#
.SYNOPSIS
    Прогоняет сгенерированный TypedBSL-код в среде OneScript.

.DESCRIPTION
    Собирает TypedBsl.Cli, компилирует проект из tools/onescript/typedbsl.json
    во временный каталог, раскладывает полученные модули как библиотеку
    OneScript (./lib/<Модуль>.os) и запускает smoke.os. Код выхода smoke.os
    становится кодом выхода скрипта.

    Требования: .NET SDK (сборка CLI) и OneScript 2.x (oscript в PATH).

.PARAMETER Configuration
    Конфигурация сборки CLI: Debug (по умолчанию) или Release.

.PARAMETER SkipBuild
    Не пересобирать TypedBsl.Cli — использовать уже собранный.

.PARAMETER Keep
    Не удалять временный каталог после прогона (его путь печатается в конце).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\onescript\run.ps1
#>
[CmdletBinding()]
param(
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
$workDir = Join-Path ([System.IO.Path]::GetTempPath()) ('typedbsl-onescript-' + $PID)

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
        [string[]]$Arguments = @(),
        [string]$WorkingDirectory = ''
    )

    $saved = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        if ($WorkingDirectory -ne '') { Push-Location -LiteralPath $WorkingDirectory }
        try {
            $output = & $FilePath @Arguments 2>&1 | ForEach-Object { "$_" }
            $exitCode = $LASTEXITCODE
        }
        finally {
            if ($WorkingDirectory -ne '') { Pop-Location }
        }
    }
    finally {
        $ErrorActionPreference = $saved
    }

    return [pscustomobject]@{ ExitCode = $exitCode; Output = @($output) }
}

# ── 1. OneScript ────────────────────────────────────────────────────────────

$oscript = Get-Command 'oscript' -ErrorAction SilentlyContinue
if (-not $oscript) {
    Write-Fail 'Не найден oscript (OneScript 2.x). Установите OneScript и добавьте его в PATH: https://oscript.io'
    exit 2
}

# ── 2. Сборка CLI ───────────────────────────────────────────────────────────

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

# ── 3. Временный проект: исходники, манифест, вывод, библиотека ────────────

if (Test-Path -LiteralPath $workDir) {
    Remove-Item -LiteralPath $workDir -Recurse -Force
}
$srcDir = Join-Path $workDir 'src'
$outDir = Join-Path $workDir 'out'
$libDir = Join-Path $workDir 'lib'
New-Item -ItemType Directory -Path $srcDir, $outDir, $libDir | Out-Null

# Манифест в tools/onescript ссылается на примеры через «..». Компилятор считает
# пути модулей относительными от манифеста и переносит их в --out-dir, поэтому
# путь вида «../../examples/...» вывел бы файлы за пределы каталога вывода.
# Во временном проекте исходники копируются рядом с манифестом, а пути в
# манифесте становятся простыми именами файлов.
$manifest = Get-Content -LiteralPath (Join-Path $scriptDir 'typedbsl.json') -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($module in $manifest.modules) {
    $source = Join-Path $scriptDir $module.file
    if (-not (Test-Path -LiteralPath $source)) {
        Write-Fail ('Не найден исходник модуля: ' + $module.file + ' (ожидается ' + $source + ')')
        exit 2
    }
    $fileName = Split-Path -Leaf $source
    $target = Join-Path $srcDir $fileName
    if (Test-Path -LiteralPath $target) {
        Write-Fail ('Два модуля с одинаковым именем файла: ' + $fileName)
        exit 2
    }
    Copy-Item -LiteralPath $source -Destination $target
    $module.file = $fileName
}
$workManifest = Join-Path $srcDir 'typedbsl.json'
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($workManifest, ($manifest | ConvertTo-Json -Depth 6), $utf8NoBom)


# ── 4. Компиляция TypedBSL ──────────────────────────────────────────────────

Write-Host 'Компиляция TypedBSL...'
$compile = Invoke-Native -FilePath 'dotnet' -Arguments @(
    $cliDll, '--project', $workManifest, '--out-dir', $outDir)
if ($compile.ExitCode -ne 0) {
    $compile.Output | ForEach-Object { Write-Host $_ }
    Write-Fail ('Компиляция завершилась с кодом ' + $compile.ExitCode)
    exit $compile.ExitCode
}
$compile.Output | ForEach-Object { Write-Verbose $_ }

# ── 5. Библиотека OneScript: ./lib/<Модуль>.os ──────────────────────────────
#
# #Использовать подключает каталог с .os-модулями (файл .os напрямую OneScript
# не находит), а модули одного каталога видят друг друга по имени — как общие
# модули 1С. Поэтому сгенерированные .bsl копируются в lib под именами .os.

$generated = @(Get-ChildItem -LiteralPath $outDir -Filter '*.bsl' -Recurse -File)
if ($generated.Count -eq 0) {
    Write-Fail 'Компилятор не выдал ни одного модуля.'
    exit 2
}
$seen = @{}
foreach ($file in $generated) {
    $osName = [System.IO.Path]::GetFileNameWithoutExtension($file.Name) + '.os'
    if ($seen.ContainsKey($osName)) {
        Write-Fail ('Два сгенерированных модуля с одинаковым именем: ' + $osName)
        exit 2
    }
    $seen[$osName] = $true
    Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $libDir $osName)
}
Copy-Item -LiteralPath (Join-Path $scriptDir 'smoke.os') -Destination (Join-Path $workDir 'smoke.os')

# ── 6. Прогон проверок ──────────────────────────────────────────────────────

Write-Host ('Модулей в библиотеке: ' + $generated.Count + '. Запуск smoke.os...')
$run = Invoke-Native -FilePath $oscript.Path -Arguments @('smoke.os') -WorkingDirectory $workDir
$run.Output | ForEach-Object { Write-Host $_ }
$exitCode = $run.ExitCode

# ── 7. Уборка ───────────────────────────────────────────────────────────────

if ($Keep) {
    Write-Host ('Временный каталог сохранён: ' + $workDir)
}
else {
    Remove-Item -LiteralPath $workDir -Recurse -Force -ErrorAction SilentlyContinue
}

exit $exitCode

