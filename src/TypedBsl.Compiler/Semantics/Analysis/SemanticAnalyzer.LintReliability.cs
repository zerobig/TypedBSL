using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Query;
using TypedBsl.Compiler.Semantics.Types;

namespace TypedBsl.Compiler.Semantics.Analysis;

public sealed partial class SemanticAnalyzer
{
    // ───────────── Надёжность: правила 37–40 (P4-14j) ─────────────
    //
    //  37. Swallowed exception     — `Попытка … Исключение`, где обработчик
    //                                ошибку не использует (ни `ОписаниеОшибки()`
    //                                /`ИнформацияОбОшибке()`, ни `ВызватьИсключение`).
    //  38. Too many params         — больше 7 параметров у метода.
    //  39. Write-only record field — поле Record'а пишется, но не читается.
    //  40. Redundant extend        — `Рекорд X = Расширить<A, …>` без новых полей
    //                                и методов: это просто A под другим именем.
    //
    // Все — code smell (Warning), эскалация в --strict не делается. Правила 39–40
    // смотрят на модуль целиком (нужны все объявления и разрешённые типы
    // Record'ов), поэтому вызываются из Analyze, а не из CheckCodeSmells.

    // ───────────── Правило 37: исключение проглочено ─────────────

    /// <summary>
    /// 37. Непустой обработчик <c>Исключение</c>, который ошибку не использует:
    /// нет ни <c>ОписаниеОшибки()</c>/<c>ИнформацияОбОшибке()</c>, ни
    /// <c>ВызватьИсключение</c> — исключение проглочено молча (стандарт 1С
    /// «Обработка исключений» требует действий: запись в журнал, повтор).
    /// Пустой обработчик — правило 10 (<c>empty-except</c>), здесь не дублируем.
    /// Severity: Warning.
    /// </summary>
    private void CheckSwallowedException(TryStmtAst t)
    {
        if (t.ExceptBody.Statements.Count == 0) return;   // правило 10

        if (UsesErrorInExcept(t.ExceptBody)) return;

        Warn(t.ExceptBody.Span == SourceSpan.None ? t.Span : t.ExceptBody.Span,
            "Обработчик исключения не использует ошибку: ни 'ОписаниеОшибки()'/" +
            "'ИнформацияОбОшибке()', ни 'ВызватьИсключение' — ошибка проглатывается. " +
            "Запишите её в журнал или пробросьте дальше.",
            LintRuleCodes.SwallowedException);
    }

    /// <summary>Обращается ли обработчик к ошибке: имена — русские и английские.</summary>
    private static bool UsesErrorInExcept(AstNode node)
    {
        switch (node)
        {
            case RaiseStmtAst:   // ВызватьИсключение — отдельный узел AST, не вызов
                return true;
            case CallExprAst { Target: IdentifierExprAst { Name: var name } }:
                if (IsErrorInfoName(name)) return true;
                break;
        }

        foreach (var child in AstQuery.ChildrenOf(node))
        {
            if (UsesErrorInExcept(child)) return true;
        }
        return false;

        static bool IsErrorInfoName(string name)
            => name.Equals("ОписаниеОшибки", StringComparison.OrdinalIgnoreCase)
               || name.Equals("ErrorDescription", StringComparison.OrdinalIgnoreCase)
               || name.Equals("ИнформацияОбОшибке", StringComparison.OrdinalIgnoreCase)
               || name.Equals("ErrorInfo", StringComparison.OrdinalIgnoreCase);
    }

    // ───────────── Правило 38: много параметров ─────────────

    private const int MaxParams = 7;

    /// <summary>
    /// 38. Больше <see cref="MaxParams"/> параметров у метода — сигнатуру тяжело
    /// читать и вызывать: сгруппируйте связанные данные в Record или структуру.
    /// BSL LS: <c>NumberOfParams</c>. Severity: Warning.
    /// </summary>
    private void CheckTooManyParams(FuncDeclAst f)
    {
        var count = f.Params.Count;
        if (count <= MaxParams) return;
        Warn(f.Span,
            $"У метода {count} параметров (допустимо {MaxParams}) — " +
            "сгруппируйте связанные данные в Record или структуру.",
            LintRuleCodes.TooManyParams);
    }

    // ───────────── Правила 39–40: Record'ы уровня модуля ─────────────

    /// <summary>
    /// 39–40. Проверки Record'ов по модулю целиком: нужны все объявления (кто
    /// читает поле) и разрешённые типы Record'ов (<see cref="_moduleRecords"/>).
    /// Вызывается из <see cref="Analyze"/> в lint-режиме — после разбора функций.
    /// </summary>
    private void CheckRecordReliability(ModuleAst module)
    {
        var reads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var writes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in module.Declarations) CollectFieldUsage(f.Body, reads, writes);
        foreach (var r in module.RecordsOrEmpty)
        {
            foreach (var m in r.MethodsOrEmpty) CollectFieldUsage(m.Body, reads, writes);
        }
        CollectFieldUsage(module.TopLevelStatements, reads, writes);

