using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Playground.Services;

/// <summary>
/// Обёртка над pipeline компилятора для использования в браузере.
/// Только single-file режим: multi-module требует файловой системы,
/// которой в WASM нет.
/// </summary>
public sealed class CompilerService
{
    public CompileResult Compile(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return new CompileResult("", Array.Empty<Diagnostic>());

        var parse = new BslParserService().Parse(source);
        if (!parse.Success)
        {
            var parseDiags = parse.Errors
                .Select(e => new Diagnostic(
                    Severity: "Error",
                    Line: e.Line,
                    Column: e.Column + 1,
                    EndLine: e.Line,
                    EndColumn: e.Column + 2,
                    Message: MapParseError(e),
                    Code: TypedBsl.Compiler.Semantics.DiagnosticCodes.SyntaxError))
                .ToList();
            return new CompileResult("", parseDiags);
        }

        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = CompilationPipeline.CreateDefault().Run(
            module, isStrict: true,
            moduleKind: ModuleKind.ServerCommon,
            sourceText: source);

        var diagnostics = pipeline.Diagnostics.Select(ToBrowserDiagnostic).ToList();

        if (pipeline.HasErrors)
            return new CompileResult("", diagnostics);

        var codegen = new BslCodeGenerator().Generate(
            pipeline.FinalModule,
            emitDirectives: pipeline.ModuleKind.EmitsDirectives(),
            comments: pipeline.Comments);

        diagnostics.AddRange(codegen.Diagnostics.Select(ToBrowserDiagnostic));

        return new CompileResult(
            codegen.Success ? codegen.Code : "",
            diagnostics);
    }

    private static Diagnostic ToBrowserDiagnostic(
        TypedBsl.Compiler.Semantics.Diagnostic d)
        => new(
            Severity: d.Severity.ToString(),
            Line: d.Span.Line,
            // ANTLR использует 0-based Column; Monaco — 1-based.
            // Сдвиг на +1 для обоих концов, чтобы подсветка попала
            // точно на ошибочный фрагмент.
            Column: d.Span.Column + 1,
            EndLine: d.Span.EndLine,
            EndColumn: d.Span.EndColumn + 1,
            Message: d.Message,
            Code: d.Code);

    /// <summary>
    /// Переводит типичные ошибки ANTLR на человеческий язык.
    /// ANTLR не знает семантики языка и даёт generic-сообщения вроде
    /// "mismatched input 'X' expecting Y". Для известных случаев
    /// даём подсказку, как исправить.
    /// </summary>
    private static string MapParseError(
        TypedBsl.Compiler.ParseError e)
    {
        var m = e.Message;
        if (m.Contains("mismatched input 'Record'", StringComparison.Ordinal)
            || m.Contains("mismatched input \"Record\"", StringComparison.Ordinal))
        {
            return "Record должен быть объявлен до первой функции. " +
                   "Переместите все Record-декларации в начало модуля " +
                   "(после Перем, до первой Функции/Процедуры).";
        }
        return m;
    }
}

public sealed record CompileResult(string Bsl, IReadOnlyList<Diagnostic> Diagnostics);
public sealed record Diagnostic(
    string Severity,
    int Line,
    int Column,
    int EndLine,
    int EndColumn,
    string Message,
    string? Code = null);
