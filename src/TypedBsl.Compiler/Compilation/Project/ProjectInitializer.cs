using TypedBsl.Compiler.Packages;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>Результат <see cref="ProjectInitializer.Initialize"/>.</summary>
/// <param name="Manifest">Манифест после merge (то же содержимое, что записано в файл).</param>
/// <param name="Added">Добавленные записи (в порядке сканирования).</param>
/// <param name="Warnings">Неблокирующие предупреждения (конфликт имён модулей).</param>
/// <param name="Created"><c>true</c> — манифеста не было и он создан с нуля.</param>
public sealed record ManifestInitResult(
    ProjectManifest Manifest,
    IReadOnlyList<ModuleEntry> Added,
    IReadOnlyList<string> Warnings,
    bool Created);

/// <summary>
/// Инициализация манифеста проекта (<c>typedbsl --init</c>): скан каталога на
/// <c>*.tbsl</c>/<c>*.d.tbsl</c> и дополнение <c>typedbsl.json</c> недостающими
/// записями. Существующие записи не изменяются (merge по <c>file</c>) — повторный
/// запуск идемпотентен, как <see cref="ProjectManifest.RegisterExternalDeclaration"/>.
///
/// Поля новой записи:
///   file      — путь относительно каталога манифеста (POSIX-разделители);
///   name      — control comment <c>--module-name=</c>, иначе имя файла
///               (<c>X.tbsl</c> → <c>X</c>, <c>X.d.tbsl</c> → <c>X</c>);
///   kind      — control comment <c>--module-type=</c>; если его нет — не пишется
///               (действует дефолт загрузчика: server);
///   external  — <c>true</c> для <c>.d.tbsl</c> (в BSL не эмитится).
/// </summary>
public static class ProjectInitializer
{
    /// <summary>Каталоги, которые не сканируются (вывод сборки и зависимости).</summary>
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "generated", "node_modules",
    };

    /// <summary>
    /// Создаёт <c>typedbsl.json</c> (если его нет) или дополняет существующий
    /// записями о найденных модулях, и сохраняет файл, если он изменился.
    /// </summary>
    /// <exception cref="System.Text.Json.JsonException">Существующий манифест — не JSON.</exception>
    public static ManifestInitResult Initialize(string manifestPath)
    {
        var fullPath = Path.GetFullPath(manifestPath);
        var rootDirectory = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(rootDirectory);

        var existed = File.Exists(fullPath);
        var manifest = existed ? ProjectManifest.Load(fullPath) : new ProjectManifest();
        var added = new List<ModuleEntry>();
        var warnings = new List<string>();

        foreach (var relative in DiscoverSourceFiles(rootDirectory))
        {
            if (manifest.ContainsFile(relative)) continue;

            var sourceText = File.ReadAllText(Path.Combine(rootDirectory, relative));
            var entry = BuildEntry(relative, sourceText);

            var conflict = manifest.Modules.FirstOrDefault(
                m => string.Equals(m.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
            if (conflict is not null)
            {
                // Номер записи (с 1) — чтобы в манифесте можно было найти
                // конфликтующую запись, не сверяя пути глазами.
                var conflictIndex = manifest.Modules.IndexOf(conflict) + 1;
                warnings.Add(
                    $"Имя модуля '{entry.Name}' из '{relative}' уже занято " +
                    $"'{conflict.File}' (запись манифеста №{conflictIndex}) — запись пропущена. " +
                    "Переименуйте модуль (имя файла или control comment) и повторите --init.");
                continue;
            }

            manifest.Modules.Add(entry);
            added.Add(entry);
        }

        if (!existed || added.Count > 0)
            manifest.Save(fullPath);

        EnsureGitIgnore(rootDirectory);

        return new ManifestInitResult(manifest, added, warnings, Created: !existed);
    }

    /// <summary>
    /// Дописывает в <c>.gitignore</c> каталог кэша пакетов (<c>.typedbsl/</c>):
    /// распакованные пакеты в репозиторий не коммитятся — установку повторяет
    /// <c>typedbsl package install</c> по <c>typedbsl.lock.json</c>. Идемпотентно:
    /// если запись уже есть (в любой форме — <c>.typedbsl</c>, <c>.typedbsl/</c>),
    /// файл не трогается; нет <c>.gitignore</c> — он создаётся.
    /// </summary>
    private static void EnsureGitIgnore(string rootDirectory)
    {
        var path = Path.Combine(rootDirectory, ".gitignore");
        var entry = PackageLayout.CacheDirectoryName + "/";

        if (File.Exists(path))
        {
            var lines = File.ReadAllLines(path);
            if (lines.Any(l => l.Trim().TrimEnd('/').Equals(
                    PackageLayout.CacheDirectoryName, StringComparison.OrdinalIgnoreCase)))
                return;

            var text = File.ReadAllText(path);
            var separator = text.Length == 0 || text.EndsWith('\n')
                ? string.Empty
                : Environment.NewLine;
            File.AppendAllText(path, separator + entry + Environment.NewLine);
            return;
        }

        File.WriteAllText(path,
            "# TypedBSL: кэш установленных пакетов (typedbsl package install)" +
            Environment.NewLine + entry + Environment.NewLine);
    }

    /// <summary>
    /// Находит <c>*.tbsl</c> (включая <c>*.d.tbsl</c>) под каталогом проекта.
    /// Возвращает пути относительно <paramref name="rootDirectory"/> в POSIX-виде,
    /// отсортированные (детерминированный порядок записей).
    /// Пропускаются <c>bin</c>, <c>obj</c>, <c>generated</c>, <c>node_modules</c>
    /// и каталоги, начинающиеся с точки (<c>.git</c>, <c>.vs</c>, <c>.vscode</c>,
    /// <c>.typedbsl</c> — кэш пакетов).
    /// Каталог со своим <c>typedbsl.json</c> — вложенный проект: его файлы
    /// принадлежат ему (проект файла определяется ближайшим манифестом вверх по
    /// дереву, как <c>tsconfig.json</c>), в родительский манифест не попадают.
    /// </summary>
    public static IReadOnlyList<string> DiscoverSourceFiles(string rootDirectory)
    {
        var root = Path.GetFullPath(rootDirectory);
        var result = new List<string>();
        Walk(root);
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;

        void Walk(string dir)
        {
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                if (!file.EndsWith(".tbsl", StringComparison.OrdinalIgnoreCase)) continue;
                result.Add(Path.GetRelativePath(root, file).Replace('\\', '/'));
            }

            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith(".", StringComparison.Ordinal)) continue;
                if (SkippedDirectories.Contains(name)) continue;
                // Вложенный проект (свой манифест) владеет своими файлами.
                if (File.Exists(Path.Combine(sub, "typedbsl.json"))) continue;
                Walk(sub);
            }
        }
    }

    /// <summary>
    /// Запись манифеста для файла: имя и kind — из control comment, иначе из имени
    /// файла (kind без control comment не пишется). <paramref name="sourceText"/>
    /// может быть <c>null</c> — тогда control comment не читается.
    /// </summary>
    public static ModuleEntry BuildEntry(string relativeFile, string? sourceText)
    {
        var file = relativeFile.Replace('\\', '/');
        var external = IsDeclarationFile(file);
        var comment = sourceText is null ? null : ControlCommentParser.Parse(sourceText);

        return new ModuleEntry
        {
            File = file,
            Name = comment?.ModuleName ?? InferModuleName(file),
            // Без явного --module-type kind не пишем: пусть действует дефолт
            // загрузчика (server), иначе значение «застынет» в манифесте.
            Kind = external ? null : comment?.ModuleKind?.ToKindName(),
            External = external,
        };
    }

    /// <summary><c>.d.tbsl</c> — внешняя декларация (только для анализа, не эмитится).</summary>
    public static bool IsDeclarationFile(string file)
        => file.EndsWith(".d.tbsl", StringComparison.OrdinalIgnoreCase);

    /// <summary>Имя модуля из имени файла: <c>X.tbsl</c> → <c>X</c>, <c>X.d.tbsl</c> → <c>X</c>.</summary>
    public static string InferModuleName(string file)
    {
        var fileName = Path.GetFileName(file.Replace('\\', '/'));
        if (IsDeclarationFile(fileName))
            return fileName[..^".d.tbsl".Length];
        return Path.GetFileNameWithoutExtension(fileName);
    }
}
