using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Zerus.Core.LocalAI;

/// <summary>
/// An on-device language model (macOS: MLX in <c>ZerusLocalAI</c>; Windows:
/// the Windows AI <c>LanguageModel</c>; scripted fakes in tests). Windows'
/// model has no grammar-constrained decoding, so JSON answers are requested
/// in the prompt and parsed leniently.
/// </summary>
public interface ILocalLanguageModel
{
    /// <param name="schema">A JSON schema the reply must match (constrained decoding where the model supports it), or null for free text.</param>
    Task<string> GenerateAsync(string system, string user, string? schema, CancellationToken cancellation);
}

/// <summary><c>LocalAIPipelineError</c>, with the macOS messages.</summary>
public sealed class LocalAIException(string message) : Exception(message)
{
    public static LocalAIException InvalidOutput() => new("The on-device model returned an unusable answer. Try rephrasing.");

    public static LocalAIException EmptyResult() => new("The on-device model returned nothing. Try rephrasing.");

    public static LocalAIException EditNotApplicable(string reason) => new($"The change couldn't be applied safely ({reason}). Try a more specific instruction.");
}

/// <summary><c>LocalAIPropertyValue</c>: a single value, or a list (<see cref="IsList"/>).</summary>
public sealed record LocalAIPropertyValue(IReadOnlyList<string> Values, bool IsList)
{
    public static LocalAIPropertyValue Text(string value) => new([value], false);

    public static LocalAIPropertyValue List(IReadOnlyList<string> values) => new(values, true);

    public string Display => IsList ? string.Join(", ", Values) : Values.Count > 0 ? Values[0] : string.Empty;
}

public enum LocalAIPropertyKind
{
    Set,
    Remove,
}

public sealed record LocalAIPropertyOperation(LocalAIPropertyKind Kind, string Key, IReadOnlyList<string> Values);

public sealed record LocalAIFindReplace(string Find, string Replace);

public sealed record LocalAIEditResult(IReadOnlyList<LocalAIFindReplace> Edits, string Result);

/// <summary><c>LocalAIIntent</c>: what an Ask request wants.</summary>
public enum LocalAIIntent
{
    Ask,
    Summarize,
    Edit,
}

public sealed record LocalAIAskSource(string Id, string Path, string Content);

/// <summary><c>LocalAIAnswer</c>: the answer, whether the notes contain it,
/// the quoted evidence, cited note paths and whether every quote was found.</summary>
public sealed record LocalAIAnswer(string Answer, bool Found, IReadOnlyList<string> Evidence, IReadOnlyList<string> Sources, bool Verified);

/// <summary><c>LocalAIPrompts</c> and <c>LocalAISchemas</c> (the phase 1 eval
/// winners), with "in the language of …" in place of macOS's
/// NaturalLanguage detection.</summary>
public static class LocalAIPrompts
{
    public const string Route = """
        You classify a request made to a notes app. Choose exactly one intent:
        - ask: a question or search about information in the user's notes.
        - summarize: the user wants a summary of a note or of text.
        - edit: the user wants to change, add to, append, tag, rename, mark done, or create a note.
        The request may be in any language.
        """;

    public const string RouteSchema = """{"type":"object","properties":{"intent":{"type":"string","enum":["ask","summarize","edit"]}},"required":["intent"],"additionalProperties":false}""";

    public const string Ask = """
        You answer questions using only the notes provided. Each note is wrapped in <note id="..."> tags.
        Steps:
        1. "evidence": copy, word for word, up to three short passages from the notes that answer the question. Read every note carefully before deciding nothing is relevant.
        2. "answer": answer in one to three sentences using only that evidence, in the language requested.
        3. "found": true if the evidence answers the question, false if the notes do not contain the answer (then evidence is empty and the answer says the notes don't say).
        4. "sources": the ids of the notes the evidence came from.
        """;

    public static string Summarize(int maxWords) => $"""
        You summarize a note for its author. Use only facts stated in the note; never add details.
        Keep names, dates, numbers and decisions exact. Write at most {maxWords} words, in the language of the note.
        Write one plain paragraph with no headings or lists. Output only the summary.
        """;

