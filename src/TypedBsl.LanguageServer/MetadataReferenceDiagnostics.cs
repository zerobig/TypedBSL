using System.Collections.Concurrent;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Metadata;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;
using LspSeverity = OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Ссылки на объекты метаданных в XML (PKG-7h): диагностика «объекта нет» и
/// данные для быстрой правки «Обновить ссылки».
///
/// Зачем: в выгрузке Designer тип реквизита записан по имени
/// (<c>cfg:CatalogRef.Номенклатура</c>). Пользователь правит <c>&lt;Name&gt;</c>
/// объекта руками — ссылки на него в других файлах становятся битыми, а
/// компилятор об этом молчит (тип просто остаётся необогащённым). Здесь такие
/// ссылки находятся и подсвечиваются в самих XML.
///
/// Скан — по проекту целиком, а не по изменённому файлу: переименование в одном
/// файле ломает ссылки в других, а событие приходит только про изменённый.
/// Ссылки файла кэшируются по штампу (mtime + размер): не изменился — не
/// перечитываем, но «битость» пересчитываем по свежему индексу метаданных.
/// </summary>
public sealed class MetadataReferenceDiagnostics
{
    /// <summary>Ссылки файла и его штамп на момент чтения.</summary>
    private sealed record Scan(
        string File,
        string ProjectKey,
        IReadOnlyList<MetadataReference> References,
        IReadOnlyList<MetadataReference> Broken,
        DateTime WrittenUtc,
        long Length);

    private readonly MetadataRenames _renames;
    private readonly ILanguageServerFacade? _server;

    private readonly ConcurrentDictionary<string, Scan> _scans = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Файл → сигнатура последнего опубликованного набора диагностик.</summary>
    private readonly ConcurrentDictionary<string, string> _reported = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="server">
    /// <c>null</c> — диагностики не публикуются (юнит-тесты): кэш сканов при этом
    /// работает, им пользуется быстрая правка.
    /// </param>
    public MetadataReferenceDiagnostics(
        MetadataRenames renames, ILanguageServerFacade? server = null)
    {
        _renames = renames;
        _server = server;
    }

    /// <summary>
    /// Пересканировать XML метаданных проекта и опубликовать диагностики по битым
    /// ссылкам. Вызывается при изменении файлов метаданных на диске
    /// (<see cref="WatchedFilesHandler"/>).
    /// </summary>
    public void RescanProject(ProjectContext project, string projectKey)
    {
        if (project.Metadata is not { } index) return;

        foreach (var file in MetadataFiles(project))
            ScanFile(Path.GetFullPath(file), projectKey, index);
    }

    /// <summary>
    /// Битые ссылки файла. Файл ещё не сканировали (или он изменился) — читаем и
    /// проверяем сейчас, заодно публикуя диагностики: XML-документы сервер не
    /// открывает (<c>didOpen</c> приходит только по <c>.tbsl</c>), поэтому
    /// ленивый скан — единственный шанс показать их до первого изменения файла.
    /// </summary>
    public IReadOnlyList<MetadataReference> BrokenIn(
        string filePath, MetadataIndex index, string projectKey)
        => ScanFile(Path.GetFullPath(filePath), projectKey, index).Broken;

    /// <summary>
    /// Файлы проекта, где встречается ссылка на объект: по ним строится
    /// <c>WorkspaceEdit</c> массовой замены.
    /// </summary>
    public IReadOnlyList<string> FilesWith(string projectKey, string kind, string name)
        => _scans.Values
            .Where(s => string.Equals(s.ProjectKey, projectKey, StringComparison.OrdinalIgnoreCase)
                && s.References.Any(r => string.Equals(r.Kind, kind, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)))
            .Select(s => s.File)
            .ToList();

    /// <summary>
    /// Диагностика на битую ссылку. Известно новое имя (объект переименован,
    /// <c>uuid</c> совпал) — сообщение подсказывает, куда он переехал.
    /// </summary>
    public static LspDiagnostic ToDiagnostic(MetadataReference reference, string? renamedTo)
    {
        var title = MetadataKind.ByKind(reference.Kind)?.Title ?? reference.Kind;
        var message = renamedTo is null
            ? $"Ссылка на отсутствующий объект метаданных: «{title}.{reference.Name}» " +
              $"({reference.Text}). Объект переименован или удалён?"
            : $"Объект метаданных переименован: «{title}.{reference.Name}» → " +
              $"«{title}.{renamedTo}» ({reference.Text}). Обновите ссылки — быстрое исправление.";

        return new LspDiagnostic
        {
            Range = new LspRange(
                new Position(reference.Line, reference.Column),
                new Position(reference.Line, reference.Column + reference.Length)),
            Severity = LspSeverity.Error,
            Code = new DiagnosticCode(DiagnosticCodes.MetadataReferenceNotFound),
            CodeDescription = new CodeDescription
            {
                Href = new Uri(DiagnosticCodes.DocumentationUrlFor(DiagnosticCodes.MetadataReferenceNotFound)),
            },
            Source = "typedbsl",
            Message = message,
        };
    }

