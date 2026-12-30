using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Packages;
using TypedBsl.Compiler.Semantics;
using Xunit;

/// <summary>
/// Резолв зависимостей без сети: lock + <c>.typedbsl/packages</c> + <c>path</c>.
/// Каждое нарушение — ошибка с готовой командой, а не тихая сборка «чего-то».
/// </summary>
public class DependencyResolverTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }

        public TempProject()
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-deps-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Write(string relativePath, string content)
        {
            var full = Path.Combine(Root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            return full;
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    private static ProjectManifest Manifest(string json) => ProjectManifest.Parse(json);

    private static void WriteLock(TempProject p, string name, string requested, string version)
        => p.Write("typedbsl.lock.json", $$"""
        {
          "version": 1,
          "packages": {
            "{{name}}": {
              "requested": "{{requested}}",
              "version": "{{version}}",
              "source": { "type": "github", "repo": "zerobig/{{name}}", "commit": "abc123" }
            }
          }
        }
        """);

    private static void WriteInstalled(TempProject p, string name, string version)
        => p.Write($".typedbsl/packages/{name}/{version}/typedbsl.json",
            """{ "name": "zod-1c", "modules": [ { "file": "Zod.tbsl", "name": "Zod" } ] }""");

    [Fact]
    public void No_Dependencies_Returns_Empty()
    {
        using var p = new TempProject();

        var result = DependencyResolver.Resolve(Manifest("""{ "version": 1, "modules": [] }"""), p.Root);

        Assert.Empty(result.Packages);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void Locked_Package_Resolved_From_Installed_Directory()
    {
        using var p = new TempProject();
        WriteLock(p, "zod-1c", "^0.5.0", "0.5.0");
        WriteInstalled(p, "zod-1c", "0.5.0");

        var result = DependencyResolver.Resolve(
            Manifest("""{ "version": 2, "dependencies": { "zod-1c": "^0.5.0" }, "modules": [] }"""), p.Root);

        Assert.Empty(result.Diagnostics);
        var package = Assert.Single(result.Packages);
        Assert.Equal("zod-1c", package.Name);
        Assert.Equal("0.5.0", package.Version);
        Assert.Equal("^0.5.0", package.Requested);
        Assert.False(package.IsPath);
        Assert.Equal("zod-1c 0.5.0", package.DisplayName);
        Assert.Equal(Path.Combine(p.Root, ".typedbsl", "packages", "zod-1c", "0.5.0"), package.Directory);
        Assert.Equal("Zod", Assert.Single(package.Manifest.Modules).Name);
    }

    [Fact]
    public void Missing_Lock_Is_Error()
    {
        using var p = new TempProject();

        var result = DependencyResolver.Resolve(
            Manifest("""{ "version": 2, "dependencies": { "zod-1c": "^0.5.0" }, "modules": [] }"""), p.Root);

        Assert.Empty(result.Packages);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("не зафиксирована в typedbsl.lock.json", error.Message);
        Assert.Contains("typedbsl package install", error.Message);
    }

    [Fact]
    public void Lock_Version_Outside_Range_Is_Error()
    {
        using var p = new TempProject();
        WriteLock(p, "zod-1c", "^0.5.0", "0.4.0");
        WriteInstalled(p, "zod-1c", "0.4.0");

        var result = DependencyResolver.Resolve(
            Manifest("""{ "version": 2, "dependencies": { "zod-1c": "^0.5.0" }, "modules": [] }"""), p.Root);

        Assert.Empty(result.Packages);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("зафиксирована версия 0.4.0", error.Message);
        Assert.Contains("^0.5.0", error.Message);
        Assert.Contains("typedbsl package install", error.Message);
    }

    [Fact]
    public void Not_Installed_Package_Is_Error()
    {
        using var p = new TempProject();
        WriteLock(p, "zod-1c", "^0.5.0", "0.5.0");

        var result = DependencyResolver.Resolve(
            Manifest("""{ "version": 2, "dependencies": { "zod-1c": "^0.5.0" }, "modules": [] }"""), p.Root);

        Assert.Empty(result.Packages);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("Пакет 'zod-1c' 0.5.0 не установлен", error.Message);
    }

    [Fact]
    public void Path_Dependency_Resolved_Without_Lock()
    {
        using var p = new TempProject();
        p.Write("lib/typedbsl.json",
            """{ "name": "моя-библиотека", "modules": [ { "file": "Модуль.tbsl", "name": "Модуль" } ] }""");

        var result = DependencyResolver.Resolve(
            Manifest("""
            { "version": 2, "dependencies": { "моя-библиотека": { "path": "lib" } }, "modules": [] }
            """), p.Root);

        Assert.Empty(result.Diagnostics);
        var package = Assert.Single(result.Packages);
        Assert.True(package.IsPath);
        Assert.Null(package.Version);
        Assert.Equal("path:lib", package.Requested);
        Assert.Equal("моя-библиотека (path:lib)", package.DisplayName);
        Assert.Equal(Path.Combine(p.Root, "lib"), package.Directory);
    }

    [Fact]
    public void Path_Dependency_Without_Manifest_Is_Error()
    {
        using var p = new TempProject();
        Directory.CreateDirectory(Path.Combine(p.Root, "lib"));

        var result = DependencyResolver.Resolve(
            Manifest("""{ "version": 2, "dependencies": { "lib": { "path": "lib" } }, "modules": [] }"""), p.Root);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("нет typedbsl.json", error.Message);
    }

    [Fact]
    public void Path_Dependency_Missing_Directory_Is_Error()
    {
        using var p = new TempProject();

        var result = DependencyResolver.Resolve(
            Manifest("""{ "version": 2, "dependencies": { "lib": { "path": "../нет-такого" } }, "modules": [] }"""),
            p.Root);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("Каталог пакета 'lib' не найден", error.Message);
    }

    [Fact]
    public void Bad_Range_And_Bad_Name_Are_Errors()
    {
        using var p = new TempProject();
        WriteLock(p, "zod-1c", "latest", "0.5.0");

        var result = DependencyResolver.Resolve(
            Manifest("""
            { "version": 2, "dependencies": { "zod-1c": "latest", "../зло": "^1.0.0" }, "modules": [] }
            """), p.Root);

        Assert.Empty(result.Packages);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("некорректный диапазон версии 'latest'"));
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Недопустимое имя пакета '../зло'"));
    }

    [Fact]
    public void Path_Like_Range_Is_Error_With_Object_Form_Hint()
    {
        using var p = new TempProject();

        var result = DependencyResolver.Resolve(
            Manifest("""{ "version": 2, "dependencies": { "lib": "path:../lib" }, "modules": [] }"""),
            p.Root);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("некорректный диапазон версии 'path:../lib'", error.Message);
        Assert.Contains("{ \"path\": \"…\" }", error.Message);
    }

    [Fact]
    public void Broken_Lock_Is_Reported_Once()
    {
        using var p = new TempProject();
        p.Write("typedbsl.lock.json", "{ это не json");

        var result = DependencyResolver.Resolve(
            Manifest("""{ "version": 2, "dependencies": { "zod-1c": "^0.5.0" }, "modules": [] }"""), p.Root);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("Не удалось загрузить typedbsl.lock.json", error.Message);
    }

    [Fact]
    public void Package_With_Own_Dependencies_Warns_About_Transitive()
    {
        using var p = new TempProject();
        WriteLock(p, "zod-1c", "^0.5.0", "0.5.0");
        p.Write(".typedbsl/packages/zod-1c/0.5.0/typedbsl.json", """
        { "name": "zod-1c", "dependencies": { "типы": "^1.0.0" }, "modules": [] }
        """);

        var result = DependencyResolver.Resolve(
            Manifest("""{ "version": 2, "dependencies": { "zod-1c": "^0.5.0" }, "modules": [] }"""), p.Root);

        Assert.Single(result.Packages);
        var warning = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning);
        Assert.Contains("транзитивные зависимости не поддерживаются", warning.Message);
        Assert.Contains("типы", warning.Message);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }
}
