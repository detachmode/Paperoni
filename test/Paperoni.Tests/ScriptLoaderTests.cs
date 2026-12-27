using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Paperoni.Ai;
using Xunit.Abstractions;

namespace Paperoni.Tests;

public class TestLogger(ITestOutputHelper outputHelper) : ILogger
{
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        outputHelper.WriteLine(formatter(state, exception));
    }

    public bool IsEnabled(LogLevel logLevel)
    {
        return true;
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
    {
        throw new NotImplementedException();
    }
}

public class TestLogFactory(ITestOutputHelper testOutputHelper) : ILoggerFactory
{
    public void Dispose()
    {
    }

    public ILogger CreateLogger(string categoryName)
    {
        return new TestLogger(testOutputHelper);
    }

    public void AddProvider(ILoggerProvider provider)
    {
    }
}

public class ScriptLoaderTests(ITestOutputHelper testOutputHelper)
{
    private readonly ScriptLoader _loader = new(new TestLogFactory(testOutputHelper));

    private static string CreateScriptFile(string content, string extension = "csx")
    {
        var path = Path.Combine(Path.GetTempPath(), $"test-script-{Guid.NewGuid()}.{extension}");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task LoadAsync_ValidScript_ReturnsPipelineScript()
    {
        var script = """
                     public record TestNote(
                         [property: System.ComponentModel.Description("Title")]
                         string Title,
                         string Summary,
                         string MarkdownBody
                     );

                     var Schema = typeof(TestNote);

                     var Prompt = "Analyse the document.";

                     string GetFilename(TestNote note) => note.Title.Replace(":", " -");

                     string Format(TestNote note) => $"---\ntitle: {note.Title}\n---\n{note.MarkdownBody}";

                     """;
        var path = CreateScriptFile(script);

        try
        {
            var result = await _loader.LoadAsync(path);

            Assert.NotNull(result);
            Assert.NotNull(result.Schema);
            Assert.Equal("Analyse the document.", result.Prompt);
            Assert.NotNull(result.GetFilenameDelegate);
            Assert.NotNull(result.FormatDelegate);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LoadAsync_MissingSchema_ThrowsInvalidPipelineScriptException()
    {
        var script = """
                     var Prompt = "Analyse the document.";

                     Func<object, string> GetFilename = note => "fallback";

                     Func<object, string> Format = note => note.ToString() ?? "";
                     """;
        var path = CreateScriptFile(script);

        try
        {
            var ex = await Assert.ThrowsAsync<InvalidPipelineScriptException>(() => _loader.LoadAsync(path));
            Assert.Equal("Invalid Pipeline script: Schema variable must be set", ex.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LoadAsync_MissingPrompt_ThrowsInvalidPipelineScriptException()
    {
        var script = """
                     public record TestNote(string Title);

                     var Schema = typeof(TestNote);

                     string GetFilename(TestNote note) => note.Title;

                     string Format(TestNote note) => note.Title;
                     """;
        var path = CreateScriptFile(script);

        try
        {
            var ex = await Assert.ThrowsAsync<InvalidPipelineScriptException>(() => _loader.LoadAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LoadAsync_MissingGetFilename_ThrowsInvalidPipelineScriptException()
    {
        var script = """
                     public record TestNote(string Title);

                     var Schema = typeof(TestNote);

                     var Prompt = "Analyse.";

                     string Format(TestNote note) => note.Title;
                     """;
        var path = CreateScriptFile(script);

        try
        {
            var ex = await Assert.ThrowsAsync<InvalidPipelineScriptException>(() => _loader.LoadAsync(path));
            Assert.Contains("compile error", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LoadAsync_MissingFormat_ThrowsInvalidPipelineScriptException()
    {
        var script = """
                     public record TestNote(string Title);

                     var Schema = typeof(TestNote);

                     var Prompt = "Analyse.";

                     string GetFilename(TestNote note) => note.Title;
                     """;
        var path = CreateScriptFile(script);

        try
        {
            var ex = await Assert.ThrowsAsync<InvalidPipelineScriptException>(() => _loader.LoadAsync(path));
            Assert.Contains("compile error", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LoadAsync_MissingMultipleConventions_ReportsAllInMessage()
    {
        var script = """
                     var Schema = typeof(string);

                     var Prompt = "Analyse.";
                     """;
        var path = CreateScriptFile(script);

        try
        {
            var ex = await Assert.ThrowsAsync<InvalidPipelineScriptException>(() => _loader.LoadAsync(path));
            Assert.Contains("GetFilename", ex.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LoadAsync_CompileError_ThrowsInvalidPipelineScriptException()
    {
        var script = "this is not valid C#;";
        var path = CreateScriptFile(script);

        try
        {
            var ex = await Assert.ThrowsAsync<InvalidPipelineScriptException>(() => _loader.LoadAsync(path));
            Assert.NotEmpty(ex.Message);
            Assert.Contains("CS", ex.Message);
            Assert.Contains("line 1", ex.Message);
            Assert.Contains("this is not valid C#;", ex.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LoadAsync_NonExistentFile_ThrowsFileNotFoundException()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(() => _loader.LoadAsync("/nonexistent/path/script.csx"));
    }

    [Fact]
    public async Task InvokeGetFilename_ReturnsFilename()
    {
        var script = """
                     public record TestNote(string Title);

                     var Schema = typeof(TestNote);

                     var Prompt = "Analyse.";

                     string GetFilename(TestNote note) => note.Title.Replace(":", " -").Replace("/", "_");

                     string Format(TestNote note) => note.Title;

                     """;
        var path = CreateScriptFile(script);

        try
        {
            var result = await _loader.LoadAsync(path);
            var record = new Dictionary<string, object> { ["Title"] = "2025-06-05 Auto: Werkstatt" };
            var instance = DeserializeToType(record, result.Schema);
            var filename = result.InvokeGetFilename(instance);
            Assert.Equal("2025-06-05 Auto - Werkstatt", filename);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task MarkdownFileSupported()
    {
        var script = """
                     # This is our record
                     this holds data
                     ```cs
                     public record TestNote(string Title);
                     var Schema = typeof(TestNote);

                     var Prompt = "Analyse.";
                     ```
                     # This is our GetFilename function
                     ```cs

                     string GetFilename(TestNote note)
                     {
                         return note.Title + "_FOO";
                     }

                     string Format(TestNote note) => note.Title;
                     ```

                     """;
        var path = CreateScriptFile(script, "md");

        try
        {
            var result = await _loader.LoadAsync(path);
            var record = new Dictionary<string, object> { ["Title"] = "2025-06-05 Car" };
            var instance = DeserializeToType(record, result.Schema);
            var filename = result.InvokeGetFilename(instance);
            Assert.Equal("2025-06-05 Car_FOO", filename);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LoadAsync_MarkdownCompileError_ReportsOriginalMarkdownLine()
    {
        var script = """
                     # Intro
                     ```cs
                     public record TestNote(string Title);
                     var Schema = typeof(TestNote)
                     var Prompt = "Analyse.";
                     string GetFilename(TestNote note) => note.Title;
                     string Format(TestNote note) => note.Title;
                     ```
                     """;
        var path = CreateScriptFile(script, "md");

        try
        {
            var ex = await Assert.ThrowsAsync<InvalidPipelineScriptException>(() => _loader.LoadAsync(path));
            Assert.Contains("line 4", ex.Message);
            Assert.Contains("var Schema = typeof(TestNote)", ex.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task InvokeGetFilename_WhenScriptThrows_ReportsLineAndSource()
    {
        var script = """
                     public record TestNote(string Title);

                     var Schema = typeof(TestNote);
                     var Prompt = "Analyse.";

                     string GetFilename(TestNote note)
                     {
                         throw new InvalidOperationException("boom");
                     }

                     string Format(TestNote note) => note.Title;
                     """;
        var path = CreateScriptFile(script);

        try
        {
            var result = await _loader.LoadAsync(path);
            var record = new Dictionary<string, object> { ["Title"] = "x" };
            var instance = DeserializeToType(record, result.Schema);

            var ex = Assert.Throws<InvalidPipelineScriptException>(() => result.InvokeGetFilename(instance));
            Assert.Contains("execution error in GetFilename", ex.Message);
            Assert.Contains("boom", ex.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task InvokeFormat_ReturnsFormattedMarkdown()
    {
        var script = """
                     public record TestNote(string Title, string MarkdownBody);

                     var Schema = typeof(TestNote);

                     var Prompt = "Analyse.";

                     string GetFilename(TestNote note) => note.Title;

                     string Format(TestNote note) => $"---\ntitle: {note.Title}\n---\n{note.MarkdownBody}";

                     """;
        var path = CreateScriptFile(script);

        try
        {
            var result = await _loader.LoadAsync(path);
            var record = new Dictionary<string, object>
            {
                ["Title"] = "2025-06-05 Auto Werkstatt", ["MarkdownBody"] = "Some content"
            };
            var instance = DeserializeToType(record, result.Schema);
            var formatted = result.InvokeFormat(instance);
            Assert.Contains("title: 2025-06-05 Auto Werkstatt", formatted);
            Assert.Contains("Some content", formatted);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LoadAsync_WithGlobals_InjectsUserInstructionsAndCurrentDate()
    {
        var script = """
                     public record TestNote(string Title);

                     var Schema = typeof(TestNote);

                     var Prompt = $"Analyse. Date: {CurrentDate:yyyy-MM-dd} Instructions: {string.Join(" | ", UserInstructions)}";

                     string GetFilename(TestNote note) => note.Title;

                     string Format(TestNote note) => note.Title;

                     """;
        var path = CreateScriptFile(script);

        try
        {
            var globals = new ScriptGlobals(["instruction1", "instruction2"], new DateTime(2025, 6, 5));
            var result = await _loader.LoadAsync(path, globals);
            Assert.Contains("2025-06-05", result.Prompt);
            Assert.Contains("instruction1 | instruction2", result.Prompt);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task InvokeGetFilename_UsingMarkdownHelper()
    {
        var script = """
                     using Paperoni.Ai;

                     public record TestNote(string Title, string? DocumentDate);

                     var Schema = typeof(TestNote);

                     var Prompt = "Analyse.";

                     string GetFilename(TestNote note)
                     {
                         var date = MarkdownHelper.ResolveDate(note.DocumentDate, CurrentDate);
                         return MarkdownHelper.SanitizeFilename($"{date} {note.Title}");
                     }

                     string Format(TestNote note) => note.Title;

                     """;
        var path = CreateScriptFile(script);

        try
        {
            var result = await _loader.LoadAsync(path, new ScriptGlobals([], new DateTime(2025, 6, 10)));
            var record = new Dictionary<string, object> { ["Title"] = "Auto: Werkstatt", ["DocumentDate"] = "2025-06-05" };
            var instance = DeserializeToType(record, result.Schema);
            var filename = result.InvokeGetFilename(instance);
            Assert.Equal("2025-06-05 Auto_ Werkstatt", filename);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static object DeserializeToType(Dictionary<string, object> data, Type type)
    {
        var json = JsonSerializer.Serialize(data);
        return JsonSerializer.Deserialize(json, type)!;
    }

    [Fact]
    public async Task LoadAsync_WithValidate_SetsValidateDelegate()
    {
        var script = """
                     using Paperoni.Ai;

                     public record TestNote(string Title);

                     var Schema = typeof(TestNote);

                     var Prompt = "Analyse.";

                     void Validate(TestNote note, ValidationContext assert)
                     {
                         assert.Assert(!string.IsNullOrWhiteSpace(note.Title), "Title must not be empty");
                     }

                     string GetFilename(TestNote note) => note.Title;

                     string Format(TestNote note) => note.Title;

                     """;
        var path = CreateScriptFile(script);

        try
        {
            var result = await _loader.LoadAsync(path);
            Assert.NotNull(result.ValidateDelegate);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LoadAsync_WithoutValidate_SetsValidateDelegateToNull()
    {
        var script = """
                     public record TestNote(string Title);

                     var Schema = typeof(TestNote);

                     var Prompt = "Analyse.";

                     string GetFilename(TestNote note) => note.Title;

                     string Format(TestNote note) => note.Title;

                     """;
        var path = CreateScriptFile(script);

        try
        {
            var result = await _loader.LoadAsync(path);
            Assert.Null(result.ValidateDelegate);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task InvokeValidate_AllAssertionsPass_DoesNotThrow()
    {
        var script = """
                     using Paperoni.Ai;

                     public record TestNote(string Title, string Importance);

                     var Schema = typeof(TestNote);

                     var Prompt = "Analyse.";

                     void Validate(TestNote note, ValidationContext assert)
                     {
                         assert.Assert(!string.IsNullOrWhiteSpace(note.Title), "Title must not be empty");
                         assert.Assert(note.Importance is "high" or "medium" or "low", "Importance must be high, medium, or low");
                     }

                     string GetFilename(TestNote note) => note.Title;

                     string Format(TestNote note) => note.Title;

                     """;
        var path = CreateScriptFile(script);

        try
        {
            var result = await _loader.LoadAsync(path);
            var record = new Dictionary<string, object> { ["Title"] = "Test", ["Importance"] = "high" };
            var instance = DeserializeToType(record, result.Schema);
            result.InvokeValidate(instance);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task InvokeValidate_AssertionsFail_ThrowsValidationExceptionWithAllFailures()
    {
        var script = """
                     using Paperoni.Ai;

                     public record TestNote(string Title, string Importance, string[] Tags);

                     var Schema = typeof(TestNote);

                     var Prompt = "Analyse.";

                     void Validate(TestNote note, ValidationContext assert)
                     {
                         assert.Assert(!string.IsNullOrWhiteSpace(note.Title), "Title must not be empty");
                         assert.Assert(note.Importance is "high" or "medium" or "low", "Importance must be high, medium, or low");
                         assert.Assert(note.Tags is { Length: >= 3 }, "Tags must have at least 3 items");
                     }

                     string GetFilename(TestNote note) => note.Title;

                     string Format(TestNote note) => note.Title;

                     """;
        var path = CreateScriptFile(script);

        try
        {
            var result = await _loader.LoadAsync(path);
            var record = new Dictionary<string, object>
            {
                ["Title"] = "", ["Importance"] = "invalid", ["Tags"] = new[] { "only-one" }
            };
            var instance = DeserializeToType(record, result.Schema);

            var ex = Assert.Throws<ValidationException>(() => result.InvokeValidate(instance));
            Assert.Equal(3, ex.Failures.Count);
            Assert.Contains(ex.Failures, f => f.Contains("Title must not be empty"));
            Assert.Contains(ex.Failures, f => f.Contains("Importance must be high, medium, or low"));
            Assert.Contains(ex.Failures, f => f.Contains("Tags must have at least 3 items"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task InvokeValidate_NullValidateDelegate_DoesNotThrow()
    {
        var script = """
                     public record TestNote(string Title);

                     var Schema = typeof(TestNote);

                     var Prompt = "Analyse.";

                     string GetFilename(TestNote note) => note.Title;

                     string Format(TestNote note) => note.Title;

                     """;
        var path = CreateScriptFile(script);

        try
        {
            var result = await _loader.LoadAsync(path);
            var record = new Dictionary<string, object> { ["Title"] = "Test" };
            var instance = DeserializeToType(record, result.Schema);
            result.InvokeValidate(instance);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LoadAsync_MalformedValidate_ThrowsInvalidPipelineScriptException()
    {
        var script = """
                     using Paperoni.Ai;

                     public record TestNote(string Title);

                     var Schema = typeof(TestNote);

                     var Prompt = "Analyse.";

                     void Validate(TestNote note, ValidationContext assert)
                     {
                         assert.Assert(note.Title != "", "Title required"  // missing closing paren
                     }

                     string GetFilename(TestNote note) => note.Title;

                     string Format(TestNote note) => note.Title;

                     """;
        var path = CreateScriptFile(script);

        try
        {
            var ex = await Assert.ThrowsAsync<InvalidPipelineScriptException>(() => _loader.LoadAsync(path));
            Assert.Contains("compile error", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task DefaultPipeline_LoadsValidatesAndFormatsAiResponse()
    {
        var defaultPipelinePath = Path.Combine(AppContext.BaseDirectory, "defaultPipeline.csx");
        var script = await _loader.LoadAsync(defaultPipelinePath, new ScriptGlobals([], new DateTime(2026, 6, 5)));

        Assert.Equal("AiResponse", script.Schema.Name);
        Assert.NotNull(script.ValidateDelegate);

        var fields = new Dictionary<string, object?>
        {
            ["Title"] = "Smith Auto Repair Invoice",
            ["Tags"] = new[] { "invoice", "car repair", "paid" },
            ["DocumentType"] = "Invoice",
            ["Counterparty"] = "Smith: Auto & Co",
            ["DocumentDate"] = "2025-03-12",
            ["Importance"] = "Medium",
            ["Area"] = " vehicles ",
            ["Amount"] = 249.5m,
            ["MarkdownBody"] = "# Summary\nBrake pad replacement."
        };
        var valid = DeserializeToType(fields!, script.Schema);

        script.InvokeValidate(valid);
        Assert.Equal("2025-03-12 Vehicles Smith Auto Repair Invoice", script.InvokeGetFilename(valid));

        var formatted = script.InvokeFormat(valid);
        Assert.Contains("counterparty: \"Smith: Auto & Co\"", formatted);
        Assert.Contains("importance: medium", formatted);
        Assert.Contains("document_date: 2025-03-12", formatted);
        Assert.Contains("amount: 249.50", formatted);
        Assert.Contains("  - \"[[Vehicles]]\"", formatted);
        Assert.Contains("  - \"car-repair\"", formatted);

        fields["DocumentDate"] = null;
        fields["Amount"] = null;
        var undated = DeserializeToType(fields!, script.Schema);
        script.InvokeValidate(undated);
        var note = script.InvokeFormat(undated);
        Assert.Equal("2026-06-05 Vehicles Smith Auto Repair Invoice", script.InvokeGetFilename(undated));
        Assert.Contains("pdf: \"[[2026-06-05 Vehicles Smith Auto Repair Invoice.pdf]]\"", note);
        Assert.DoesNotContain("document_date:", note);
        Assert.DoesNotContain("amount:", note);

        var schema = ChatResponseFormat.ForJsonSchema(script.Schema).Schema!.Value;
        var importance = schema.GetProperty("properties").EnumerateObject()
            .Single(p => p.Name.Equals("Importance", StringComparison.OrdinalIgnoreCase)).Value;
        Assert.Equal(new[] { "high", "medium", "low" },
            importance.GetProperty("enum").EnumerateArray().Select(value => value.GetString()));

        fields["Importance"] = "urgent";
        Assert.Throws<JsonException>(() => DeserializeToType(fields!, script.Schema));
        fields["Importance"] = 1;
        Assert.Throws<JsonException>(() => DeserializeToType(fields!, script.Schema));
        fields.Remove("Importance");
        Assert.Throws<JsonException>(() => DeserializeToType(fields!, script.Schema));

        fields["Importance"] = "low";
        fields["DocumentDate"] = "05/06/2026";
        fields["Area"] = "UnknownArea";
        fields["Amount"] = -1m;
        var invalid = DeserializeToType(fields!, script.Schema);
        var ex = Assert.Throws<ValidationException>(() => script.InvokeValidate(invalid));
        Assert.Equal(3, ex.Failures.Count);
    }
}
