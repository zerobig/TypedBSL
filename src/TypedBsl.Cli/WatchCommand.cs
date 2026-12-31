using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Packages;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Cli;

/// <summary>
/// P5-47: <c>typedbsl watch [--project &lt;dir|typedbsl.json&gt;] --out-dir &lt;dir&gt;
/// [--strict] [--lint]</c> — dev-loop для выгрузки 1С: следит за
/// <c>typedbsl.json</c>, <c>typedbsl.lock.json</c> и модулями проекта и
/// пересобирает проект при изменении.
///
/// Пересборка — тот же <see cref="ProjectPipeline"/>, что у обычной сборки
/// (диагностики те же), на диск пишутся только модули, у которых изменился
/// сгенерированный BSL — «инкрементально по модулю». Опрос входов — раз в
/// <see cref="IntervalMs"/>: несколько сохранений подряд попадают в один проход
/// (окно debounce), а пересборка без изменений молчит.
///
/// Выход — Ctrl+C (штатное завершение процесса).
/// </summary>
public static class WatchCommand
{
    /// <summary>Интервал опроса входов, мс (окно debounce).</summary>
    public const int IntervalMs = 250;

    public static int Execute(ParsedArgs parsed, TextWriter stdout, TextWriter stderr)
    {
        if (Validate(parsed) is { } error)
        {
            stderr.WriteLine(error);
            return 2;
        }

        var manifestPath = ResolveManifestPath(parsed.ProjectPath!);
        if (!File.Exists(manifestPath))
        {
            stderr.WriteLine($"Ошибка: манифест не найден: {manifestPath}");
            return 2;
        }

        var session = new WatchSession(
            manifestPath, parsed.OutputDir!, parsed.Strict, parsed.Lint, stdout, stderr,
            parsed.NoSourceMap);
        stdout.WriteLine($"Слежу за {manifestPath} → {parsed.OutputDir} (выход — Ctrl+C).");
        session.Tick();
        while (true)
        {
            Thread.Sleep(IntervalMs);
            session.Tick();
        }
    }

    /// <summary>Проверка сочетания аргументов; текст ошибки или <c>null</c>.</summary>
    public static string? Validate(ParsedArgs parsed)
    {
        if (parsed.SourcePath is not null || parsed.OutputPath is not null
            || parsed.GenExternInput is not null || parsed.Init
            || parsed.ShowTree || parsed.ShowTokens || parsed.DiagnosticsOnly)
        {
            return "Ошибка: `typedbsl watch` не сочетается с исходным файлом, --out, --init, " +
                   "--gen-extern, --tree, --tokens и --diagnostics-only. " +
                   "Проект задаётся через --project <dir|typedbsl.json>, вывод — --out-dir <dir>.";
        }
        if (parsed.ProjectPath is null)
            return "Ошибка: `typedbsl watch` требует --project <dir|typedbsl.json>.";
        if (parsed.OutputDir is null)
            return "Ошибка: `typedbsl watch` требует --out-dir <dir> (куда писать .bsl).";
        return null;
    }

    /// <summary>Путь к манифесту: каталог → <c>typedbsl.json</c> в нём; иначе — как задан.</summary>
    public static string ResolveManifestPath(string projectPath)
    {
        var full = Path.GetFullPath(projectPath);
        return Directory.Exists(full) ? Path.Combine(full, "typedbsl.json") : full;
    }
}

/// <summary>
/// Состояние watch-сессии: штампы входов (манифест, lock, файлы модулей) и что
/// уже записано в <c>--out-dir</c>. Один <see cref="Tick"/> — одна проверка
/// «изменилось ли что-нибудь» и, если да, пересборка проекта.
///
/// Метод детерминированный и без таймеров — его же гоняют тесты: сохранили
/// файл → <see cref="Tick"/> пересобрал; ничего не менялось → <see cref="Tick"/>
/// ничего не делает и ничего не печатает.
/// </summary>
public sealed class WatchSession
{
    private readonly string _manifestPath;
    private readonly string _outDir;
    private readonly bool _strict;
    private readonly bool _lint;
    private readonly bool _noSourceMap;
    private readonly TextWriter _stdout;
    private readonly TextWriter _stderr;
    private Dictionary<string, string> _stamps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _written = new(StringComparer.OrdinalIgnoreCase);

