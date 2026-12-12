using TypedBsl.Compiler.Semantics;

public class PlatformTypeRegistryTests
{
    [Fact]
    public void Registry_Loads_Json_Without_Errors()
    {
        Assert.True(PlatformTypeRegistry.TryGet("Массив", out _));
    }

    [Fact]
    public void Array_Has_Add_And_Count_Methods()
    {
        Assert.True(PlatformTypeRegistry.TryGet("Массив", out var array));
        Assert.True(array.Methods.ContainsKey("Добавить"));
        Assert.True(array.Methods.ContainsKey("Количество"));

        var count = array.Methods["Количество"];
        Assert.Empty(count.Type.Parameters);
        Assert.Equal(TypedBsl.Compiler.Semantics.Type.Number, count.ReturnType);
        Assert.Equal("Количество(): Число", count.Signature);

        var add = array.Methods["Добавить"];
        Assert.Single(add.Type.Parameters);
        Assert.IsType<UnknownType>(add.Type.Parameters[0]);   // "Любое" → Unknown
        Assert.Equal(TypedBsl.Compiler.Semantics.Type.Undefined, add.ReturnType);
        Assert.Single(add.Params);
        Assert.Equal("Значение", add.Params[0].Name);
        Assert.Equal("Добавить(Значение: Любое = Неопределено): Неопределено", add.Signature);
    }

    [Fact]
    public void Query_Execute_Returns_ResultQuery()
    {
        Assert.True(PlatformTypeRegistry.TryGet("Запрос", out var query));
        Assert.True(query.Methods.ContainsKey("Выполнить"));

        var exec = query.Methods["Выполнить"];
        Assert.Empty(exec.Type.Parameters);
        Assert.IsType<NamedType>(exec.ReturnType);
        var rt = (NamedType)exec.ReturnType;
        Assert.Equal("РезультатЗапроса", rt.QualifiedName);
        Assert.Equal("Выполнить(): РезультатЗапроса", exec.Signature);
    }

    [Fact]
    public void ResultQuery_Has_Empty_Method_As_Boolean()
    {
        Assert.True(PlatformTypeRegistry.TryGet("РезультатЗапроса", out var result));
        Assert.True(result.Methods.ContainsKey("Пустой"));

        var empty = result.Methods["Пустой"];
        Assert.Empty(empty.Type.Parameters);
        Assert.IsType<PrimitiveType>(empty.ReturnType);
        var rt = (PrimitiveType)empty.ReturnType;
        Assert.Equal("Boolean", rt.ToString());
        Assert.Equal("Пустой(): Булево", empty.Signature);

    }

    [Fact]
    public void Unknown_Type_Returns_False()
    {
        Assert.False(PlatformTypeRegistry.TryGet("НесуществующийТип", out _));
    }

    // ───────────── version 2: Params / NameEn / Signature ─────────────

    [Fact]
    public void Array_Add_Has_Named_Params()
    {
        Assert.True(PlatformTypeRegistry.TryGet("Массив", out var array));
        var add = array.Methods["Добавить"];
        Assert.Single(add.Params);
        Assert.Equal("Значение", add.Params[0].Name);
        Assert.IsType<UnknownType>(add.Params[0].Type);
        Assert.True(add.Params[0].IsOptional);
        Assert.False(add.Params[0].IsVariadic);
    }

    [Fact]
    public void Array_Insert_Has_Two_Named_Params()
    {
        Assert.True(PlatformTypeRegistry.TryGet("Массив", out var array));
        var insert = array.Methods["Вставить"];
        Assert.Equal(2, insert.Params.Count);
        Assert.Equal("Индекс", insert.Params[0].Name);
        Assert.Equal("Значение", insert.Params[1].Name);
        Assert.Equal("Вставить(Индекс: Число, Значение: Любое = Неопределено): Неопределено", insert.Signature);
    }

    [Fact]
    public void Method_Has_NameEn_And_Kind()
    {
        Assert.True(PlatformTypeRegistry.TryGet("Массив", out var array));
        Assert.Equal("Array", array.NameEn);
        Assert.Equal("class", array.Kind);
        var add = array.Methods["Добавить"];
        Assert.Equal("Add", add.NameEn);
    }
}