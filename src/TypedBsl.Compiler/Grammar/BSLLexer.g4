/**
 * This file is a part of BSL Parser.
 *
 * Copyright © 2018-2026
 * Alexey Sosnoviy <labotamy@gmail.com>, Nikita Fedkin <nixel2007@gmail.com>, Sergey Batanov <sergey.batanov@dmpas.ru>
 *
 * SPDX-License-Identifier: LGPL-3.0-or-later
 *
 * BSL Parser is free software; you can redistribute it and/or
 * modify it under the terms of the GNU Lesser General Public
 * License as published by the Free Software Foundation; either
 * version 3.0 of the License, or (at your option) any later version.
 *
 * BSL Parser is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
 * Lesser General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public
 * License along with BSL Parser.
 */
lexer grammar BSLLexer;

tokens {
    DOT_TRAILING
}

channels {
    // для хранения удаленного блока
    PREPROC_DELETE_CHANNEL
}

options { caseInsensitive=true; }

@lexer::members {
  /**
   * После точки переключаемся в DOT_MODE (где любой идентификатор-подобный токен,
   * включая ключевые слова, лексится как IDENTIFIER — для поддержки {@code Объект.Свойство},
   * где Свойство может называться как зарезервированное слово) только если за точкой
   * непосредственно следует символ начала идентификатора (буква или подчёркивание).
   *
   * Для случаев trailing-dot ({@code Х.<EOL>}, {@code Х.)}, {@code Х.;}, {@code Х. КлючевоеСлово})
   * остаёмся в default mode — это позволяет парсеру правильно распознать incompleteAccess
   * и продолжить разбор следующих токенов.
   */
  private bool shouldEnterDotMode() {
    int c = InputStream.LA(1);
    if (c <= 0) return false;
    return char.IsLetter((char)c) || c == '_';
  }

  /**
   * Возвращает {@code true}, если непосредственно после точки в потоке встречается
   * перевод строки (с возможными пробелами/табуляциями перед ним). Продолжается ли за ним
   * обращение или точка недописана (trailing-dot), решает {@link #isLineContinuation()}.
   * <p>
   * Случай chained-call ({@code Объект\n  .Метод()}) не страдает: на новой строке стоит
   * именно DOT, а после него идентификатор/метод — на той же строке, что и DOT.
   * <p>
   * Линейные комментарии ({@code //...}) тоже считаем переводом строки, т.к. они
   * завершаются до конца строки или конца файла — в любом случае следующий
   * идентификатор не может оказаться на той же строке, что и DOT.
   */
  private bool isTrailingDot() {
    int k = 1;
    while (true) {
      int c = InputStream.LA(k);
      if (c <= 0) return false;
      if (c == '\n' || c == '\r') return true;
      if (c == ' ' || c == '\t' || c == '\f') {
        k++;
        continue;
      }
      if (c == '/' && InputStream.LA(k + 1) == '/') {
        return true;
      }
      return false;
    }
  }

  /**
   * Слова, с которых продолжение обращения начаться не может: они открывают или закрывают
   * оператор либо связывают условия. Перед ними точка в конце строки — недописанное обращение.
   * Слова, которые бывают именами членов ({@code Выполнить}, {@code По}, {@code Из}),
   * сюда не входят.
   */
  private static readonly HashSet<string> NOT_CONTINUING_WORDS = new HashSet<string>
  {
    "ЕСЛИ", "ИНАЧЕЕСЛИ", "ИНАЧЕ", "КОНЕЦЕСЛИ", "ТОГДА",
    "ДЛЯ", "КАЖДОГО", "ПОКА", "ЦИКЛ", "КОНЕЦЦИКЛА",
    "ПОПЫТКА", "ИСКЛЮЧЕНИЕ", "КОНЕЦПОПЫТКИ",
    "ВОЗВРАТ", "ПРОДОЛЖИТЬ", "ПРЕРВАТЬ", "ВЫЗВАТЬИСКЛЮЧЕНИЕ", "ПЕРЕЙТИ",
    "ПЕРЕМ", "ПРОЦЕДУРА", "ФУНКЦИЯ", "КОНЕЦПРОЦЕДУРЫ", "КОНЕЦФУНКЦИИ",
    "И", "ИЛИ", "НЕ", "АСИНХ", "ЖДАТЬ",
    "IF", "ELSIF", "ELSE", "ENDIF", "THEN",
    "FOR", "EACH", "WHILE", "DO", "ENDDO",
    "TRY", "EXCEPT", "ENDTRY",
    "RETURN", "CONTINUE", "BREAK", "RAISE", "GOTO",
    "VAR", "PROCEDURE", "FUNCTION", "ENDPROCEDURE", "ENDFUNCTION",
    "AND", "OR", "NOT", "ASYNC", "AWAIT"
  };

  /**
   * Продолжается ли обращение после перевода строки, стоящего за точкой.
   * <p>
   * Пробелы, переводы строк и комментарии в языке незначимы, и обращение, перенесённое на
   * следующую строку после точки ({@code ВызовСервера.<EOL>    ПроверитьПодключение()}),
   * — корректный код. Поэтому продолжением считается любое слово, которым может начинаться
   * имя члена. Недописанным обращение остаётся, только если продолжения быть не может:
   * дальше не слово (знак, директива препроцессора, конец файла) либо слово, которое
   * открывает или закрывает оператор ({@link #NOT_CONTINUING_WORDS}).
   *
   * @return {@code true}, если за переводом строки идёт продолжение обращения.
   */
  private bool isLineContinuation() {
    var input = InputStream;
    int k = 1;
    while (true) {
      int c = input.LA(k);
      if (c <= 0) {
        return false;
      }
      if (c == '\n' || c == '\r' || c == ' ' || c == '\t' || c == '\f') {
        k++;
      } else if (c == '/' && input.LA(k + 1) == '/') {
        while (input.LA(k) > 0 && input.LA(k) != '\n' && input.LA(k) != '\r') {
          k++;
        }
      } else if (c == '/' && input.LA(k + 1) == '*') {
        // Блочный комментарий `/* … */` (P3-17) — пропускаем целиком: обращение,
        // перенесённое на следующую строку, может быть отделено от точки им.
        k += 2;
        while (input.LA(k) > 0 && !(input.LA(k) == '*' && input.LA(k + 1) == '/')) {
          k++;
        }
        if (input.LA(k) <= 0) {
          return false;
        }
        k += 2;
      } else if (char.IsLetter((char)c) || c == '_') {
        var word = new StringBuilder();
        while (char.IsLetterOrDigit((char)input.LA(k)) || input.LA(k) == '_') {
          word.Append((char)input.LA(k));
          k++;
        }
        return !NOT_CONTINUING_WORDS.Contains(word.ToString().ToUpperInvariant());
      } else {
        return false;
      }
    }
  }

  /**
   * Тип точки и режим после неё: trailing-dot, перенос обращения на следующую строку либо
   * обычная точка.
   */
  private void onDot() {
    if (!isTrailingDot()) {
      Type = DOT;
      if (shouldEnterDotMode()) {
        PushMode(DOT_MODE);
      }
    } else if (isLineContinuation()) {
      Type = DOT;
      PushMode(DOT_MODE);
    } else {
      Type = DOT_TRAILING;
    }
  }

    /**
   * Флаг «внутри multiline-строки». Выставляется в {@code true} при матчинге
   * {@code STRINGSTART} (открывающая {@code "} без закрывающей до {@code \n}),
   * сбрасывается в {@code false} при матчинге {@code STRINGTAIL} (закрывающая
   * {@code "} после {@code |}).
   *
   * Нужен для правил {@code STRINGPART} / {@code STRINGTAIL}: без него ANTLR
   * по longest-match захватывает {@code |} в обычных выражениях как начало
   * multiline-строки, что ломает union-типы {@code A | B}. С флагом {@code |}
   * внутри строки — {@code STRINGPART}/{@code STRINGTAIL}, вне строки — {@code BAR}.
   */
  private bool _inMultiline = false;

  /**
   * P3-22: интерполированная строка `f"…"`.
   *
   * `_interpOuterMode` — режим, из которого пришли (`DEFAULT_MODE` или `ASYNC_MODE`):
   * в него возвращаемся на время выражения внутри `{…}`. `_inInterpExpr` — мы
   * сейчас внутри такого выражения (между `INTERP_OPEN` и закрывающей `}`),
   * `_interpBraces` — сколько `{` структурных литералов открыто внутри него:
   * их `}` не должны закрывать интерполяцию.
   */
  private int _interpOuterMode = DEFAULT_MODE;
  private int _interpBraces = 0;
  private bool _inInterpExpr = false;

  /** Закрытие `}`: если открытых структурных `{` нет — возвращаемся из выражения. */
  private void onRBrace() {
    if (!_inInterpExpr) return;
    if (_interpBraces == 0) {
      _inInterpExpr = false;
      PopMode();
    } else {
      _interpBraces--;
    }
  }

  /**
   * Сброс флага при переиспользовании лексера (например, в тестах с общим
   * инстансом или при повторном парсинге). {@code Reset()} вызывается ANTLR
   * при старте нового потока токенов.
   */
  public override void Reset()
  {
    base.Reset();
    _inMultiline = false;
    _interpOuterMode = DEFAULT_MODE;
    _interpBraces = 0;
    _inInterpExpr = false;
  }
}

