using System.Collections.Concurrent;
using TypedBsl.Compiler.Ast;
using Xunit;
using BslDiagnostic = TypedBsl.Compiler.Semantics.Diagnostic;
using BslSeverity = TypedBsl.Compiler.Semantics.DiagnosticSeverity;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// Ошибки загрузки проекта (<c>typedbsl.json</c> с опечаткой, модуль не
/// разобрался) показываются на самом манифесте — <c>publishDiagnostics</c> для
/// него идёт не на каждое изменение открытого модуля, а только когда набор
/// ошибок изменился или манифест стал чистым.
/// </summary>
public class ManifestDiagnosticsTests
{
    private const string Manifest = @"C:\proj\typedbsl.json";

    private static BslDiagnostic Error(string message) =>
        new(SourceSpan.None, message, BslSeverity.Error);

    [Fact]
    public void New_Errors_Are_Published_Once()
    {
        var reported = new ConcurrentDictionary<string, string>();
        var errors = new[] { Error("Не удалось загрузить typedbsl.json: ...") };

        Assert.True(DiagnosticsHandler.ShouldPublishManifest(reported, Manifest, errors));
        // Тот же набор (нажатие клавиши в открытом модуле) — не повторяем.
        Assert.False(DiagnosticsHandler.ShouldPublishManifest(reported, Manifest, errors));
        Assert.False(DiagnosticsHandler.ShouldPublishManifest(reported, Manifest, errors));
    }

    [Fact]
    public void Changed_Errors_Are_Republished()
    {
        var reported = new ConcurrentDictionary<string, string>();

        Assert.True(DiagnosticsHandler.ShouldPublishManifest(
            reported, Manifest, new[] { Error("Файл модуля не найден: A.tbsl") }));
        Assert.True(DiagnosticsHandler.ShouldPublishManifest(
            reported, Manifest, new[] { Error("Файл модуля не найден: B.tbsl") }));
    }

    [Fact]
    public void Clean_Manifest_Clears_Previous_Errors_Only_Once()
    {
        var reported = new ConcurrentDictionary<string, string>();
        Assert.True(DiagnosticsHandler.ShouldPublishManifest(
            reported, Manifest, new[] { Error("битый манифест") }));

        // Манифест починили — пустой список гасит прежние diagnostics.
        Assert.True(DiagnosticsHandler.ShouldPublishManifest(
            reported, Manifest, Array.Empty<BslDiagnostic>()));
        // Гасить больше нечего.
        Assert.False(DiagnosticsHandler.ShouldPublishManifest(
            reported, Manifest, Array.Empty<BslDiagnostic>()));
    }

    [Fact]
    public void Clean_Manifest_Without_Previous_Errors_Publishes_Nothing()
    {
        var reported = new ConcurrentDictionary<string, string>();

        Assert.False(DiagnosticsHandler.ShouldPublishManifest(
            reported, Manifest, Array.Empty<BslDiagnostic>()));
        Assert.Empty(reported);
    }

    [Fact]
    public void Manifest_Errors_Are_Tracked_Per_Manifest()
    {
        // В мультипроектном воркспейсе (два typedbsl.json) ошибки одного
        // манифеста не должны ни дедуплицироваться с другим, ни гаситься им.
        var reported = new ConcurrentDictionary<string, string>();
        var errors = new[] { Error("битый манифест") };

        Assert.True(DiagnosticsHandler.ShouldPublishManifest(reported, Manifest, errors));
        Assert.True(DiagnosticsHandler.ShouldPublishManifest(
            reported, @"C:\other\typedbsl.json", errors));
        Assert.False(DiagnosticsHandler.ShouldPublishManifest(reported, Manifest, errors));
    }
}