    public const string Rewrite = """
        You rewrite a selected passage from a note according to the user's instruction.
        Keep every fact, name, number and link unless the instruction says otherwise.
        Return in "text" only the rewritten selection — never the rest of the note. Keep Markdown formatting.
        """;

    public const string Append = """
        You write new text to append to the end of a note, following the user's instruction.
        Use only facts from the note. Return only the new text in "text", as Markdown.
        Write in the language of the note unless the instruction asks otherwise.
        """;

    public const string FindReplace = """
        You edit a note precisely, following the user's instruction.
        Return a list of edits. Each edit has:
        - "find": an exact excerpt copied character for character from the note (including Markdown such as "- [ ]" or "**"). It must occur only once in the note, so include enough of the line to be unique.
        - "replace": the new text that takes its place. To add a new line, find the line before it and replace it with that same line, a newline, and the new line.
        Examples: tick a checkbox: find "- [ ] Book tickets" replace "- [x] Book tickets". Change a date: find "Deadline: 3 May" replace "Deadline: 9 May".
        Change only what the instruction asks for.
        """;

    public const string Create = """
        You create a new note from the user's instruction. Return a short "title" and a Markdown "body".
        Write in the language the instruction asks for, otherwise in the language of the instruction.
        Use facts from the reference note when one is given; never invent personal facts.
        """;

    public const string Properties = """
        You change a note's properties (YAML frontmatter). Current properties are shown as JSON.
        Return a list of operations:
        - {"op": "set", "key": name, "value": [values]}: add or overwrite a property. "value" is always a list; use one item for a single value. For tags, give the complete new list.
        - {"op": "remove", "key": name, "value": []}: delete a property.
        Only include properties the instruction asks to change.
        """;

    public static string AskSchema(IEnumerable<string> ids) =>
        """{"type":"object","properties":{"evidence":{"type":"array","maxItems":3,"items":{"type":"string","maxLength":400}},"answer":{"type":"string","maxLength":600},"found":{"type":"boolean"},"sources":{"type":"array","maxItems":3,"items":{"enum":["""
        + string.Join(",", ids.Select(id => "\"" + id + "\"")) + """]}}},"required":["evidence","answer","found","sources"],"additionalProperties":false}""";

    public const string TextSchema = """{"type":"object","properties":{"text":{"type":"string"}},"required":["text"],"additionalProperties":false}""";

    public const string FindReplaceSchema = """{"type":"object","properties":{"edits":{"type":"array","minItems":1,"maxItems":8,"items":{"type":"object","properties":{"find":{"type":"string","minLength":1},"replace":{"type":"string"}},"required":["find","replace"],"additionalProperties":false}}},"required":["edits"],"additionalProperties":false}""";

    public const string CreateSchema = """{"type":"object","properties":{"title":{"type":"string"},"body":{"type":"string"}},"required":["title","body"],"additionalProperties":false}""";

    public const string PropertiesSchema = """{"type":"object","properties":{"ops":{"type":"array","minItems":1,"maxItems":6,"items":{"type":"object","properties":{"op":{"type":"string","enum":["set","remove"]},"key":{"type":"string"},"value":{"type":"array","items":{"type":"string"}}},"required":["op","key","value"],"additionalProperties":false}}},"required":["ops"],"additionalProperties":false}""";

    /// <summary>The schema stated in the prompt (no constrained decoding on Windows).</summary>
    public static string WithSchema(string system, string schema) =>
        system + "\nReply with only one JSON object that matches this JSON schema, with no other text:\n" + schema;
}

