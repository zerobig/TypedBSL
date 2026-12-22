using MediatR;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Workspace;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Настройки от клиента во время работы: <c>workspace/didChangeConfiguration</c>
/// (<c>{ "settings": { "typedbsl": { "inlayHints": { "variableTypes": true } } } }</c>).
/// Начальные значения приходят в <c>initialize</c> → <c>initializationOptions</c>
/// (см. <c>Program.cs</c>).
/// </summary>
public sealed class SettingsHandler : DidChangeConfigurationHandlerBase
{
    private readonly TypedBslSettings _settings;
    private readonly ProjectLoader _loader;

    public SettingsHandler(TypedBslSettings settings, ProjectLoader loader)
    {
        _settings = settings;
        _loader = loader;
    }

    public override Task<Unit> Handle(DidChangeConfigurationParams request, CancellationToken token)
    {
        _settings.Apply(request.Settings);
        // `typedbsl.strict` зашит в ProjectContext: загрузчик сбрасывает кэш
        // проектов, а поднятое ProjectReloaded инвалидирует анализ и diagnostics.
        _loader.SetStrict(_settings.Strict);
        return Unit.Task;
    }
}