        CheckWriteOnlyRecordFields(module, reads, writes);
        CheckRedundantExtends(module);
    }

    /// <summary>
    /// 39. Поле Record'а пишется (<c>Т.Поле = …</c>), но нигде в модуле не
    /// читается — значение вычисляется зря (или чтение потерялось при
    /// рефакторинге). Только **неэкспортные** Record'ы: поля экспортного
    /// Record'а читают другие модули, а линтер видит AST одного модуля.
    /// Имена сравниваются без учёта регистра по тексту member-доступа (не по
    /// типу выражения) — грубо, зато без ложных срабатываний на одноимённых
    /// полях чужих объектов. Severity: Warning.
    /// </summary>
    private void CheckWriteOnlyRecordFields(
        ModuleAst module, HashSet<string> reads, HashSet<string> writes)
    {
        foreach (var r in module.RecordsOrEmpty)
        {
            if (r.IsAlias || r.IsExport) continue;
            foreach (var field in r.Fields)
            {
                if (!writes.Contains(field.Name)) continue;
                if (reads.Contains(field.Name)) continue;
                Warn(field.Span,
                    $"Поле '{field.Name}' записывается, но нигде не читается — " +
                    "значение вычисляется зря.",
                    LintRuleCodes.WriteOnlyRecordField);
            }
        }
    }

    /// <summary>
    /// Обход узла для правила 39: <c>Т.Поле</c> в выражении — чтение поля;
    /// <c>Т.Поле = …</c> — запись (база цепочки при этом читается).
    /// </summary>
    private static void CollectFieldUsage(
        AstNode node, HashSet<string> reads, HashSet<string> writes)
    {
        switch (node)
        {
            case AssignmentStmtAst a:
                CollectAssignTarget(a.Target, reads, writes);
                CollectFieldUsage(a.Value, reads, writes);
                return;   // дети обойдены: цель — особым образом
            case MemberAccessExprAst m:
                reads.Add(m.Member);
                break;
        }

        foreach (var child in AstQuery.ChildrenOf(node))
            CollectFieldUsage(child, reads, writes);
    }

    /// <summary>
    /// Цель присваивания: <c>А.Поле = …</c> — запись поля; в цепочке
    /// <c>А.Б.В = …</c> пишется <c>В</c>, а <c>Б</c> читается (до него нужно
    /// добраться).
    /// </summary>
    private static void CollectAssignTarget(
        ExprAst target, HashSet<string> reads, HashSet<string> writes)
    {
        if (target is MemberAccessExprAst m)
        {
            writes.Add(m.Member);
            CollectFieldUsage(m.Target, reads, writes);
            return;
        }
        CollectFieldUsage(target, reads, writes);
    }

    /// <summary>
    /// 40. <c>Рекорд X = Расширить&lt;A, …&gt;</c>, где расширение не добавляет
    /// ни одного поля (<c>Расширить&lt;A, {}&gt;</c> или второй аргумент — Record
    /// без полей), а методов у <c>X</c> нет: объявление — это <c>A</c> под новым
    /// именем. Достаточно <c>Рекорд X = A</c>. Сравниваются составы полей
    /// <c>X</c> и первого аргумента <c>Расширить</c>; ошибки самого
    /// <c>Расширить</c> (дубль поля и т.п.) уже дала семантика — такие
    /// объявления пропускаются. Severity: Warning.
    /// </summary>
    private void CheckRedundantExtends(ModuleAst module)
    {
        foreach (var r in module.RecordsOrEmpty)
        {
            if (!r.IsAlias || r.MethodsOrEmpty.Count > 0) continue;
            if (r.GenericParamsOrEmpty.Count > 0) continue;
            if (r.AliasType is not NamedTypeRef named) continue;
            if (!named.Name.ToString().Equals(DerivedRecords.Extend, StringComparison.OrdinalIgnoreCase))
                continue;

            var args = named.TypeArgsOrEmpty;
            if (args.Count < 2) continue;   // «Расширить требует Record и поля» — уже ошибка
            if (!_moduleRecords.TryGetValue(r.Name, out var built)) continue;

            var baseType = ResolveTypeRefWithRecords(args[0], _moduleScope, null, _moduleRecords);
            if (baseType is not RecordType source) continue;
            if (built.Fields.Count != source.Fields.Count) continue;   // поля добавились

            Warn(r.Span,
                $"'Расширить<{source.Name}, …>' не добавляет ни одного поля — " +
                $"'Рекорд {r.Name}' ничем не отличается от '{source.Name}'. " +
                $"Достаточно 'Рекорд {r.Name} = {source.Name}'.",
                LintRuleCodes.RedundantExtend);
        }
    }
}
