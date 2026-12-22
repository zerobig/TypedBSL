using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Playground.Services;

public sealed class ExampleLoader
{
    private readonly HttpClient _http;

    public ExampleLoader(HttpClient http) => _http = http;

    /// <summary>
    /// Загружает пример из wwwroot/examples/{id}.tbsl.
    /// BaseAddress HttpClient'а указывает на BaseUri приложения
    /// (учитывает /TypedBSL/playground/ при публикации на GitHub Pages).
    /// </summary>
    public async Task<string> LoadAsync(string id)
    {
        try
        {
            return await _http.GetStringAsync("examples/" + id + ".tbsl");
        }
        catch (Exception ex)
        {
            return "// Не удалось загрузить пример '" + id + "': " + ex.Message;
        }
    }
}
