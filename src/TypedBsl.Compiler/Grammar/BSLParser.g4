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
parser grammar BSLParser;

options {
    tokenVocab = BSLLexer;
}

// ROOT
// P1-6: `Перем` допускается и ПОСЛЕ Record'ов (Records — в type-namespace, поэтому
// `Рекорд X(…)` + `Перем X` — легальная пара: одноимённые тип и переменная).
// Альтернатива `preprocessor` идёт первой, чтобы директивы (`#Область` и т.п.)
// по-прежнему разбирались как отдельные элементы верхнего уровня, а не
// приклеивались к `moduleVar` (см. moduleVar: (preprocessor | …)* VAR_KEYWORD …).
file: shebang? moduleAnnotations? (preprocessor | moduleVars | recordDeclaration | aliasDeclaration)* (fileCodeBlockBeforeSub subs)? fileCodeBlock EOF;

// moduleAnnotations
preproc_native   : HASH PREPROC_NATIVE;
preproc_stack    : HASH PREPROC_STACK;

moduleAnnotations
    :
     (preproc_native | preproc_stack)+
    ;

// preprocessor
shebang          : HASH PREPROC_EXCLAMATION_MARK (PREPROC_ANY | PREPROC_IDENTIFIER)*;

regionStart      : PREPROC_REGION regionName;
regionEnd        : PREPROC_END_REGION;
regionName       : PREPROC_IDENTIFIER;

preproc_if       : PREPROC_IF_KEYWORD preproc_expression PREPROC_THEN_KEYWORD;
preproc_elsif    : PREPROC_ELSIF_KEYWORD preproc_expression PREPROC_THEN_KEYWORD;
preproc_else     : PREPROC_ELSE_KEYWORD;
preproc_endif    : PREPROC_ENDIF_KEYWORD;

preproc_expression
    : ( PREPROC_NOT_KEYWORD? (PREPROC_LPAREN preproc_expression PREPROC_RPAREN ) )
    | preproc_logicalExpression
    ;
preproc_logicalOperand
    : (PREPROC_LPAREN PREPROC_NOT_KEYWORD? preproc_logicalOperand PREPROC_RPAREN)
    | (PREPROC_NOT_KEYWORD? preproc_symbol)
    | (PREPROC_LPAREN preproc_logicalExpression PREPROC_RPAREN)
    ;
preproc_logicalExpression
    : preproc_logicalOperand (preproc_boolOperation preproc_logicalOperand)*
    ;
preproc_symbol
    : PREPROC_CLIENT_SYMBOL
    | PREPROC_ATCLIENT_SYMBOL
    | PREPROC_SERVER_SYMBOL
    | PREPROC_ATSERVER_SYMBOL
    | PREPROC_MOBILEAPPCLIENT_SYMBOL
    | PREPROC_MOBILEAPPSERVER_SYMBOL
    | PREPROC_MOBILECLIENT_SYMBOL
    | PREPROC_THICKCLIENTORDINARYAPPLICATION_SYMBOL
    | PREPROC_THICKCLIENTMANAGEDAPPLICATION_SYMBOL
    | PREPROC_EXTERNALCONNECTION_SYMBOL
    | PREPROC_THINCLIENT_SYMBOL
    | PREPROC_WEBCLIENT_SYMBOL
    | PREPROC_MOBILE_STANDALONE_SERVER
    | PREPROC_LINUX
    | PREPROC_WINDOWS
    | PREPROC_MACOS
    | preproc_unknownSymbol
    ;
preproc_unknownSymbol
    : PREPROC_IDENTIFIER
    ;
preproc_boolOperation
    : PREPROC_OR_KEYWORD
    | PREPROC_AND_KEYWORD
    ;

preprocessor
    : HASH
      (regionStart
        | regionEnd
        | preproc_if
        | preproc_elsif
        | preproc_else
        | preproc_endif
      )
    ;

// compiler directives
compilerDirectiveSymbol
    : ANNOTATION_ATSERVERNOCONTEXT_SYMBOL
    | ANNOTATION_ATCLIENTATSERVERNOCONTEXT_SYMBOL
    | ANNOTATION_ATCLIENTATSERVER_SYMBOL
    | ANNOTATION_ATCLIENT_SYMBOL
    | ANNOTATION_ATSERVER_SYMBOL
    ;

compilerDirective
    : AMPERSAND compilerDirectiveSymbol
    ;

