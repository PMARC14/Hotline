using System.Net;
using System.Text;
using Hotline.Core.Backends.Api;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Backends;

public class ModelListParsersTests
{
    [Fact]
    public void Agy_lines_are_id_tab_label()
        => Assert.Equal(
            [new ModelInfo("gemini-3.8-flash-high", "Gemini 3.8 Flash (High)"), new ModelInfo("claude-sonnet-4-6", "Claude Sonnet 4.6 (Thinking)")],
            ModelListParsers.Agy("Fetching available models...\ngemini-3.8-flash-high\tGemini 3.8 Flash (High)\r\nclaude-sonnet-4-6\tClaude Sonnet 4.6 (Thinking)\n\n"));

    [Fact]
    public void OpenAi_data_ids_sorted()
        => Assert.Equal(["a-model", "b-model"],
            ModelListParsers.OpenAi("""{"object":"list","data":[{"id":"b-model"},{"id":"a-model"}]}""").Select(m => m.Id));

    [Fact]
    public void Gemini_keeps_generate_content_models_without_prefix()
    {
        var models = ModelListParsers.Gemini("""
            {"models":[
              {"name":"models/gemini-3.8-flash","displayName":"Gemini 3.8 Flash","supportedGenerationMethods":["generateContent","countTokens"]},
              {"name":"models/text-embedding-005","displayName":"Embedding","supportedGenerationMethods":["embedContent"]}]}
            """);
        Assert.Equal([new ModelInfo("gemini-3.8-flash", "Gemini 3.8 Flash")], models);
    }

    [Fact]
    public void Anthropic_ids_with_display_names()
        => Assert.Equal([new ModelInfo("claude-x", "Claude X")],
            ModelListParsers.Anthropic("""{"data":[{"id":"claude-x","display_name":"Claude X","type":"model"}],"has_more":false}"""));

    [Fact]
    public void Malformed_json_is_a_model_list_error()
        => Assert.Throws<ModelListException>(() => ModelListParsers.OpenAi("<html>not json</html>"));

    [Fact]
    public void Parsers_skip_entries_with_null_or_wrong_typed_fields()
    {
        Assert.Equal(["ok"], ModelListParsers.OpenAi("""{"data":[{"id":null},{"id":5},"x",null,{"id":"ok"}]}""").Select(m => m.Id));
        var gemini = ModelListParsers.Gemini("""
            {"models":[
              {"name":null,"supportedGenerationMethods":["generateContent"]},
              {"name":7,"supportedGenerationMethods":["generateContent"]},
              {"name":"models/a","displayName":3,"supportedGenerationMethods":["generateContent"]},
              {"name":"models/b","supportedGenerationMethods":null},
              {"name":"models/c","supportedGenerationMethods":"generateContent"},
              null]}
            """);
        Assert.Equal([new ModelInfo("a", "a")], gemini);
        Assert.Equal([new ModelInfo("m", "m")], ModelListParsers.Anthropic("""{"data":[{"id":null},{"id":"m","display_name":null},{"display_name":"x"}]}"""));
    }
}