/// <summary>
/// <c>LocalAIPipelines</c>: the fixed pipelines (no agent loop) for Ask,
/// Summarize, Rewrite, Append, Edit, Create note and Properties.
/// </summary>
public sealed class LocalAIPipelines(ILocalLanguageModel model)
{
    /// <summary>Classifies an Ask request: <c>ask</c>, <c>summarize</c> or <c>edit</c>.</summary>
    public async Task<LocalAIIntent> RouteAsync(string request, CancellationToken cancellation = default)
    {
        using var output = await JsonAsync(LocalAIPrompts.Route, request, LocalAIPrompts.RouteSchema, cancellation).ConfigureAwait(false);
        return String(output.RootElement, "intent") switch
        {
            "ask" => LocalAIIntent.Ask,
            "summarize" => LocalAIIntent.Summarize,
            "edit" => LocalAIIntent.Edit,
            _ => throw LocalAIException.InvalidOutput(),
        };
    }

    public async Task<LocalAIAnswer> AskAsync(string question, IReadOnlyList<LocalAIAskSource> sources, CancellationToken cancellation = default)
    {
        var ids = UniqueIds(sources.Select(source => source.Id).ToList());
        var context = string.Join("\n\n", ids.Select((id, index) => $"<note id=\"{id}\">\n{sources[index].Content}\n</note>"));
        var user = $"{context}\n\nQuestion: {question}\nAnswer in the language of the question.";
        using var output = await JsonAsync(LocalAIPrompts.Ask, user, LocalAIPrompts.AskSchema(ids), cancellation).ConfigureAwait(false);
        var root = output.RootElement;
        var found = root.TryGetProperty("found", out var flag) && flag.ValueKind == JsonValueKind.True;
        var evidence = Strings(root, "evidence").Where(item => item.Trim().Length > 0).ToList();
        var byId = ids.Select((id, index) => (id, sources[index].Path)).ToDictionary(pair => pair.id, pair => pair.Path, StringComparer.Ordinal);
        var paths = new List<string>();
        foreach (var id in Strings(root, "sources"))
        {
            if (byId.TryGetValue(id, out var path) && !paths.Contains(path)) paths.Add(path);
        }
        // Small models sometimes answer without citing: cite the notes that contain the quoted evidence.
        if (found && paths.Count == 0)
        {
            paths = sources.Where(source => evidence.Any(quote => LocalAIGrounding.IsGrounded(quote, source.Content))).Select(source => source.Path).ToList();
        }
        var corpus = string.Join("\n", sources.Select(source => source.Content));
        var verified = !found || (evidence.Count > 0 && evidence.All(quote => LocalAIGrounding.IsGrounded(quote, corpus)));
        var answer = root.TryGetProperty("answer", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString()!.Trim() : string.Empty;
        return new LocalAIAnswer(answer, found, found ? evidence : [], found ? paths : [], verified);
    }

    public async Task<string> SummarizeAsync(string text, int maxWords = 80, CancellationToken cancellation = default)
    {
        var output = await model.GenerateAsync(LocalAIPrompts.Summarize(maxWords), $"{text}\n\n(Write the summary in the language of the note.)", null, cancellation).ConfigureAwait(false);
        var summary = StripThinking(output);
        return summary.Length == 0 ? throw LocalAIException.EmptyResult() : summary;
    }

    /// <summary>Rewrites <paramref name="selection"/> (a passage of <paramref name="note"/>); returns only the new passage.</summary>
    public async Task<string> RewriteAsync(string selection, string note, string instruction, CancellationToken cancellation = default)
    {
        var user = $"Note (context only):\n{note}\n\nSelection to rewrite:\n{selection}\n\nInstruction: {instruction}\nReturn only the rewritten selection.";
        return await TextAsync(LocalAIPrompts.Rewrite, user, cancellation).ConfigureAwait(false);
    }

    /// <summary>New Markdown to append to <paramref name="note"/>.</summary>
    public Task<string> AppendAsync(string note, string instruction, CancellationToken cancellation = default) =>
        TextAsync(LocalAIPrompts.Append, $"Note:\n{note}\n\nInstruction: {instruction}", cancellation);

    /// <summary><paramref name="note"/> with <paramref name="text"/> appended as a new paragraph.</summary>
    public static string Appending(string text, string note)
    {
        var baseText = note.EndsWith('\n') ? note : note + "\n";
        return baseText + (baseText.EndsWith("\n\n", StringComparison.Ordinal) || baseText == "\n" ? string.Empty : "\n") + text.Trim() + "\n";
    }

    /// <summary>A free-form edit as exact find/replace pairs; one retry with
    /// the failure reason when an excerpt is missing or ambiguous.</summary>
    public async Task<LocalAIEditResult> EditAsync(string note, string instruction, CancellationToken cancellation = default)
    {
        var user = $"Note:\n{note}\n\nInstruction: {instruction}";
        var lastReason = string.Empty;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            List<LocalAIFindReplace> edits;
            using (var output = await JsonAsync(LocalAIPrompts.FindReplace, user, LocalAIPrompts.FindReplaceSchema, cancellation).ConfigureAwait(false))
            {
                edits = Objects(output.RootElement, "edits")
                    .Select(edit => new LocalAIFindReplace(String(edit, "find"), String(edit, "replace")))
                    .ToList();
            }
            var (result, reason) = ApplyFindReplace(note, edits);
            if (result is not null && result != note) return new LocalAIEditResult(edits, result);
            lastReason = result is null ? reason! : "no change";
            if (attempt == 0)
            {
                user += $"\n\nYour previous edits could not be applied ({lastReason}). Copy each \"find\" exactly from the note.";
            }
        }
        throw LocalAIException.EditNotApplicable(lastReason);
    }