// annotations
annotationName
    : ANNOTATION_CUSTOM_SYMBOL
    | ANNOTATION_BEFORE_SYMBOL
    | ANNOTATION_AFTER_SYMBOL
    | ANNOTATION_AROUND_SYMBOL
    | ANNOTATION_CHANGEANDVALIDATE_SYMBOL
    ;
annotationParamName
    : IDENTIFIER
    ;
annotation
    : AMPERSAND annotationName annotationParams?
    ;
annotationParams
    : LPAREN
      (
        annotationParam
        (COMMA annotationParam)*
      )?
      RPAREN
    ;
annotationParam
    : (annotationParamName (ASSIGN annotationParamValue)?)
    | annotationParamValue
    ;
annotationParamValue
    : constValue
    | annotation
    ;

// types
qualifiedName    : typeNamePart (DOT typeNamePart)*;
typeNamePart     : IDENTIFIER | UNDEFINED | NULL;

typeArgs         : '<' typeExprList '>';
typeParams       : '<' typeParam (COMMA typeParam)* '>';
typeParam        : IDENTIFIER (COLON typeExpr)?;
typeExpr         : typeExprSimple (BAR typeExprSimple)*;
// P2-15g: `STRING` — имя поля строковым литералом в аргументах конструкторов
// производных Record'ов (`БезПолей<Point, "А">`). Само по себе типом не
// является: семантика ругается на литерал в обычной позиции типа.
// P3-14: `T?` — сахар для `T | Неопределено` (по аналогии с TS `T | undefined`).
// `QUESTION?` висит на всём typeExprSimple, поэтому работает и для `Массив<Число>?`,
// и для `(A | B)?`: приоритет — выше `BAR`, т.е. `A | B?` = `A | (B | Неопределено)`.
typeExprSimple   : ( qualifiedName typeArgs?
                   | STRING
                   | LPAREN typeExprList? RPAREN ARROW typeExpr
                   | LBRACE structTypeFieldList? RBRACE
                   | LPAREN typeExpr RPAREN
                   ) QUESTION?
                 ;
typeExprList     : typeExpr (COMMA typeExpr)*;

structTypeFieldList : structTypeField (COMMA structTypeField)*;
structTypeField     : (IDENTIFIER | STRING) COLON typeExpr;

// lambdas
lambdaExpr       : LPAREN lambdaParamList? RPAREN ARROW (expression | lambdaBlock)
                 | IDENTIFIER ARROW (expression | lambdaBlock)
                 ;

lambdaBlock      : LBRACE statement* RBRACE;

lambdaParamList  : lambdaParam (COMMA lambdaParam)*;
lambdaParam      : IDENTIFIER (COLON typeExpr)?;

// case (pattern matching)
caseExpr         : CASE_KEYWORD expression caseBranch+ caseElseBranch? ENDCASE_KEYWORD;
// P2-2c: or-pattern — `Когда A | B => ...` (одна ветка, несколько альтернатив).
// P2-2b: guard — `Когда Ok Если X.Value > 0 => ...` (доп. условие после паттерна).
caseBranch       : WHEN_KEYWORD caseOrPattern caseGuard? ARROW expression;
caseOrPattern    : casePattern (BAR casePattern)*;
caseGuard        : IF_KEYWORD expression;
caseElseBranch   : ELSE_KEYWORD ARROW expression;
casePattern      : constValue | qualifiedName;

// inline array
arrayLiteral     : LBRACK (arrayElement (COMMA arrayElement)*)? RBRACK;
arrayElement     : ELLIPSIS? expression;

// inline struct
structLiteral    : LBRACE (structField (COMMA structField)*)? RBRACE;
structField      : (IDENTIFIER | STRING) COLON expression
                 | ELLIPSIS expression
                 ;

// record
// Две формы объявления:
//   `Рекорд Point(X: Число, Y: Число)` — обычный Record, поля перечислены;
//   `Рекорд ПолныйКонтакт = Расширить<ДанныеОСтране, {УчастникЕАЭС: Булево}>` —
//   именованный производный Record (P2-15h): схема берётся из выражения типа
//   (`Расширить` / `ТолькоПоля` / `БезПолей` / имя другого Record'а).
// В теле Record'а — `Функция` или `Процедура` (P3-8: void-методы).
recordDeclaration : RECORD_KEYWORD IDENTIFIER typeParams?
                    (LPAREN paramList? RPAREN | ASSIGN typeExpr) EXPORT_KEYWORD?
                    ((function | procedure)* ENDRECORD_KEYWORD)?
                    SEMICOLON?;

