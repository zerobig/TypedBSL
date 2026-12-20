using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server.Capabilities;
using OmniSharp.Extensions.LanguageServer.Server;
using TypedBsl.LanguageServer;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

var server = await LanguageServer.From(options =>
{
    options
        .WithInput(Console.OpenStandardInput())
        .WithOutput(Console.OpenStandardOutput())
        .ConfigureLogging(x => x
            .SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Warning)
            .AddLanguageProtocolLogging())
        .WithServices(services =>
        {
            services.AddSingleton<DocumentStore>();
            services.AddSingleton<KnownPlatformNames>();
            services.AddSingleton<AnalysisCache>(sp =>
            {
                var known = sp.GetRequiredService<KnownPlatformNames>();
                return new AnalysisCache(rootName =>
                {
                    if (!known.IsKnownRoot(rootName)) return null;
                    return known.GetNames(rootName);
                });
            });
            services.AddSingleton<ProjectLoader>();
            services.AddSingleton<DiagnosticsHandler>();
            services.AddSingleton<ProjectNavigation>();
            services.AddSingleton<WorkspaceState>();
            services.AddSingleton<TypedBslSettings>();
        })
        // Настройки из initializationOptions (клиент присылает их в initialize).
        .OnInitialize((server, request, _) =>
        {
            server.Services.GetRequiredService<TypedBslSettings>()
                .Apply(request.InitializationOptions);
            return Task.CompletedTask;
        })
        .WithHandler<TextDocumentSyncHandler>()
        .WithHandler<SettingsHandler>()
        .WithHandler<HoverHandler>()
        .WithHandler<CompletionHandler>()
        .WithHandler<FoldingRangeHandler>()
        .WithHandler<SignatureHelpHandler>()
        .WithHandler<SemanticTokensHandler>()
        // Навигация: F12 / Alt+F12 / Shift+F12 / F2 / Ctrl+Shift+O / Ctrl+T / прочее.
        .WithHandler<DefinitionHandler>()
        .WithHandler<DeclarationHandler>()
        .WithHandler<TypeDefinitionHandler>()
        .WithHandler<ReferencesHandler>()
        .WithHandler<DocumentHighlightHandler>()
        .WithHandler<DocumentSymbolHandler>()
        .WithHandler<RenameHandler>()
        .WithHandler<PrepareRenameHandler>()
        .WithHandler<WorkspaceSymbolsHandler>()
        .WithHandler<CallHierarchyHandler>()
        .WithHandler<SelectionRangeHandler>()
        .WithHandler<InlayHintsHandler>()
        .WithHandler<CodeLensHandler>();
});

await server.WaitForExit;