    /// <summary>Applies edits in order; each excerpt must occur exactly once.
    /// Returns the new text, or null and the reason.</summary>
    public static (string? Result, string? Reason) ApplyFindReplace(string text, IReadOnlyList<LocalAIFindReplace> edits)
    {
        if (edits.Count == 0) return (null, "no edits");
        foreach (var edit in edits)
        {
            if (edit.Find.Length == 0) return (null, "empty excerpt");
            var count = Occurrences(text, edit.Find);
            if (count != 1)
            {
                var excerpt = edit.Find.Length > 50 ? edit.Find[..50] : edit.Find;
                return (null, count == 0 ? "excerpt not found: " + excerpt : $"excerpt occurs {count} times: " + excerpt);
            }
            var index = text.IndexOf(edit.Find, StringComparison.Ordinal);
            text = string.Concat(text.AsSpan(0, index), edit.Replace, text.AsSpan(index + edit.Find.Length));
        }
        return (text, null);
    }

    /// <summary>A new note: title and Markdown body.</summary>
    public async Task<(string Title, string Body)> CreateAsync(string instruction, string? reference = null, CancellationToken cancellation = default)
    {
        var prefix = reference is null ? string.Empty : $"Reference note:\n{reference}\n\n";
        using var output = await JsonAsync(LocalAIPrompts.Create, $"{prefix}Instruction: {instruction}", LocalAIPrompts.CreateSchema, cancellation).ConfigureAwait(false);
        var title = String(output.RootElement, "title").Trim();
        var body = String(output.RootElement, "body");
        return title.Length == 0 && body.Length == 0 ? throw LocalAIException.EmptyResult() : (title, body);
    }

    /// <summary>Property (front matter) changes as operations.</summary>
    public async Task<IReadOnlyList<LocalAIPropertyOperation>> PropertiesAsync(IReadOnlyDictionary<string, LocalAIPropertyValue> current, string instruction, CancellationToken cancellation = default)
    {
        var user = $"Current properties:\n{PropertiesJson(current)}\n\nInstruction: {instruction}";
        using var output = await JsonAsync(LocalAIPrompts.Properties, user, LocalAIPrompts.PropertiesSchema, cancellation).ConfigureAwait(false);
        var ops = new List<LocalAIPropertyOperation>();
        foreach (var op in Objects(output.RootElement, "ops"))
        {
            var key = String(op, "key").Trim();
            var kind = String(op, "op") switch { "set" => LocalAIPropertyKind.Set, "remove" => (LocalAIPropertyKind?)LocalAIPropertyKind.Remove, _ => null };
            if (key.Length == 0 || kind is null) continue;
            ops.Add(new LocalAIPropertyOperation(kind.Value, key, Strings(op, "value").ToList()));
        }
        return ops.Count == 0 ? throw LocalAIException.InvalidOutput() : ops;
    }