// P-2 (zod): union-алиас типа — `Псевдоним Схема = Zod_Объект | Zod_Массив;`.
//
// `Псевдоним` — «мягкое» ключевое слово: отдельного токена в лексере НЕТ,
// иначе сломались бы `Перем Псевдоним;`, `С.Псевдоним`, параметр с именем
// `Псевдоним` (поле платформенных типов). Объявление распознаётся по паре
// `IDENTIFIER IDENTIFIER` в начале (такой последовательности нет ни в одном
// другом объявлении/инструкции верхнего уровня); текст первого слова
// проверяет AstBuilder — «Псевдоним»/«Alias».
aliasDeclaration : IDENTIFIER IDENTIFIER typeParams? ASSIGN typeExpr EXPORT_KEYWORD? SEMICOLON?;

// vars
var_name         : IDENTIFIER;

moduleVars       : moduleVar+;
moduleVar        : (preprocessor | compilerDirective | annotation)* VAR_KEYWORD moduleVarsList SEMICOLON?;
moduleVarsList   : moduleVarDeclaration (COMMA moduleVarDeclaration)*;
moduleVarDeclaration: var_name (COLON typeExpr)? EXPORT_KEYWORD?;

subVars          : subVar+;
subVar           : (preprocessor | compilerDirective | annotation)* VAR_KEYWORD subVarsList SEMICOLON?;
subVarsList      : subVarDeclaration (COMMA subVarDeclaration)*;
subVarDeclaration: var_name (COLON typeExpr)?;

// subs
subName          : IDENTIFIER;

subs             : sub+;
sub              : procedure | function;
procedure        : procDeclaration subCodeBlock ENDPROCEDURE_KEYWORD;
function         : funcDeclaration subCodeBlock ENDFUNCTION_KEYWORD;
procDeclaration  : (preprocessor | compilerDirective | annotation)* ASYNC_KEYWORD? PROCEDURE_KEYWORD subName typeParams? LPAREN paramList? RPAREN EXPORT_KEYWORD?;
funcDeclaration  : (preprocessor | compilerDirective | annotation)* ASYNC_KEYWORD? FUNCTION_KEYWORD subName typeParams? LPAREN paramList? RPAREN (COLON typeExpr)? EXPORT_KEYWORD?;
subCodeBlock     : subVars? codeBlock;

// statements
continueStatement : CONTINUE_KEYWORD;
breakStatement    : BREAK_KEYWORD;
raiseStatement    : RAISE_KEYWORD (doCall | expression)?;
ifStatement
    : ifBranch elsifBranch* elseBranch? ENDIF_KEYWORD
    ;
ifBranch
    : IF_KEYWORD expression THEN_KEYWORD codeBlock
    ;
elsifBranch
    : ELSIF_KEYWORD expression THEN_KEYWORD codeBlock
    ;
elseBranch
    : ELSE_KEYWORD codeBlock
    ;
whileStatement    : WHILE_KEYWORD expression DO_KEYWORD codeBlock ENDDO_KEYWORD;
forStatement      : FOR_KEYWORD IDENTIFIER ASSIGN expression TO_KEYWORD expression DO_KEYWORD codeBlock ENDDO_KEYWORD;
forEachStatement  : FOR_KEYWORD EACH_KEYWORD IDENTIFIER IN_KEYWORD expression DO_KEYWORD codeBlock ENDDO_KEYWORD;
tryStatement      : TRY_KEYWORD tryCodeBlock EXCEPT_KEYWORD exceptCodeBlock ENDTRY_KEYWORD;
returnStatement   : RETURN_KEYWORD expression?;
executeStatement  : EXECUTE_KEYWORD (doCall | callParamList);
callStatement     : ((IDENTIFIER | globalMethodCall) modifier* (accessCall | incompleteAccess)) | globalMethodCall;
waitStatement     : waitExpression;

labelName         : IDENTIFIER;
label             : TILDA labelName COLON;
gotoStatement     : GOTO_KEYWORD TILDA labelName;

letStatement      : IDENTIFIER COLON typeExpr ASSIGN expression;

tryCodeBlock :  codeBlock;
exceptCodeBlock : codeBlock;

event
    : expression
    ;

handler
    : expression
    ;
