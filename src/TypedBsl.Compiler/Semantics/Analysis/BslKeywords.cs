namespace TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// Ключевые слова языка BSL/TypedBSL — по <c>Grammar/BSLLexer.g4</c> (пары
/// русский|английский) плюс литералы <c>Истина</c>/<c>Ложь</c>/<c>Неопределено</c>/<c>Null</c>.
/// Имя из этого списка нельзя занять под имя параметра, поля, переменной или
/// функции: для лексера это ключевое слово, а не <c>IDENTIFIER</c>
/// (T-9: <c>Рекорд Итог(Код: Число, Исключение: Строка)</c>).
///
/// Единый список для двух мест: диагностика парсера
/// (<see cref="TypedBsl.Compiler.BslParserService"/> — внятное сообщение вместо
/// «mismatched input») и проверка переименования
/// (<c>TypeInfoProvider.ValidateNewName</c>).
/// </summary>
public static class BslKeywords
{
    /// <summary>Зарезервированное слово языка (без учёта регистра)?</summary>
    public static bool IsReserved(string name) => Reserved.Contains(name);

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "процедура", "procedure", "функция", "function",
        "конецпроцедуры", "endprocedure", "конецфункции", "endfunction",
        "экспорт", "export", "знач", "val",
        "если", "if", "иначеесли", "elsif", "иначе", "else", "тогда", "then",
        "конецесли", "endif", "пока", "while", "цикл", "do", "конеццикла", "enddo",
        "для", "for", "по", "to", "каждого", "each", "из", "in",
        "попытка", "try", "исключение", "except", "конецпопытки", "endtry",
        "возврат", "return", "продолжить", "continue", "прервать", "break",
        "вызватьисключение", "raise", "перем", "var",
        "не", "not", "или", "or", "и", "and",
        "новый", "new", "перейти", "goto", "выполнить", "execute",
        "добавитьобработчик", "addhandler", "удалитьобработчик", "removehandler",
        "асинх", "async", "ждать", "await",
        "рекорд", "record", "конецрекорда", "endrecord",
        "выбор", "case", "когда", "when", "конецвыбора", "endcase",
        "истина", "true", "ложь", "false", "неопределено", "undefined", "null",
    };
}