    /// <summary>Lists stay lists; a single value on a scalar property stays scalar.</summary>
    public static Dictionary<string, LocalAIPropertyValue> Applying(IReadOnlyList<LocalAIPropertyOperation> ops, IReadOnlyDictionary<string, LocalAIPropertyValue> current)
    {
        var updated = new Dictionary<string, LocalAIPropertyValue>(current, StringComparer.Ordinal);
        foreach (var op in ops)
        {
            if (op.Kind == LocalAIPropertyKind.Remove)
            {
                updated.Remove(op.Key);
            }
            else if (current.TryGetValue(op.Key, out var existing) && existing.IsList || op.Values.Count != 1)
            {
                updated[op.Key] = LocalAIPropertyValue.List(op.Values);
            }
            else
            {
                updated[op.Key] = LocalAIPropertyValue.Text(op.Values[0]);
            }
        }
        return updated;
    }

    /// <summary><c>LocalAIActions.properties</c>: the note's user-visible
    /// properties (Zerus-managed keys and complex YAML values are left out).</summary>
    public static Dictionary<string, LocalAIPropertyValue> Properties(string content)
    {
        var result = new Dictionary<string, LocalAIPropertyValue>(StringComparer.Ordinal);
        foreach (var entry in new AppleFrontmatter(content).Entries)
        {
            if (entry.Key.StartsWith("zerus-", StringComparison.OrdinalIgnoreCase) || entry.Value is not { } value) continue;
            result[entry.Key] = value.Kind == AppleValueKind.List ? LocalAIPropertyValue.List(value.Items) : LocalAIPropertyValue.Text(value.Display);
        }
        return result;
    }

    /// <summary><c>LocalAIActions.applying(_:to:definitions:)</c>: the
    /// operations written into the front matter, typed by the note's property
    /// definitions (checkbox, number, single-choice list); relation
    /// properties are refused and values are validated like the inspector.</summary>
    public static string ApplyProperties(string content, IReadOnlyList<LocalAIPropertyOperation> ops, IReadOnlyList<PropertyDefinition>? definitions = null)
    {
        var updated = Applying(ops, Properties(content));
        var text = content;
        foreach (var key in ops.Select(op => op.Key).Distinct(StringComparer.Ordinal))
        {
            var definition = definitions?.FirstOrDefault(item => AppleText.EqualsIgnoringCase(item.Name, key));
            if (definition?.Type == PropertyType.Relation)
            {
                throw new NoteOperationException($"Relations need their dedicated editor; {key} was left unchanged.");
            }
            AppleValue? value = null;
            if (updated.TryGetValue(key, out var proposed))
            {
                var single = proposed.Values.Count > 0 ? proposed.Values[0] : string.Empty;
                value = proposed.IsList ? AppleValue.FromList(proposed.Values) : definition?.Type switch
                {
                    PropertyType.Checkbox => new AppleValue(AppleValueKind.Checkbox, single.ToLowerInvariant() is "true" or "yes" or "1" ? "true" : "false", []),
                    PropertyType.Number => new AppleValue(AppleValueKind.Number, single, []),
                    PropertyType.List => AppleValue.FromList([single]),
                    _ => AppleValue.FromText(single),
                };
            }
            if (value is not null && definition is not null) PropertyEditing.ValidateValue(definition, value);
            text = new AppleFrontmatter(text).Setting(key, value);
        }
        return text;
    }

    public static string StripThinking(string text)
    {
        while (text.IndexOf("<think>", StringComparison.Ordinal) is var open and >= 0
            && text.IndexOf("</think>", open, StringComparison.Ordinal) is var close and >= 0)
        {
            text = text.Remove(open, close + "</think>".Length - open);
        }
        return text.Trim();
    }

