using System.Text.Json;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Platform;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class PlatformFunctionRegistryTests
{
    [Fact]
    public void Registry_Loads_Json_Without_Errors()
    {
        // Если JSON не распарсился, статический конструктор упадёт здесь
        Assert.True(PlatformFunctionRegistry.TryGet("СтрДлина", out _));
    }

    [Fact]
    public void Simple_Function_Has_Correct_Signature()
    {
        Assert.True(PlatformFunctionRegistry.TryGet("СтрДлина", out var pf));
        Assert.Single(pf.Type.Parameters);
        Assert.Equal(TypedBsl.Compiler.Semantics.Types.Type.String, pf.Type.Parameters[0]);
        Assert.Equal(TypedBsl.Compiler.Semantics.Types.Type.Number, pf.Type.Return);
        Assert.False(pf.Variadic);
    }

    [Fact]
    public void Zero_Param_Function()
    {
        Assert.True(PlatformFunctionRegistry.TryGet("ТекущаяДата", out var pf));
        Assert.Empty(pf.Type.Parameters);
        Assert.Equal(TypedBsl.Compiler.Semantics.Types.Type.Date, pf.Type.Return);
    }

    [Fact]
    public void Variadic_Function()
    {
        Assert.True(PlatformFunctionRegistry.TryGet("Макс", out var pf));
        Assert.True(pf.Variadic);
        Assert.Single(pf.Type.Parameters);
        Assert.Equal(TypedBsl.Compiler.Semantics.Types.Type.Number, pf.Type.Parameters[0]);
    }

    [Fact]
    public void Unknown_Function_Returns_False()
    {
        Assert.False(PlatformFunctionRegistry.TryGet("НесуществующаяФункция", out _));
    }

    [Fact]
    public void Lookup_Is_Case_Insensitive()
    {
        Assert.True(PlatformFunctionRegistry.TryGet("стрдлина", out _));
        Assert.True(PlatformFunctionRegistry.TryGet("СТРДЛИНА", out _));
    }

    [Fact]
    public void Ljuboe_Maps_To_Unknown()
    {
        Assert.True(PlatformFunctionRegistry.TryGet("Строка", out var pf));
        Assert.Single(pf.Type.Parameters);
        Assert.IsType<UnknownType>(pf.Type.Parameters[0]);
    }

    // ───────────── P3-9: английские имена платформенных функций ─────────────

    [Fact]
    public void English_Alias_Resolves_To_Same_Entry()
    {
        // `name_en` из platform-functions.json регистрируется алиасом на ту же
        // запись: сигнатура одна, различается только имя.
        Assert.True(PlatformFunctionRegistry.TryGet("СтрДлина", out var ru));
        Assert.True(PlatformFunctionRegistry.TryGet("StrLen", out var en));
        Assert.Same(ru, en);
    }

    [Fact]
    public void English_Alias_Is_Case_Insensitive()
    {
        Assert.True(PlatformFunctionRegistry.TryGet("strlen", out _));
        Assert.True(PlatformFunctionRegistry.TryGet("STRLEN", out _));
    }

    [Fact]
    public void Math_Function_Has_Same_Name_In_Both_Locales()
    {
        // В 1С математические функции называются одинаково (`Sin`/`Sin`):
        // алиас не должен затирать основную запись.
        Assert.True(PlatformFunctionRegistry.TryGet("Sin", out var pf));
        Assert.Equal(TypedBsl.Compiler.Semantics.Types.Type.Number, pf.Type.Return);
    }

    // ───────────── P4-10: валидация platform-functions.json ─────────────

    [Fact]
    public void Platform_Functions_Json_Is_Wellformed()
    {
        using var doc = LoadFunctionsJson();
        var root = doc.RootElement;
        // Схема v3: `functions` + отдельные секции `globalProperties` / `globalEvents`.
        Assert.Equal(3, root.GetProperty("version").GetInt32());

        var problems = new List<string>();
        foreach (var fn in root.GetProperty("functions").EnumerateArray())
        {
            var name = fn.GetProperty("name").GetString();
            if (string.IsNullOrWhiteSpace(name)) { problems.Add("пустое 'name'"); continue; }
            if (string.IsNullOrWhiteSpace(fn.GetProperty("name_en").GetString()))
                problems.Add($"{name}: пустое 'name_en'");
            if (string.IsNullOrWhiteSpace(fn.GetProperty("return").GetString()))
                problems.Add($"{name}: пустое 'return'");
            if (!fn.TryGetProperty("params", out var ps) || ps.ValueKind != JsonValueKind.Array)
            {
                problems.Add($"{name}: нет массива 'params'");
                continue;
            }
            foreach (var p in ps.EnumerateArray())
            {
                var pName = p.GetProperty("name").GetString();
                if (string.IsNullOrWhiteSpace(pName)) problems.Add($"{name}: параметр без 'name'");
                if (!p.TryGetProperty("type", out _)) problems.Add($"{name}: параметр '{pName}' без 'type'");
            }
        }
        Assert.Empty(problems);
    }

    [Fact]
    public void Known_Json_Artifacts_Do_Not_Grow()
    {
        // Генератор из справки 1С (hbk) оставляет два вида артефактов:
        // (1) пустой `type` у параметра — «Любой», типизация его игнорирует
        //     (`TypeConversion.FromName("")` → Unknown), но всё же дыра;
        // (2) необязательный параметр перед обязательным (`ПоказатьЗначение`:
        //     `Значение` идёт после необязательного `Описание`) —
        //     `CountTrailingOptional` считает только хвост, поэтому обязательный
        //     параметр в середине просто не проверяется как обязательный.
        // Оба безопасны, но их число не должно расти при перегенерации JSON.
        using var doc = LoadFunctionsJson();
        var noType = 0;
        var optionalBeforeRequired = 0;
        foreach (var fn in doc.RootElement.GetProperty("functions").EnumerateArray())
        {
            var optional = false;
            foreach (var p in fn.GetProperty("params").EnumerateArray())
            {
                if (!p.TryGetProperty("type", out var typeEl) ||
                    string.IsNullOrWhiteSpace(typeEl.GetString())) noType++;
                if (p.TryGetProperty("optional", out var o) && o.GetBoolean()) optional = true;
                else if (optional) optionalBeforeRequired++;
            }
        }
        Assert.True(noType <= 9, $"параметров без типа: {noType} (было 9)");
        Assert.True(optionalBeforeRequired <= 10,
            $"обязательных параметров после необязательных: {optionalBeforeRequired} (было 10)");
    }

    [Fact]
    public void Every_Json_Function_Is_Queryable_With_Matching_Params()
    {
        using var doc = LoadFunctionsJson();
        var overridden = LoadOverrideNames();
        // В JSON есть записи-дубли (одно имя для разных контекстов, например
        // `Записать`), реестр берёт последнюю — сверяем так же.
        var last = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var fn in doc.RootElement.GetProperty("functions").EnumerateArray())
            last[fn.GetProperty("name").GetString()!] = fn;

        var problems = new List<string>();
        foreach (var (name, fn) in last)
        {
            // Ручные правки (platform-overrides.json) заменяют entry целиком —
            // у них свои параметры, поэтому сверка с JSON тут не работает
            // (проверяются отдельным тестом ниже).
            if (overridden.Contains(name)) continue;
            if (!PlatformFunctionRegistry.TryGet(name, out var pf))
            {
                problems.Add($"{name}: не найдена в реестре");
                continue;
            }
            var expected = fn.GetProperty("params").GetArrayLength();
            if (pf.Params.Count != expected)
                problems.Add($"{name}: параметров в реестре {pf.Params.Count}, в JSON {expected}");
            if (pf.Type.Parameters.Count != expected)
                problems.Add($"{name}: параметров в FunctionType {pf.Type.Parameters.Count}, в JSON {expected}");
            if (string.IsNullOrWhiteSpace(pf.Signature))
                problems.Add($"{name}: пустая Signature");
        }
        Assert.Empty(problems);
    }

    [Fact]
    public void Every_Override_Is_Applied_With_Matching_Params()
    {
        using var doc = LoadJson("platform-overrides.json");
        var problems = new List<string>();
        foreach (var entry in doc.RootElement.GetProperty("functions").EnumerateObject())
        {
            var name = entry.Name;
            if (!PlatformFunctionRegistry.TryGet(name, out var pf))
            {
                problems.Add($"{name}: не найдена в реестре");
                continue;
            }
            var expected = entry.Value.GetProperty("params").GetArrayLength();
            if (pf.Params.Count != expected)
                problems.Add($"{name}: параметров в реестре {pf.Params.Count,3}, в overrides {expected}");
            if (string.IsNullOrWhiteSpace(pf.Signature))
                problems.Add($"{name}: пустая Signature");
        }
        Assert.Empty(problems);
    }

    // ───────────── схема v3: глобальные свойства и события ─────────────

    [Fact]
    public void Global_Properties_Are_Known_Global_Names()
    {
        // Свойства глобального контекста платформы (`Метаданные`, `ПараметрыСеанса`,
        // `ФоновыеЗадания`, ...) — отдельная секция globalProperties схемы v3.
        Assert.True(PlatformFunctionRegistry.IsGlobalProperty("Метаданные"));
        Assert.True(PlatformFunctionRegistry.IsGlobalProperty("ПараметрыСеанса"));
        Assert.False(PlatformFunctionRegistry.IsGlobalProperty("НесуществующееСвойство"));
        Assert.True(PlatformTypeRegistry.IsKnownGlobalName("Метаданные"));

        // Переменные модуля формы платформа не знает: они из оверрайда, а не из артефакта.
        Assert.False(PlatformFunctionRegistry.IsGlobalProperty("ЭтаФорма"));
        Assert.True(PlatformTypeRegistry.IsKnownGlobalName("ЭтаФорма"));

        // Единственное платформенное имя, которого нет в bsl-context, — тоже оверрайд.
        Assert.False(PlatformFunctionRegistry.IsGlobalProperty("ЖурналРегистрации"));
        Assert.True(PlatformTypeRegistry.IsKnownGlobalName("ЖурналРегистрации"));
    }

    [Fact]
    public void Global_Events_Are_Separate_Section_Not_Functions()
    {
        // В схеме v2 глобальные события лежали вперемешку с функциями и
        // типизировались как вызываемые; в v3 это отдельная секция globalEvents.
        Assert.Contains("ПередНачаломРаботыСистемы", PlatformFunctionRegistry.GlobalEvents);
        Assert.False(PlatformFunctionRegistry.TryGet("ПередНачаломРаботыСистемы", out _));
    }

    private static JsonDocument LoadFunctionsJson() => LoadJson("platform-functions.json");

    private static JsonDocument LoadJson(string suffix)
    {
        var assembly = typeof(PlatformFunctionRegistry).Assembly;
        var resource = assembly.GetManifestResourceNames()
            .Single(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        using var stream = assembly.GetManifestResourceStream(resource)!;
        return JsonDocument.Parse(stream);
    }

    private static HashSet<string> LoadOverrideNames()
    {
        using var doc = LoadJson("platform-overrides.json");
        return doc.RootElement.GetProperty("functions").EnumerateObject()
            .Select(p => p.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
