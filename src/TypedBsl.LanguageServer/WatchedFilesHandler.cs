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
/// <c>**/typedbsl.json</c> (в расширении — <c>synchronize.fileEvents</c>).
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
/// </summary>
public sealed class WatchedFilesHandler : DidChangeWatchedFilesHandlerBase
{
    private readonly ProjectLoader _loader;
    private readonly DiagnosticsHandler _diagnostics;
    private readonly ProjectNavigation _navigation;
    private readonly WorkspaceState _workspace;

    public WatchedFilesHandler(
        ProjectLoader loader, DiagnosticsHandler diagnostics, ProjectNavigation navigation,
        WorkspaceState workspace)
    {
        _loader = loader;
        _diagnostics = diagnostics;
        _navigation = navigation;
        _workspace = workspace;
    }

    public override Task<Unit> Handle(DidChangeWatchedFilesParams request, CancellationToken token)
    {
        foreach (var change in request.Changes)
        {
            var path = change.Uri.ToUri().LocalPath;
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
