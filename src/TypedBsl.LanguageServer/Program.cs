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
                var settings = sp.GetRequiredService<TypedBslSettings>();
                return new AnalysisCache(
                    (metadataRoot, rootName) =>
                    {
                        // Имена — только из индекса проекта файла: в рабочей
                        // области может быть несколько typedbsl.json.
                        if (metadataRoot is null) return null;
                        if (!known.IsKnownRoot(rootName)) return null;
                        return known.GetNames(metadataRoot, rootName);
                    },
                    strict: () => settings.Strict);
            });
            services.AddSingleton<ProjectLoader>();
            services.AddSingleton<DiagnosticsHandler>();
            services.AddSingleton<ProjectNavigation>();
            services.AddSingleton<WorkspaceState>();
            // Память имён объектов метаданных по uuid (PKG-7h): по ней видно,
            // что объект переименован, а не удалён и создан заново.
            services.AddSingleton<MetadataRenames>();
            // Ссылки на объекты метаданных в XML: диагностика «объекта нет» и
            // данные для быстрой правки «Обновить ссылки».
            services.AddSingleton<MetadataReferenceDiagnostics>();
            services.AddSingleton<TypedBslSettings>();
        })
        // Настройки из initializationOptions (клиент присылает их в initialize).
        .OnInitialize((server, request, _) =>
        {
            var settings = server.Services.GetRequiredService<TypedBslSettings>();
            settings.Apply(request.InitializationOptions);
            // Проекты окна (все typedbsl.json папок workspace) — для Ctrl+T и
            // дерева тестов; дальше список пополняют didOpen и watcher манифестов.
            server.Services.GetRequiredService<WorkspaceState>()
                .Apply(request.InitializationOptions);
            // Строгий режим — в ProjectContext, поэтому его узнаёт и загрузчик.
            server.Services.GetRequiredService<ProjectLoader>().SetStrict(settings.Strict);
            return Task.CompletedTask;
        })
        .WithHandler<TextDocumentSyncHandler>()
        .WithHandler<WatchedFilesHandler>()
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
        .WithHandler<CodeLensHandler>()
        // Лампочка «Quick Fix» у lint-диагностик.
        .WithHandler<CodeActionsHandler>()
        // Test Explorer VS Code: кастомные запросы typedbsl/tests/list и /run.
        .WithHandler<TestsListHandler>()
        .WithHandler<TestsRunHandler>()
        .WithHandler<ProjectInitHandler>()
        // Вклад метаданных: мастер «TypedBSL: добавить объект метаданных»
        // (список видов и создание объекта тем же MetadataScaffolder, что у CLI).
        .WithHandler<MetadataKindsHandler>()
        .WithHandler<MetadataAddHandler>()
        // Диалог выбора типа реквизита в мастере: список типов (примитивы из
        // MetadataTypeText.Primitives + ссылки из индекса метаданных проекта) и
        // проверка набранного руками типа тем же разбором, что у CLI.
        .WithHandler<MetadataTypesHandler>()
        .WithHandler<MetadataTypeCheckHandler>()
        // Правка существующего объекта вклада: реквизит, ТЧ, реквизит ТЧ, удаление
        // (тот же MetadataScaffolder, что у `typedbsl metadata add attribute|…`, `remove`).
        .WithHandler<MetadataEditHandler>()
        // Панель «TypedBSL: Проект»: проекты окна → модули → Records.
        .WithHandler<ProjectsListHandler>()
        // Экспорт внешней декларации модуля (.d.tbsl) из редактора.
        .WithHandler<ProjectExportHandler>()
        // Превью BSL: кастомный запрос typedbsl/compile («Показать сгенерированный BSL»).
        .WithHandler<CompileHandler>();
});

await server.WaitForExit;