addHandlerStatement
    : ADDHANDLER_KEYWORD event COMMA handler
    ;
removeHandlerStatement
    : REMOVEHANDLER_KEYWORD event COMMA handler
    ;

ternaryOperator   : QUESTION LPAREN expression COMMA expression COMMA expression RPAREN;
waitExpression    : AWAIT_KEYWORD expression;

// main
fileCodeBlockBeforeSub
    : codeBlock
    ;
fileCodeBlock
    : codeBlock
    ;
codeBlock        : (statement | preprocessor)*;
numeric          : FLOAT | DECIMAL;
paramList        : param (COMMA param)*;
param            : (annotation)* VAL_KEYWORD? IDENTIFIER (COLON typeExpr)? (ASSIGN defaultValue)?;
defaultValue     : constValue;
constValue       : (MINUS | PLUS)? numeric | string | TRUE | FALSE | UNDEFINED | NULL | DATETIME;
multilineString  : STRINGSTART (STRINGPART | BAR | preprocessor)* STRINGTAIL;
string           : (STRING | multilineString)+;
// P3-22: интерполированная строка `f"…{Выражение}…"` — текст чередуется с
// выражениями; AstBuilder собирает из неё вызов СтрШаблон. В constValue не
// входит: это не константа.
interpolatedString : INTERP_START interpolatedChunk* INTERP_END;
interpolatedChunk  : INTERP_TEXT | (INTERP_OPEN expression RBRACE);
statement
     : letStatement
     | (
        (
            ( label (assignment | callStatement | waitStatement | compoundStatement | preprocessor)?)
            |
            (assignment | callStatement | waitStatement | compoundStatement | preprocessor)
        )
        SEMICOLON?
    )
    | SEMICOLON
    ;
assignment       : lValue preprocessor* ASSIGN expression;
callParamList    : callParam (COMMA callParam)*;
callParam        : expression?;
expression       : preprocessor* member (preprocessor* operation preprocessor* member preprocessor*)*;
operation        : PLUS | MINUS | MUL | QUOTIENT | MODULO | boolOperation | compareOperation
                 | QUESTION_QUESTION;
compareOperation : LESS | LESS_OR_EQUAL | GREATER | GREATER_OR_EQUAL | ASSIGN | NOT_EQUAL;
boolOperation    : OR_KEYWORD | AND_KEYWORD;
unaryModifier    : NOT_KEYWORD | MINUS | PLUS;
member
    : unaryModifier?
    (
        caseExpr
        | lambdaExpr
        | constValue
        | interpolatedString
        | complexIdentifier
        | (( LPAREN expression RPAREN ) modifier*)
        | (IDENTIFIER | globalMethodCall)
        | waitExpression
    );
// P3-16: generic-аргументы в `Новый` — `Новый ТаблицаЗначений<Данные>()`,
// `Новый Массив<Число>()`, `Новый Соответствие<Строка, Число>()`.
newExpression    : NEW_KEYWORD qualifiedName typeArgs? doCall? | NEW_KEYWORD doCall;
methodCall       : methodName doCall;
globalMethodCall : methodName doCall;
methodName       : IDENTIFIER;
complexIdentifier: (IDENTIFIER | newExpression | ternaryOperator | globalMethodCall | arrayLiteral | structLiteral) modifier*;
modifier         : accessProperty | accessIndex | accessCall | incompleteAccess
                 | safeAccessCall | safeAccessProperty;
acceptor         : modifier* (accessProperty | accessIndex);
lValue           : (IDENTIFIER | globalMethodCall) acceptor?;
accessCall       : DOT methodCall;
accessIndex      : LBRACK expression RBRACK;
accessProperty   : DOT IDENTIFIER;
// P3-21: опциональная цепочка — `Заказ?.Клиент`, `Заказ?.Оплатить(Сумма)`.
// В lValue/acceptor не входит: присваивание по `?.` запрещено (как в C#).
safeAccessCall     : QUESTION_DOT methodCall;
safeAccessProperty : QUESTION_DOT IDENTIFIER;
incompleteAccess : DOT | DOT_TRAILING;
doCall           : LPAREN callParamList RPAREN;

compoundStatement
    : ifStatement
    | whileStatement
    | forStatement
    | forEachStatement
    | tryStatement
    | returnStatement
    | continueStatement
    | breakStatement
    | raiseStatement
    | executeStatement
    | gotoStatement
    | addHandlerStatement
    | removeHandlerStatement
    ;
