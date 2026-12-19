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
        })
        .WithHandler<TextDocumentSyncHandler>()
        .WithHandler<HoverHandler>()
        .WithHandler<CompletionHandler>()
        .WithHandler<FoldingRangeHandler>()
        .WithHandler<SignatureHelpHandler>()
        .WithHandler<SemanticTokensHandler>();
});

await server.WaitForExit;