    /// <summary>The first JSON object in a model reply (after any thinking or code fence).</summary>
    public static JsonDocument ParseJson(string raw)
    {
        var text = StripThinking(raw);
        var start = text.IndexOf('{', StringComparison.Ordinal);
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) throw LocalAIException.InvalidOutput();
        try
        {
            var document = JsonDocument.Parse(text[start..(end + 1)]);
            if (document.RootElement.ValueKind == JsonValueKind.Object) return document;
            document.Dispose();
        }
        catch (JsonException)
        {
        }
        throw LocalAIException.InvalidOutput();
    }

    internal static List<string> UniqueIds(IReadOnlyList<string> ids)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        for (var index = 0; index < ids.Count; index++)
        {
            var id = ids[index].Replace("\"", string.Empty, StringComparison.Ordinal).Replace("\\", string.Empty, StringComparison.Ordinal);
            if (id.Length == 0) id = "n" + (index + 1).ToString(CultureInfo.InvariantCulture);
            var candidate = id;
            for (var n = 2; !seen.Add(candidate); n++) candidate = id + "-" + n.ToString(CultureInfo.InvariantCulture);
            result.Add(candidate);
        }
        return result;
    }

    private async Task<string> TextAsync(string system, string user, CancellationToken cancellation)
    {
        using var output = await JsonAsync(system, user, LocalAIPrompts.TextSchema, cancellation).ConfigureAwait(false);
        var text = String(output.RootElement, "text");
        return text.Trim().Length == 0 ? throw LocalAIException.EmptyResult() : text;
    }

    private async Task<JsonDocument> JsonAsync(string system, string user, string schema, CancellationToken cancellation)
    {
        string raw;
        try
        {
            raw = await model.GenerateAsync(LocalAIPrompts.WithSchema(system, schema), user, schema, cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (LocalAIException)
        {
            throw;
        }
        return ParseJson(raw);
    }

    private static string PropertiesJson(IReadOnlyDictionary<string, LocalAIPropertyValue> current)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (key, value) in current.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (value.IsList)
                {
                    writer.WriteStartArray(key);
                    foreach (var item in value.Values) writer.WriteStringValue(item);
                    writer.WriteEndArray();
                }
                else
                {
                    writer.WriteString(key, value.Display);
                }
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static int Occurrences(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + 1, StringComparison.Ordinal)) count++;
        return count;
    }

    private static string String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;

    private static List<string> Strings(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToList()
            : [];

    private static List<JsonElement> Objects(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).Select(item => item.Clone()).ToList()
            : [];
}

/// <summary>
/// <c>LocalAIActions</c> and <c>LocalAIAsk</c> (native-ios/Sources/NativeLocalAI.swift,
/// MacLocalAIViews): Summarize, Rewrite, Edit and Add to Note read and
/// replace only the note's body (the editor Markdown) — the front matter is
/// kept byte for byte — while Rewrite context, Add to Note context, Change
/// Properties and New Note's reference get the whole note.
/// </summary>
public static class LocalAIActions
{
    /// <summary>Ask's follow-up field is disabled after this many turns (MacLocalAskView).</summary>
    public const int MaxAskTurns = 6;

    /// <summary>The editor body: the note without its front matter.</summary>
    public static string Body(string content) => Frontmatter.NoteBody(content);

    /// <summary>The note with its body replaced; the front matter is unchanged.</summary>
    public static string WithBody(string content, string body) => content[..(content.Length - Body(content).Length)] + body;

    /// <summary><c>validateRewrite</c>: null when the selection can be placed, otherwise why not.</summary>
    public static string? RewriteIssue(string? selection, string markdown)
    {
        if (selection is null || selection.Trim().Length == 0) return "Select the text to rewrite first.";
        return markdown.Split(selection).Length != 2
            ? "The selection appears more than once or spans formatting the rewrite can't place. Select a passage within one section."
            : null;
    }

    /// <summary>The body with the rewritten selection in place (a trailing newline is kept).</summary>
    public static string Rewritten(string markdown, string selection, string rewritten)
    {
        if (selection.EndsWith('\n') && !rewritten.EndsWith('\n')) rewritten += "\n";
        return markdown.Replace(selection, rewritten, StringComparison.Ordinal);
    }