    /// <summary>
    /// Публиковать ли набор по файлу: <c>true</c> — набор отличается от
    /// последнего опубликованного (или файл был с ошибками, а теперь чист —
    /// тогда публикуется пустой список, гасящий прежние).
    /// </summary>
    public static bool ShouldPublish(
        ConcurrentDictionary<string, string> reported, string file, string signature)
    {
        if (signature.Length == 0) return reported.TryRemove(file, out _);
        if (reported.TryGetValue(file, out var previous) && previous == signature) return false;
        reported[file] = signature;
        return true;
    }

    /// <summary>
    /// XML метаданных проекта: вклады (<c>provides.metadata</c>) и папки видов
    /// выгрузки. Только верхний уровень папок видов — формы и прочее внутри
    /// <c>Catalogs/&lt;Имя&gt;/</c> объектами метаданных не являются.
    /// </summary>
    private static IEnumerable<string> MetadataFiles(ProjectContext project)
    {
        foreach (var contribution in project.MetadataContributions)
            foreach (var file in XmlFiles(contribution.Directory))
                yield return file;

        if (project.MetadataDirectory is not { } directory) yield break;
        foreach (var kind in MetadataKind.All)
            foreach (var file in XmlFiles(Path.Combine(directory, kind.Folder)))
                yield return file;
    }

    private static IEnumerable<string> XmlFiles(string directory)
    {
        if (!Directory.Exists(directory)) yield break;
        string[] files;
        try
        {
            files = Directory.GetFiles(directory, "*.xml");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }
        foreach (var file in files) yield return file;
    }

    private Scan ScanFile(string file, string projectKey, MetadataIndex index)
    {
        var (writtenUtc, length) = Stamp(file);

        if (_scans.TryGetValue(file, out var cached)
            && cached.WrittenUtc == writtenUtc && cached.Length == length
            && string.Equals(cached.ProjectKey, projectKey, StringComparison.OrdinalIgnoreCase))
        {
            // Файл не менялся: ссылки те же, но битыми они могли стать из-за
            // переименования в другом файле — пересчитываем по свежему индексу.
            var rescanned = cached with { Broken = Broken(cached.References, index) };
            _scans[file] = rescanned;
            Publish(file, projectKey, rescanned);
            return rescanned;
        }

        string xml;
        try
        {
            xml = File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var empty = new Scan(file, projectKey, Array.Empty<MetadataReference>(),
                Array.Empty<MetadataReference>(), writtenUtc, length);
            _scans[file] = empty;
            return empty;
        }

        var references = MetadataReferences.Find(xml);
        var scan = new Scan(file, projectKey, references, Broken(references, index), writtenUtc, length);
        _scans[file] = scan;
        Publish(file, projectKey, scan);
        return scan;
    }

    private static IReadOnlyList<MetadataReference> Broken(
        IReadOnlyList<MetadataReference> references, MetadataIndex index)
        => references.Where(r => !index.HasEntity(r.Kind, r.Name)).ToList();

    private void Publish(string file, string projectKey, Scan scan)
    {
        var diagnostics = scan.Broken
            .Select(r => ToDiagnostic(r, _renames.RenamedTo(projectKey, r.Kind, r.Name)))
            .ToList();
        var signature = string.Join("\n",
            diagnostics.Select(d => $"{d.Range.Start.Line}:{d.Range.Start.Character}:{d.Message}"));
        if (!ShouldPublish(_reported, file, signature)) return;

        _server?.TextDocument.PublishDiagnostics(new PublishDiagnosticsParams
        {
            Uri = DocumentUri.From(new Uri(file)),
            Diagnostics = diagnostics,
        });
    }

    private static (DateTime WrittenUtc, long Length) Stamp(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : (DateTime.MinValue, -1);
        }
        catch
        {
            return (DateTime.MinValue, -1);
        }
    }
}