// commons
fragment DIGIT: [0-9];
LINE_COMMENT: '//' ~[\r\n]* -> channel(HIDDEN);
// P3-17: блочный комментарий `/* … */`, в т.ч. многострочный. Вложенность не
// поддерживается — как в C#/TypeScript: блок закрывается первым `*/`.
// Содержимое (включая переводы строк) — в скрытом канале, поэтому комментарий
// можно вставить в любое место выражения; в BSL его разворачивает
// CommentCapturePass (по `//`-строке на строку).
BLOCK_COMMENT: '/*' .*? '*/' -> channel(HIDDEN);
WHITE_SPACE: [ \t\f\r\n]+ -> channel(HIDDEN);

// separators
ELLIPSIS: '...';
LBRACE: '{' { if (_inInterpExpr) _interpBraces++; };
RBRACE: '}' { onRBrace(); };
DOT: '.' { onDot(); };
LBRACK: '[';
RBRACK: ']';
LPAREN: '(';
RPAREN: ')';
COLON: ':';
SEMICOLON: ';';
COMMA: ',';
ASSIGN: '=';
ARROW: '=>';
PLUS: '+';
MINUS: '-';
LESS_OR_EQUAL: '<=';
NOT_EQUAL: '<>';
LESS: '<';
GREATER_OR_EQUAL: '>=';
GREATER: '>';
MUL: '*';
QUOTIENT: '/';
MODULO: '%';
QUESTION: '?';
// P3-21: `??` — значение по умолчанию (coalesce), `?.` — опциональная цепочка.
// Максимальное совпадение: `??` и `?.` длиннее `?`, поэтому `?(...)` и `Т?`
// разбираются как раньше.
QUESTION_QUESTION: '??';
QUESTION_DOT: '?.';
AMPERSAND: '&' -> pushMode(ANNOTATION_MODE);
PREPROC_DELETE
    : '#' [ \t]* ('УДАЛЕНИЕ' | 'DELETE')
    -> pushMode(PREPROC_DELETE_MODE), channel(PREPROC_DELETE_CHANNEL)
    ;