    /// <summary>MacLocalAskView: the last two answered turns as "Q/A" pairs.</summary>
    public static IReadOnlyList<string> AskPrevious(IEnumerable<(string Question, string? Answer)> turns) =>
        turns.Where(turn => turn.Answer is not null).Select(turn => $"Q: {turn.Question}\nA: {turn.Answer}").TakeLast(2).ToList();

    /// <summary><c>LocalAIAsk.respond</c>: the text the notes are searched with
    /// (the question and the first 300 characters of each earlier pair).</summary>
    public static string AskRetrieval(string text, IReadOnlyList<string> previous) =>
        string.Join("\n", previous.Select(pair => Prefix(pair, 300)).Prepend(text));

    /// <summary><c>LocalAIAsk.respond</c>: the question given to the model,
    /// with the earlier pairs for a follow-up.</summary>
    public static string AskQuestion(string text, IReadOnlyList<string> previous) =>
        previous.Count == 0 ? text : $"Earlier in this conversation:\n{string.Join("\n", previous)}\n\nQuestion: {text}";

    /// <summary><c>bodyWithoutTitle</c>: a new note's body without a repeated
    /// <c># Title</c> heading (the new note already has one).</summary>
    public static string BodyWithoutTitle(string body, string title)
    {
        var text = TrimNewlines(body);
        // Swift splits on the "\n" character, which "\r\n" is not.
        var end = 0;
        while ((end = text.IndexOf('\n', end)) > 0 && text[end - 1] == '\r') end++;
        var first = end < 0 ? text : text[..end];
        if (first.StartsWith("# ", StringComparison.Ordinal) && AppleText.EqualsIgnoringCase(TrimSpaces(first[2..]), title))
        {
            text = TrimNewlines(text[first.Length..]);
        }
        return text;
    }

    /// <summary><c>createLocalAINote</c>: the created note's text followed by
    /// the AI-written body.</summary>
    public static string NewNoteContent(string created, string body, string title) =>
        TrimNewlines(created) + "\n\n" + BodyWithoutTitle(body, title) + "\n";

    private static bool IsNewline(char character) => character is >= (char)0x0A and <= (char)0x0D or (char)0x85 or (char)0x2028 or (char)0x2029;

    private static string TrimNewlines(string text)
    {
        int start = 0, end = text.Length;
        while (start < end && IsNewline(text[start])) start++;
        while (end > start && IsNewline(text[end - 1])) end--;
        return text[start..end];
    }

    private static string TrimSpaces(string text)
    {
        int start = 0, end = text.Length;
        while (start < end && IsSpace(text[start])) start++;
        while (end > start && IsSpace(text[end - 1])) end--;
        return text[start..end];
    }

    private static bool IsSpace(char character) => character == '\t' || CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.SpaceSeparator;

    private static string Prefix(string text, int characters)
    {
        var info = new StringInfo(text);
        return info.LengthInTextElements <= characters ? text : info.SubstringByTextElements(0, characters);
    }
}

/// <summary><c>LocalAIGrounding</c>: a quote is grounded when each of its
/// parts (split on ellipses) appears in the notes, ignoring case, accents,
/// whitespace and Markdown marks.</summary>
public static class LocalAIGrounding
{
    public static bool IsGrounded(string quote, string corpus)
    {
        var text = Strip(corpus);
        var parts = quote.Replace("…", "...", StringComparison.Ordinal).Split("...")
            .Select(Strip)
            .Where(part => part.Length >= 4 && !part.StartsWith("<note", StringComparison.Ordinal) && part != "</note>")
            .ToList();
        return parts.Count > 0 && parts.All(part => text.Contains(part, StringComparison.Ordinal));
    }

    private static string Strip(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
            if ("*_`|#>".Contains(character, StringComparison.Ordinal) || char.IsWhiteSpace(character)) continue;
            builder.Append(char.ToLowerInvariant(character));
        }
        return builder.ToString();
    }
}