    public WatchSession(
        string manifestPath, string outDir, bool strict, bool lint,
        TextWriter stdout, TextWriter stderr, bool noSourceMap = false)
    {
        _manifestPath = Path.GetFullPath(manifestPath);
        _outDir = Path.GetFullPath(outDir);
        _strict = strict;
        _lint = lint;
        _noSourceMap = noSourceMap;
        _stdout = stdout;
        _stderr = stderr;
    }

    /// <summary>
    /// Одна проверка. Входы не менялись — <c>0</c> (ничего не делаем и не
    /// печатаем). Менялись — пересборка проекта: <c>0</c> при успехе
    /// (на диск — только изменившиеся модули), <c>1</c> при ошибках сборки
    /// (диагностики в stderr, файлы не трогаем).
    /// </summary>
    public int Tick()
    {
        var stamps = CollectStamps();
        if (SameStamps(_stamps, stamps)) return 0;
        _stamps = stamps;
        return Rebuild();
    }

    /// <summary>Штампы входов: манифест, lock (если есть) и файлы модулей манифеста.</summary>
    private Dictionary<string, string> CollectStamps()
    {
        var stamps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        AddStamp(stamps, _manifestPath);

        var dir = Path.GetDirectoryName(_manifestPath)!;
        AddStamp(stamps, Path.Combine(dir, PackageLayout.LockFileName));

        try
        {
            var manifest = ProjectManifest.Load(_manifestPath);
            foreach (var m in manifest.Modules)
            {
                if (string.IsNullOrWhiteSpace(m.File)) continue;
                var path = Path.Combine(dir, m.File.Replace('/', Path.DirectorySeparatorChar));
                AddStamp(stamps, path);
            }
        }
        catch
        {
            // Битый манифест: в штампе он сам — пересборка покажет ошибку.
        }
        return stamps;
    }

    private static void AddStamp(Dictionary<string, string> stamps, string path)
    {
        try
        {
            var info = new FileInfo(path);
            stamps[path] = info.Exists ? $"{info.LastWriteTimeUtc.Ticks}:{info.Length}" : "absent";
        }
        catch
        {
            stamps[path] = "unknown";
        }
    }

    private static bool SameStamps(Dictionary<string, string> a, Dictionary<string, string> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (key, value) in a)
        {
            if (!b.TryGetValue(key, out var other) || other != value) return false;
        }
        return true;
    }

    /// <summary>
    /// Пересборка проекта тем же <see cref="ProjectPipeline"/>, что у обычной
    /// сборки. Диагностики — в stderr; при ошибках файлы не трогаем. Успех —
    /// пишем только модули с изменившимся BSL; нечего писать — молчим.
    /// </summary>
    private int Rebuild()
    {
        ProjectPipelineResult result;
        try
        {
            result = new ProjectPipeline().Run(_manifestPath, isStrict: _strict, lint: _lint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException or ArgumentException)
        {
            _stderr.WriteLine($"Ошибка: не удалось собрать проект: {ex.Message}");
            return 1;
        }

        foreach (var d in result.Diagnostics)
            _stderr.WriteLine(CliFormat.DiagnosticLine(d));

        if (result.HasErrors)
        {
            var errors = result.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);
            _stderr.WriteLine($"Сборка не удалась: ошибок {errors} — файлы не обновлены.");
            return 1;
        }

        Directory.CreateDirectory(_outDir);
        var changed = 0;
        foreach (var m in result.Modules)
        {
            if (_written.TryGetValue(m.RelativePath, out var previous) && previous == m.Code)
                continue;

            // P4-29: путь модуля нормализуется и удерживается внутри --out-dir.
            var path = OutputPaths.Resolve(_outDir, m.RelativePath);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, m.Code);
            _written[m.RelativePath] = m.Code;
            changed++;
            _stderr.WriteLine($"Сгенерирован: {path}");

            // P5-2: карта строк рядом с .bsl.
            if (!_noSourceMap)
                SourceMapWriter.Write(path, m.Map, m.SourcePath, m.RelativePath);
        }

        // BSL не изменился — тишина: пересборка была, выводить нечего.
        if (changed > 0) _stdout.WriteLine($"Готово: обновлено модулей — {changed}.");
        return 0;
    }
}