PREPROC_INSERT
    : '#' [ \t]* ('ВСТАВКА' | 'INSERT')
    -> channel(HIDDEN)
    ;
PREPROC_ENDINSERT
    : '#' [ \t]* ('КОНЕЦВСТАВКИ' | 'ENDINSERT')
    -> channel(HIDDEN)
    ;
HASH: '#' -> pushMode(PREPROCESSOR_MODE);

fragment SQUOTE: '\'';
BAR: '|';
TILDA: '~' -> pushMode(LABEL_MODE);

// literals
TRUE: 'ИСТИНА' | 'TRUE';
FALSE: 'ЛОЖЬ' | 'FALSE';
UNDEFINED: 'НЕОПРЕДЕЛЕНО' | 'UNDEFINED';
NULL: 'NULL';
DECIMAL: DIGIT+;
DATETIME: SQUOTE(~['\n\r])*SQUOTE?; // TODO: Честная регулярка

FLOAT : DIGIT+ '.' DIGIT*;
STRING: '"' (~[\r\n"] | '""')* '"';
// P3-22: интерполированная строка `f"…{Выражение}…"` — `f` + открывающая
// кавычка; дальше режим INTERP_MODE, где текст чередуется с выражениями.
// `f` без кавычки — обычный идентификатор (IDENTIFIER длиннее не становится).
INTERP_START: 'f' '"' { _interpOuterMode = DEFAULT_MODE; PushMode(INTERP_MODE); };
STRINGSTART: '"' (~["\n\r]| '""')* {_inMultiline = true;};
STRINGTAIL: BAR {_inMultiline}? (~["\n\r] | '""')* '"' {_inMultiline = false;};
STRINGPART: BAR {_inMultiline}? (~[\r\n"] | '""')*;

// keywords
PROCEDURE_KEYWORD: 'ПРОЦЕДУРА' | 'PROCEDURE';
FUNCTION_KEYWORD: 'ФУНКЦИЯ' | 'FUNCTION';
ENDPROCEDURE_KEYWORD: 'КОНЕЦПРОЦЕДУРЫ' | 'ENDPROCEDURE';
ENDFUNCTION_KEYWORD: 'КОНЕЦФУНКЦИИ' | 'ENDFUNCTION';
EXPORT_KEYWORD: 'ЭКСПОРТ' | 'EXPORT';
VAL_KEYWORD: 'ЗНАЧ' | 'VAL';
ENDIF_KEYWORD: 'КОНЕЦЕСЛИ' | 'ENDIF';
ENDDO_KEYWORD: 'КОНЕЦЦИКЛА' | 'ENDDO';
IF_KEYWORD: 'ЕСЛИ' | 'IF';
ELSIF_KEYWORD: 'ИНАЧЕЕСЛИ' | 'ELSIF';
ELSE_KEYWORD: 'ИНАЧЕ' | 'ELSE';
THEN_KEYWORD: 'ТОГДА' | 'THEN';
WHILE_KEYWORD: 'ПОКА' | 'WHILE';
DO_KEYWORD: 'ЦИКЛ' | 'DO';
FOR_KEYWORD: 'ДЛЯ' | 'FOR';
TO_KEYWORD: 'ПО' | 'TO';
EACH_KEYWORD: 'КАЖДОГО' | 'EACH';
IN_KEYWORD: 'ИЗ' | 'IN';
TRY_KEYWORD: 'ПОПЫТКА' | 'TRY';
EXCEPT_KEYWORD: 'ИСКЛЮЧЕНИЕ' | 'EXCEPT';
ENDTRY_KEYWORD: 'КОНЕЦПОПЫТКИ' | 'ENDTRY';
RETURN_KEYWORD: 'ВОЗВРАТ' | 'RETURN';
CONTINUE_KEYWORD: 'ПРОДОЛЖИТЬ' | 'CONTINUE';
RAISE_KEYWORD: 'ВЫЗВАТЬИСКЛЮЧЕНИЕ' | 'RAISE';
VAR_KEYWORD: 'ПЕРЕМ' | 'VAR';
NOT_KEYWORD: 'НЕ' | 'NOT';
OR_KEYWORD: 'ИЛИ' | 'OR';
AND_KEYWORD: 'И' | 'AND';
NEW_KEYWORD: 'НОВЫЙ' | 'NEW';
GOTO_KEYWORD: 'ПЕРЕЙТИ' | 'GOTO';
BREAK_KEYWORD: 'ПРЕРВАТЬ' | 'BREAK';
EXECUTE_KEYWORD: 'ВЫПОЛНИТЬ' | 'EXECUTE';
ADDHANDLER_KEYWORD: 'ДОБАВИТЬОБРАБОТЧИК' | 'ADDHANDLER';
REMOVEHANDLER_KEYWORD: 'УДАЛИТЬОБРАБОТЧИК' | 'REMOVEHANDLER';
ASYNC_KEYWORD: ('АСИНХ' | 'ASYNC') -> pushMode(ASYNC_MODE);
// P3-1: `Ждать` — ключевое слово и в default mode (раньше AWAIT_KEYWORD жил
// только в ASYNC_MODE, и `Ждать Ф();` в обычной процедуре разбиралось как
// `IDENTIFIER expression`, давая «Пропущен символ ';' между операторами»).
// Внятную диагностику «Ждать вне Асинх» даёт ContextValidatePass.
AWAIT_KEYWORD: ('ЖДАТЬ' | 'AWAIT');
RECORD_KEYWORD: 'РЕКОРД' | 'RECORD';
ENDRECORD_KEYWORD: 'КОНЕЦРЕКОРДА' | 'ENDRECORD';
CASE_KEYWORD: 'ВЫБОР' | 'CASE';
WHEN_KEYWORD: 'КОГДА' | 'WHEN';
ENDCASE_KEYWORD: 'КОНЕЦВЫБОРА' | 'ENDCASE';

fragment LETTER: [\p{Letter}] | '_';
IDENTIFIER : LETTER (LETTER | DIGIT)*;

UNKNOWN: . -> channel(HIDDEN);

mode PREPROCESSOR_MODE;

PREPROC_EXCLAMATION_MARK: '!';
PREPROC_LPAREN: LPAREN;
PREPROC_RPAREN: RPAREN;

PREPROC_STRING: '"' (~["\n\r])* '"';
PREPROC_NATIVE: 'NATIVE';
PREPROC_STACK: 'STACK';
PREPROC_REGION: ('ОБЛАСТЬ' | 'REGION') -> pushMode(REGION_MODE);
PREPROC_END_REGION: 'КОНЕЦОБЛАСТИ' | 'ENDREGION';
PREPROC_NOT_KEYWORD: NOT_KEYWORD;
PREPROC_OR_KEYWORD: OR_KEYWORD;
PREPROC_AND_KEYWORD: AND_KEYWORD;
PREPROC_IF_KEYWORD: IF_KEYWORD;
PREPROC_THEN_KEYWORD: THEN_KEYWORD;
PREPROC_ELSIF_KEYWORD: ELSIF_KEYWORD;
PREPROC_ENDIF_KEYWORD: ENDIF_KEYWORD;
PREPROC_ELSE_KEYWORD: ELSE_KEYWORD;

PREPROC_MOBILEAPPCLIENT_SYMBOL: 'МОБИЛЬНОЕПРИЛОЖЕНИЕКЛИЕНТ' | 'MOBILEAPPCLIENT';
PREPROC_MOBILEAPPSERVER_SYMBOL: 'МОБИЛЬНОЕПРИЛОЖЕНИЕСЕРВЕР' | 'MOBILEAPPSERVER';
PREPROC_MOBILECLIENT_SYMBOL: 'МОБИЛЬНЫЙКЛИЕНТ' | 'MOBILECLIENT';
PREPROC_THICKCLIENTORDINARYAPPLICATION_SYMBOL: 'ТОЛСТЫЙКЛИЕНТОБЫЧНОЕПРИЛОЖЕНИЕ' | 'THICKCLIENTORDINARYAPPLICATION';
PREPROC_THICKCLIENTMANAGEDAPPLICATION_SYMBOL: 'ТОЛСТЫЙКЛИЕНТУПРАВЛЯЕМОЕПРИЛОЖЕНИЕ' | 'THICKCLIENTMANAGEDAPPLICATION';
PREPROC_EXTERNALCONNECTION_SYMBOL: 'ВНЕШНЕЕСОЕДИНЕНИЕ' | 'EXTERNALCONNECTION';
PREPROC_THINCLIENT_SYMBOL: 'ТОНКИЙКЛИЕНТ' | 'THINCLIENT';
PREPROC_WEBCLIENT_SYMBOL: 'ВЕБКЛИЕНТ' | 'WEBCLIENT';
PREPROC_ATCLIENT_SYMBOL: 'НАКЛИЕНТЕ' | 'ATCLIENT';
PREPROC_CLIENT_SYMBOL: 'КЛИЕНТ' | 'CLIENT';
PREPROC_ATSERVER_SYMBOL: 'НАСЕРВЕРЕ' | 'ATSERVER';
PREPROC_SERVER_SYMBOL: 'СЕРВЕР' | 'SERVER';
PREPROC_MOBILE_STANDALONE_SERVER: 'МОБИЛЬНЫЙАВТОНОМНЫЙСЕРВЕР' | 'MOBILESTANDALONESERVER';

PREPROC_LINUX   : 'LINUX';
PREPROC_WINDOWS : 'WINDOWS';
PREPROC_MACOS   : 'MACOS';

PREPROC_IDENTIFIER : IDENTIFIER;

PREPROC_WHITE_SPACE: [ \t\f]+ -> channel(HIDDEN), type(WHITE_SPACE);
PREPROC_LINE_COMMENT: LINE_COMMENT -> channel(HIDDEN), type(LINE_COMMENT);
PREPROC_NEWLINE: '\r'?'\n' -> popMode, channel(HIDDEN);

PREPROC_ANY: ~[\r\n];

mode ANNOTATION_MODE;
ANNOTATION_ATSERVERNOCONTEXT_SYMBOL: ('НАСЕРВЕРЕБЕЗКОНТЕКСТА' | 'ATSERVERNOCONTEXT') -> popMode;
ANNOTATION_ATCLIENTATSERVERNOCONTEXT_SYMBOL: ('НАКЛИЕНТЕНАСЕРВЕРЕБЕЗКОНТЕКСТА' | 'ATCLIENTATSERVERNOCONTEXT') -> popMode;
ANNOTATION_ATCLIENTATSERVER_SYMBOL: ('НАКЛИЕНТЕНАСЕРВЕРЕ' | 'ATCLIENTATSERVER') -> popMode;
ANNOTATION_ATCLIENT_SYMBOL: ('НАКЛИЕНТЕ' | 'ATCLIENT') -> popMode;
ANNOTATION_ATSERVER_SYMBOL: ('НАСЕРВЕРЕ' | 'ATSERVER') -> popMode;
ANNOTATION_BEFORE_SYMBOL: ('ПЕРЕД' | 'BEFORE') -> popMode;
ANNOTATION_AFTER_SYMBOL: ('ПОСЛЕ' | 'AFTER') -> popMode;
ANNOTATION_AROUND_SYMBOL: ('ВМЕСТО' | 'AROUND') -> popMode;
ANNOTATION_CHANGEANDVALIDATE_SYMBOL: ('ИЗМЕНЕНИЕИКОНТРОЛЬ' | 'CHANGEANDVALIDATE') -> popMode;
ANNOTATION_CUSTOM_SYMBOL: IDENTIFIER -> popMode;
ANNOTATION_WHITE_SPACE: WHITE_SPACE -> channel(HIDDEN), type(WHITE_SPACE);
ANNOTATION_UNKNOWN: UNKNOWN -> channel(HIDDEN);

mode LABEL_MODE;
LABEL_IDENTIFIER : IDENTIFIER -> type(IDENTIFIER), popMode;

mode REGION_MODE;
REGION_WHITE_SPACE: PREPROC_WHITE_SPACE -> channel(HIDDEN), type(WHITE_SPACE);
REGION_IDENTIFIER : IDENTIFIER -> type(PREPROC_IDENTIFIER), popMode;

mode DOT_MODE;
// Перевод строки и комментарии — для обращения, перенесённого на следующую строку после точки.
DOT_WHITE_SPACE: WHITE_SPACE -> channel(HIDDEN), type(WHITE_SPACE);
DOT_LINE_COMMENT: LINE_COMMENT -> channel(HIDDEN), type(LINE_COMMENT);
DOT_BLOCK_COMMENT: BLOCK_COMMENT -> channel(HIDDEN), type(BLOCK_COMMENT);
DOT_IDENTIFIER : IDENTIFIER -> type(IDENTIFIER), popMode;

mode PREPROC_DELETE_MODE;
PREPROC_ENDDELETE
    : '#' [ \t]* ('КОНЕЦУДАЛЕНИЯ' | 'ENDDELETE')
    -> popMode, channel(PREPROC_DELETE_CHANNEL);
PREPROC_DELETE_WHITE_SPACE: PREPROC_WHITE_SPACE -> channel(HIDDEN), type(WHITE_SPACE);
PREPROC_DELETE_LINE_COMMENT: LINE_COMMENT -> channel(HIDDEN), type(LINE_COMMENT);
PREPROC_DELETE_NEWLINE: PREPROC_NEWLINE -> channel(HIDDEN), type(PREPROC_NEWLINE);
PREPROC_DELETE_ANY: . -> channel(PREPROC_DELETE_CHANNEL);

mode ASYNC_MODE;
Async_LINE_COMMENT: LINE_COMMENT -> type(LINE_COMMENT), channel(HIDDEN);
Async_BLOCK_COMMENT: BLOCK_COMMENT -> type(BLOCK_COMMENT), channel(HIDDEN);
Async_WHITE_SPACE: WHITE_SPACE -> type(WHITE_SPACE), channel(HIDDEN);

// separators
Async_DOT: DOT { onDot(); };
Async_LBRACK: LBRACK -> type(LBRACK);
Async_RBRACK: RBRACK -> type(RBRACK);
Async_LPAREN: LPAREN -> type(LPAREN);
Async_RPAREN: RPAREN -> type(RPAREN);
Async_COLON: COLON -> type(COLON);
Async_SEMICOLON: SEMICOLON -> type(SEMICOLON);
Async_COMMA: COMMA -> type(COMMA);
Async_ASSIGN: ASSIGN -> type(ASSIGN);
Async_PLUS: PLUS -> type(PLUS);
Async_MINUS: MINUS -> type(MINUS);
Async_LESS_OR_EQUAL: LESS_OR_EQUAL -> type(LESS_OR_EQUAL);
Async_NOT_EQUAL: NOT_EQUAL -> type(NOT_EQUAL);
Async_LESS: LESS -> type(LESS);
Async_GREATER_OR_EQUAL: GREATER_OR_EQUAL -> type(GREATER_OR_EQUAL);
Async_GREATER: GREATER -> type(GREATER);
Async_MUL: MUL -> type(MUL);
Async_QUOTIENT: QUOTIENT -> type(QUOTIENT);
Async_MODULO: MODULO -> type(MODULO);
Async_QUESTION: QUESTION -> type(QUESTION);
Async_QUESTION_QUESTION: QUESTION_QUESTION -> type(QUESTION_QUESTION);
Async_QUESTION_DOT: QUESTION_DOT -> type(QUESTION_DOT);
Async_AMPERSAND: AMPERSAND -> type(AMPERSAND), pushMode(ANNOTATION_MODE);
Async_PREPROC_DELETE: PREPROC_DELETE ->
    type(PREPROC_DELETE),
    pushMode(PREPROC_DELETE_MODE),
    channel(PREPROC_DELETE_CHANNEL);
Async_PREPROC_INSERT: PREPROC_INSERT -> type(PREPROC_INSERT), channel(HIDDEN);
Async_PREPROC_ENDINSERT: PREPROC_ENDINSERT -> type(PREPROC_ENDINSERT), channel(HIDDEN);

Async_HASH: HASH -> type(HASH), pushMode(PREPROCESSOR_MODE);
Async_BAR: BAR -> type(BAR);
Async_TILDA: TILDA -> type(TILDA), pushMode(LABEL_MODE);

// literals
Async_TRUE: TRUE -> type(TRUE);
Async_FALSE: FALSE -> type(FALSE);
Async_UNDEFINED: UNDEFINED -> type(UNDEFINED);
Async_NULL: NULL -> type(NULL);
Async_DECIMAL: DECIMAL -> type(DECIMAL);
Async_DATETIME: DATETIME -> type(DATETIME);
Async_FLOAT: FLOAT -> type(FLOAT);
Async_STRING: STRING -> type(STRING);
Async_STRINGSTART: STRINGSTART -> type(STRINGSTART);
Async_STRINGTAIL: STRINGTAIL -> type(STRINGTAIL);
Async_STRINGPART: STRINGPART -> type(STRINGPART);

// keywords
Async_PROCEDURE_KEYWORD: PROCEDURE_KEYWORD -> type(PROCEDURE_KEYWORD);
Async_FUNCTION_KEYWORD: FUNCTION_KEYWORD -> type(FUNCTION_KEYWORD);
Async_ENDPROCEDURE_KEYWORD: ENDPROCEDURE_KEYWORD -> type(ENDPROCEDURE_KEYWORD), popMode;
Async_ENDFUNCTION_KEYWORD: ENDFUNCTION_KEYWORD -> type(ENDFUNCTION_KEYWORD), popMode;
Async_EXPORT_KEYWORD: EXPORT_KEYWORD -> type(EXPORT_KEYWORD);
Async_VAL_KEYWORD: VAL_KEYWORD -> type(VAL_KEYWORD);
Async_ENDIF_KEYWORD: ENDIF_KEYWORD -> type(ENDIF_KEYWORD);
Async_ENDDO_KEYWORD: ENDDO_KEYWORD -> type(ENDDO_KEYWORD);
Async_IF_KEYWORD: IF_KEYWORD -> type(IF_KEYWORD);
Async_ELSIF_KEYWORD: ELSIF_KEYWORD -> type(ELSIF_KEYWORD);
Async_ELSE_KEYWORD: ELSE_KEYWORD -> type(ELSE_KEYWORD);
Async_THEN_KEYWORD: THEN_KEYWORD -> type(THEN_KEYWORD);
Async_WHILE_KEYWORD: WHILE_KEYWORD -> type(WHILE_KEYWORD);
Async_DO_KEYWORD: DO_KEYWORD -> type(DO_KEYWORD);
Async_FOR_KEYWORD: FOR_KEYWORD -> type(FOR_KEYWORD);
Async_TO_KEYWORD: TO_KEYWORD -> type(TO_KEYWORD);
Async_EACH_KEYWORD: EACH_KEYWORD -> type(EACH_KEYWORD);
Async_IN_KEYWORD: IN_KEYWORD -> type(IN_KEYWORD);
Async_TRY_KEYWORD: TRY_KEYWORD -> type(TRY_KEYWORD);
Async_EXCEPT_KEYWORD: EXCEPT_KEYWORD -> type(EXCEPT_KEYWORD);
Async_ENDTRY_KEYWORD: ENDTRY_KEYWORD -> type(ENDTRY_KEYWORD);
Async_RETURN_KEYWORD: RETURN_KEYWORD -> type(RETURN_KEYWORD);
Async_CONTINUE_KEYWORD: CONTINUE_KEYWORD -> type(CONTINUE_KEYWORD);
Async_RAISE_KEYWORD: RAISE_KEYWORD -> type(RAISE_KEYWORD);
Async_VAR_KEYWORD: VAR_KEYWORD -> type(VAR_KEYWORD);
Async_NOT_KEYWORD: NOT_KEYWORD -> type(NOT_KEYWORD);
Async_OR_KEYWORD: OR_KEYWORD -> type(OR_KEYWORD);
Async_AND_KEYWORD: AND_KEYWORD -> type(AND_KEYWORD);
Async_NEW_KEYWORD: NEW_KEYWORD -> type(NEW_KEYWORD);
Async_GOTO_KEYWORD: GOTO_KEYWORD -> type(GOTO_KEYWORD);
Async_BREAK_KEYWORD: BREAK_KEYWORD -> type(BREAK_KEYWORD);
Async_EXECUTE_KEYWORD: EXECUTE_KEYWORD -> type(EXECUTE_KEYWORD);
Async_ADDHANDLER_KEYWORD: ADDHANDLER_KEYWORD -> type(ADDHANDLER_KEYWORD);
Async_REMOVEHANDLER_KEYWORD: REMOVEHANDLER_KEYWORD -> type(REMOVEHANDLER_KEYWORD);
Async_CASE_KEYWORD: CASE_KEYWORD -> type(CASE_KEYWORD);
Async_WHEN_KEYWORD: WHEN_KEYWORD -> type(WHEN_KEYWORD);
Async_ENDCASE_KEYWORD: ENDCASE_KEYWORD -> type(ENDCASE_KEYWORD);

// P3-1: сам AWAIT_KEYWORD теперь объявлен в default mode (одно правило на
// все режимы — ANTLR не даёт дублировать имя), здесь только алиас, как у TRUE/FALSE.
Async_AWAIT_KEYWORD: AWAIT_KEYWORD -> type(AWAIT_KEYWORD);

// P3-22: интерполяция и структурные литералы внутри `Асинх`-функций.
Async_INTERP_START: 'f' '"' { _interpOuterMode = ASYNC_MODE; PushMode(INTERP_MODE); };
Async_LBRACE: '{' { if (_inInterpExpr) _interpBraces++; } -> type(LBRACE);
Async_RBRACE: '}' { onRBrace(); } -> type(RBRACE);

// всегда в конце мода
Async_IDENTIFIER: IDENTIFIER -> type(IDENTIFIER);
Async_UNKNOWN: UNKNOWN -> type(UNKNOWN);

// P3-22: режим интерполированной строки `f"…"`.
//
//   INTERP_TEXT — текст до `{`, `}` или закрывающей кавычки: `""` — кавычка,
//                 `{{`/`}}` — фигурные скобки (как в C#);
//   INTERP_OPEN — `{`: начало выражения, переключаемся в «обычный» режим
//                 (DEFAULT или ASYNC — откуда пришла строка);
//   INTERP_END  — закрывающая кавычка, возврат в режим-владелец.
mode INTERP_MODE;
INTERP_TEXT: ('""' | '{{' | '}}' | ~["{}\r\n])+;
INTERP_OPEN: '{' { _inInterpExpr = true; _interpBraces = 0; PushMode(_interpOuterMode); };
INTERP_END: '"' { PopMode(); };
INTERP_UNKNOWN: .;
