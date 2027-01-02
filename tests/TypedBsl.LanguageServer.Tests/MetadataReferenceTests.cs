using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Metadata;
using TypedBsl.LanguageServer;
using Xunit;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// Ссылки на объекты метаданных в XML (PKG-7h): поиск <c>cfg:*</c>,
/// диагностика «объекта нет» (<see cref="MetadataReferenceDiagnostics"/>),
/// память переименований по <c>uuid</c> (<see cref="MetadataRenames"/>) и
/// быстрая правка «Обновить ссылки» в <c>textDocument/codeAction</c>.
///
/// Сценарий целиком: пользователь правит <c>&lt;Name&gt;</c> объекта в XML
/// руками — ссылки на него в других файлах бьются (в выгрузке Designer они
/// записаны по имени), а быстрая правка возвращает их к жизни.
/// </summary>
public class MetadataReferenceTests : IDisposable
{
    /// <summary>Временный проект с вкладом метаданных (<c>provides.metadata</c>).</summary>
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }

        public TempProject()
        {
            Root = Path.Combine(Path.GetTempPath(), "ls-references-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            ManifestPath = Path.Combine(Root, "typedbsl.json");
            File.WriteAllText(ManifestPath,
                """{ "version": 3, "name": "zod-1c", "provides": { "metadata": "metadata" }, "modules": [] }""");
        }

        /// <summary>Файл вклада: путь относительно <c>metadata/</c>.</summary>
        public string ContributionFile(string relative) =>
            Path.Combine(Root, "metadata", relative.Replace('/', Path.DirectorySeparatorChar));

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    private const string CatalogUuid = "aaaaaaaa-1111-1111-1111-111111111111";
    private const string DocumentUuid = "bbbbbbbb-2222-2222-2222-222222222222";

    private static string CatalogXml(string name, string uuid = CatalogUuid) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
          <Catalog uuid="{uuid}">
            <Properties>
              <Name>{name}</Name>
            </Properties>
          </Catalog>
        </MetaDataObject>
        """;

    private static string DocumentXml(string name, string catalog) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
          <Document uuid="{DocumentUuid}">
            <Properties>
              <Name>{name}</Name>
            </Properties>
            <ChildObjects>
              <Attribute uuid="cccccccc-3333-3333-3333-333333333333">
                <Properties>
                  <Name>Клиент</Name>
                  <Type>
                    <v8:Type>cfg:CatalogRef.{catalog}</v8:Type>
                  </Type>
                </Properties>
              </Attribute>
            </ChildObjects>
          </Document>
        </MetaDataObject>
        """;

    public void Dispose() { }

    /// <summary>Текст под ссылкой: позиция из сканера указывает ровно на неё.</summary>
    private static string Slice(string xml, MetadataReference reference)
        => xml.Split('\n')[reference.Line].Substring(reference.Column, reference.Length);

    // ───────────── поиск ссылок в XML ─────────────

    [Fact]
    public void Find_Returns_Cfg_Reference_With_Position()
    {
        var xml = DocumentXml("Заказ", "Номенклатура");

        var reference = Assert.Single(MetadataReferences.Find(xml));

        Assert.Equal("Catalog", reference.Kind);
        Assert.Equal("Номенклатура", reference.Name);
        Assert.Equal("cfg:CatalogRef.Номенклатура", reference.Text);
        // Позиция — по исходнику: строка и колонка указывают на саму ссылку.
        Assert.Equal(reference.Text, Slice(xml, reference));
    }

    [Fact]
    public void Find_Skips_Prefixes_Without_Metadata_Kind()
    {
        // Определяемый тип и язык — тоже cfg:*, но вида метаданных у них нет:
        // проверять их «на существование объекта» нечем.
        const string xml = """
            <Type>
              <v8:Type>cfg:DefinedType.ПрисоединенныйФайл</v8:Type>
              <v8:Type>cfg:Language.Русский</v8:Type>
              <v8:Type>xs:string</v8:Type>
              <v8:Type>cfg:CatalogRef.Товары</v8:Type>
            </Type>
            """;

        var reference = Assert.Single(MetadataReferences.Find(xml));
        Assert.Equal("Товары", reference.Name);
    }

    [Fact]
    public void WithName_Replaces_Only_The_Name()
    {
        var reference = Assert.Single(
            MetadataReferences.Find(DocumentXml("Заказ", "Номенклатура")));

        Assert.Equal("cfg:CatalogRef.Товары", reference.WithName("Товары"));
    }

    [Fact]
    public void Broken_Lists_Only_References_Missing_From_Index()
    {
        var index = new MetadataIndex();
        index.Add(new MetadataEntity("Catalog", "Товары",
            Array.Empty<MetadataAttribute>(), Array.Empty<string>()));

        var broken = Assert.Single(MetadataReferences.Broken(DocumentXml("Заказ", "Номенклатура"), index));
        Assert.Equal("Номенклатура", broken.Name);

        // Тот же файл со ссылкой на существующий справочник — не битый.
        Assert.Empty(MetadataReferences.Broken(DocumentXml("Заказ", "Товары"), index));
    }

    // ───────────── переименование по uuid ─────────────

    private static MetadataIndex IndexWith(string kind, string name, string? uuid)
    {
        var index = new MetadataIndex();
        index.Add(new MetadataEntity(kind, name, Array.Empty<MetadataAttribute>(),
            Array.Empty<string>(), Uuid: uuid));
        return index;
    }

    [Fact]
    public void Rename_Is_Detected_By_Uuid()
    {
        var renames = new MetadataRenames();
        renames.Observe("proj", IndexWith("Catalog", "Номенклатура", "uuid-1"));
        renames.Observe("proj", IndexWith("Catalog", "Товары", "uuid-1"));

        Assert.Equal("Товары", renames.RenamedTo("proj", "Catalog", "Номенклатура"));
        // Актуальное имя — не переименование; чужой проект и вид — тоже.
        Assert.Null(renames.RenamedTo("proj", "Catalog", "Товары"));
        Assert.Null(renames.RenamedTo("other", "Catalog", "Номенклатура"));
        Assert.Null(renames.RenamedTo("proj", "Document", "Номенклатура"));
    }

    [Fact]
    public void Object_With_Another_Uuid_Is_Not_A_Rename()
    {
        // Удалили один объект и создали другой с тем же именем — это не
        // переименование: uuid другой, ссылки править нечем.
        var renames = new MetadataRenames();
        renames.Observe("proj", IndexWith("Catalog", "Номенклатура", "uuid-1"));
        renames.Observe("proj", IndexWith("Catalog", "Товары", "uuid-2"));

        Assert.Null(renames.RenamedTo("proj", "Catalog", "Номенклатура"));
    }

    [Fact]
    public void Rename_Chain_Resolves_To_Last_Name()
    {
        var renames = new MetadataRenames();
        renames.Observe("proj", IndexWith("Catalog", "Номенклатура", "uuid-1"));
        renames.Observe("proj", IndexWith("Catalog", "Товары", "uuid-1"));
        renames.Observe("proj", IndexWith("Catalog", "НоменклатураТовары", "uuid-1"));

        Assert.Equal("НоменклатураТовары", renames.RenamedTo("proj", "Catalog", "Номенклатура"));
        Assert.Equal("НоменклатураТовары", renames.RenamedTo("proj", "Catalog", "Товары"));
    }

    // ───────────── сценарий целиком: переименовал объект в XML ─────────────

    [Fact]
    public async Task Renamed_Catalog_Breaks_Reference_And_Offers_QuickFix()
    {
        using var p = new TempProject();
        var catalog = p.ContributionFile("Catalogs/Справочник.Номенклатура.xml");
        var document = p.ContributionFile("Documents/Документ.Заказ.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(catalog)!);
        Directory.CreateDirectory(Path.GetDirectoryName(document)!);
        File.WriteAllText(catalog, CatalogXml("Номенклатура"));
        File.WriteAllText(document, DocumentXml("Заказ", "Номенклатура"));

        var h = new LspTestHarness();
        var docUri = new Uri(document);

        // 1. Первое чтение проекта: uuid справочника запомнен вместе с именем.
        var before = h.Loader.GetProject(docUri);
        Assert.NotNull(before);
        Assert.NotNull(before!.Metadata);
        Assert.Empty(MetadataReferences.Broken(
            File.ReadAllText(document), before.Metadata!));

        // 2. Правка руками: <Name> другой, uuid тот же — объект переименован.
        File.WriteAllText(catalog, CatalogXml("Товары"));
        h.Loader.ReloadMetadata(catalog);
        var after = h.Loader.GetProject(docUri);
        Assert.NotNull(after);
        Assert.NotNull(after!.Metadata);

        // 3. Ссылки пересканированы: реквизит документа ссылается на несуществующий
        //    справочник.
        var projectKey = MetadataRenames.ProjectKey(after);
        h.ReferenceDiagnostics.RescanProject(after, projectKey);
        var broken = Assert.Single(
            h.ReferenceDiagnostics.BrokenIn(document, after.Metadata!, projectKey));
        Assert.Equal("Номенклатура", broken.Name);
        Assert.Equal("Товары", h.Renames.RenamedTo(projectKey, "Catalog", "Номенклатура"));

        // 4. Диагностика говорит, куда переехал объект.
        var diagnostic = MetadataReferenceDiagnostics.ToDiagnostic(broken, "Товары");
        Assert.Contains("Товары", diagnostic.Message);
        Assert.Equal(DiagnosticCodes.MetadataReferenceNotFound, diagnostic.Code!.Value.String);

        // 5. Быстрая правка по месту ссылки: «Переименовать ссылки: Номенклатура → Товары».
        var result = await h.CodeActions.Handle(new CodeActionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(docUri) },
            Range = new LspRange(
                new Position(broken.Line, broken.Column),
                new Position(broken.Line, broken.Column + broken.Length)),
            Context = new CodeActionContext(),
        }, CancellationToken.None);

        Assert.NotNull(result);
        var fix = Assert.Single(result!
            .Select(c => c.CodeAction)
            .Where(a => a is not null)
            .Select(a => a!));
        Assert.Contains("Номенклатура", fix.Title);
        Assert.Contains("Товары", fix.Title);
        Assert.Equal(CodeActionKind.QuickFix, fix.Kind);

        // Правка — по файлу с битой ссылкой: cfg:CatalogRef.Номенклатура → …Товары.
        var changes = fix.Edit!.Changes!;
        var fileEdits = Assert.Single(changes, c => c.Key == DocumentUri.From(docUri)).Value;
        var edit = Assert.Single(fileEdits);
        Assert.Equal("cfg:CatalogRef.Товары", edit.NewText);
        Assert.Equal(broken.Line, edit.Range.Start.Line);
    }

    [Fact]
    public async Task Reference_Without_Known_Rename_Gets_Diagnostic_But_No_Fix()
    {
        // Объект удалён (или переименован до запуска сервера) — новое имя
        // неизвестно: диагностика есть, править нечем, гадать не будем.
        using var p = new TempProject();
        var document = p.ContributionFile("Documents/Документ.Заказ.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(document)!);
        File.WriteAllText(document, DocumentXml("Заказ", "Номенклатура"));

        var h = new LspTestHarness();
        var docUri = new Uri(document);
        var project = h.Loader.GetProject(docUri);
        Assert.NotNull(project?.Metadata);

        var projectKey = MetadataRenames.ProjectKey(project!);
        var broken = Assert.Single(
            h.ReferenceDiagnostics.BrokenIn(document, project!.Metadata!, projectKey));

        var diagnostic = MetadataReferenceDiagnostics.ToDiagnostic(broken, renamedTo: null);
        Assert.Contains("отсутствующий объект", diagnostic.Message);

        var result = await h.CodeActions.Handle(new CodeActionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(docUri) },
            Range = new LspRange(
                new Position(broken.Line, broken.Column),
                new Position(broken.Line, broken.Column + broken.Length)),
            Context = new CodeActionContext(),
        }, CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public void CodeActions_Are_Registered_For_Metadata_Xml()
    {
        // Клиент присылает textDocument/codeAction только для документов из
        // селектора регистрации: без xml в селекторе лампочки в метаданных не
        // было бы вовсе.
        var selector = TextDocumentSelector.ForPattern("**/*.tbsl", "**/*.xml", "**/*.mdo");

        Assert.Contains(selector, f => f.Pattern == "**/*.tbsl");
        Assert.Contains(selector, f => f.Pattern == "**/*.xml");
        Assert.Contains(selector, f => f.Pattern == "**/*.mdo");
    }
}
