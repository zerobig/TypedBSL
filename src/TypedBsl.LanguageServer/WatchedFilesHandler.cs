using MediatR;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Workspace;
using TypedBsl.Compiler.Packages;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Изменение файлов на диске вне редактора документов
/// (<c>workspace/didChangeWatchedFiles</c>): клиент следит за
/// <c>**/typedbsl.json</c> (в расширении — <c>synchronize.fileEvents</c>) и за
/// файлами метаданных (<c>*.xml</c>, <c>*.mdo</c> — выгрузка Designer/EDT и
/// вклад проекта, PKG-7h).
///
/// Зачем отдельный канал, если <see cref="ProjectLoader"/> и сам замечает
/// изменение манифеста по штампу (P5-23): штамп срабатывает только на
/// следующем запросе сервера. Манифест — не <c>.tbsl</c>, <c>didSave</c> по нему
/// не приходит, поэтому без этого уведомления правка <c>typedbsl.json</c>
/// (в том числе сохранение в редакторе) не переопубликовывала diagnostics
/// открытых модулей, пока в них что-нибудь не изменишь. Теперь клиент
/// присылает событие — сбрасываем кэш проекта (поднимется
/// <see cref="ProjectLoader.ProjectReloaded"/> → diagnostics всех открытых
/// модулей) и публикуем ошибки загрузки на сам манифест.
///
/// Файлы метаданных — то же самое: правка <c>&lt;Name&gt;</c> объекта в XML
/// меняет типы и состав объектов, а проект об этом не узнаёт (штамп кэша — по
/// манифесту и lock-файлу). Сбрасываем кэш проекта и пересканируем ссылки
/// (<see cref="MetadataReferenceDiagnostics"/>) — переименование объекта делает
/// ссылки на него в других файлах битыми.
/// </summary>
public sealed class WatchedFilesHandler : DidChangeWatchedFilesHandlerBase
{
    private readonly ProjectLoader _loader;
    private readonly DiagnosticsHandler _diagnostics;
    private readonly ProjectNavigation _navigation;
    private readonly WorkspaceState _workspace;
    private readonly KnownPlatformNames _known;
    private readonly MetadataReferenceDiagnostics _references;

    public WatchedFilesHandler(
        ProjectLoader loader, DiagnosticsHandler diagnostics, ProjectNavigation navigation,
        WorkspaceState workspace, KnownPlatformNames known,
        MetadataReferenceDiagnostics references)
    {
        _loader = loader;
        _diagnostics = diagnostics;
        _navigation = navigation;
        _workspace = workspace;
        _known = known;
        _references = references;
    }

    public override Task<Unit> Handle(DidChangeWatchedFilesParams request, CancellationToken token)
    {
        foreach (var change in request.Changes)
        {
            var path = change.Uri.ToUri().LocalPath;
            if (IsMetadataFile(path))
            {
                OnMetadataFileChanged(path);
                continue;
            }

            if (!string.Equals(Path.GetFileName(path), "typedbsl.json",
                    StringComparison.OrdinalIgnoreCase))
                continue;

            // Манифест распакованного пакета (`.typedbsl/packages/…`) — не проект
            // окна: ни в список проектов, ни в диагностики манифеста он не идёт.
            if (PackageLayout.IsInsideCache(path)) continue;

            // Проект появился/исчез в окне: список проектов (Ctrl+T, дерево
            // тестов) должен следовать за диском без перезапуска сервера.
            if (change.Type == FileChangeType.Deleted)
                _workspace.RemoveProject(path);
            else
                _workspace.AddProject(path);

            // Проектный индекс (F12/Shift+F12/Ctrl+T) строится по модулям
            // манифеста — после правки он устарел.
            _navigation.Invalidate();
            _loader.ReloadManifest(path);
            _diagnostics.PublishManifestDiagnosticsFor(path);
        }
        return Unit.Task;
    }

    /// <summary>
    /// XML выгрузки Designer или вклада, <c>.mdo</c> выгрузки EDT: всё, что
    /// меняет метаданные проекта (PKG-7h).
    /// </summary>
    private static bool IsMetadataFile(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".xml", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".mdo", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Файл метаданных изменили на диске: проект перечитывается целиком (метаданные
    /// входят в <see cref="ProjectContext"/>), индекс известных имён сбрасывается
    /// (ключ от содержимого не зависит), а ссылки в XML пересканируются — правка
    /// <c>&lt;Name&gt;</c> объекта делает чужие ссылки на него битыми.
    /// </summary>
    private void OnMetadataFileChanged(string path)
    {
        if (PackageLayout.IsInsideCache(path)) return;

        var uri = new Uri(path);
        _navigation.Invalidate();
        _known.Invalidate(_loader.GetMetadataIndexKey(uri));
        _loader.ReloadMetadata(path);

        var project = _loader.GetProject(uri);
        if (project?.Metadata is null) return;
        _references.RescanProject(project, MetadataRenames.ProjectKey(project));
    }

    protected override DidChangeWatchedFilesRegistrationOptions CreateRegistrationOptions(
        DidChangeWatchedFilesCapability capability, ClientCapabilities clientCapabilities)
        => new()
        {
            Watchers = new Container<OmniSharp.Extensions.LanguageServer.Protocol.Models.FileSystemWatcher>(
                new OmniSharp.Extensions.LanguageServer.Protocol.Models.FileSystemWatcher
                {
                    GlobPattern = new OmniSharp.Extensions.LanguageServer.Protocol.Models.GlobPattern(
                        "**/typedbsl.json"),
                }),
        };
}
