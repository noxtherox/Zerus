import Foundation

// Prompts and JSON schemas for the local pipelines. These are the phase 1
// winners; the eval runner (`evals/local-ai/runner`) uses them directly, so
// change them only together with an eval run.

public enum LocalAIPrompts {
    public static let route = """
        You classify a request made to a notes app. Choose exactly one intent:
        - ask: a question or search about information in the user's notes.
        - summarize: the user wants a summary of a note or of text.
        - edit: the user wants to change, add to, append, tag, rename, mark done, or create a note.
        The request may be in any language.
        """

    public static let ask = """
        You answer questions using only the notes provided. Each note is wrapped in <note id="..."> tags.
        Steps:
        1. "evidence": copy, word for word, up to three short passages from the notes that answer the question. Read every note carefully before deciding nothing is relevant.
        2. "answer": answer in one to three sentences using only that evidence, in the language requested.
        3. "found": true if the evidence answers the question, false if the notes do not contain the answer (then evidence is empty and the answer says the notes don't say).
        4. "sources": the ids of the notes the evidence came from.
        """

    public static func summarize(language: String, maxWords: Int) -> String {
        """
        You summarize a note for its author. Use only facts stated in the note; never add details.
        Keep names, dates, numbers and decisions exact. Write at most \(maxWords) words, in \(LocalAILanguage.name(language)).
        Write one plain paragraph with no headings or lists. Output only the summary.
        """
    }

    public static let rewrite = """
        You rewrite a selected passage from a note according to the user's instruction.
        Keep every fact, name, number and link unless the instruction says otherwise.
        Return in "text" only the rewritten selection — never the rest of the note. Keep Markdown formatting.
        """

    public static let append = """
        You write new text to append to the end of a note, following the user's instruction.
        Use only facts from the note and from any information given with the instruction; copy names and items exactly as written there, without translating them.
        Match the note's format: for a checklist or list, return only the new list lines (e.g. "- [ ] item"), no sentences. Return only the new text in "text", as Markdown.
        Write in the language of the note unless the instruction asks otherwise.
        """

    public static let findReplace = """
        You edit a note precisely, following the user's instruction.
        Return a list of edits. Each edit has:
        - "find": an exact excerpt copied character for character from the note (including Markdown such as "- [ ]" or "**"). It must occur only once in the note, so include enough of the line to be unique.
        - "replace": the new text that takes its place. To add a new line, find the line before it and replace it with that same line, a newline, and the new line.
        Examples: tick a checkbox: find "- [ ] Book tickets" replace "- [x] Book tickets". Change a date: find "Deadline: 3 May" replace "Deadline: 9 May".
        Change only what the instruction asks for.
        """

    public static let create = """
        You create a new note from the user's instruction. Return a short "title" and a Markdown "body".
        Write in the language the instruction asks for, otherwise in the language of the instruction.
        Use facts from the reference note when one is given; never invent personal facts.
        """

    public static let createFromNotes = """
        You create a new note from the user's instruction. Return a short "title" and a Markdown "body".
        The user's notes are wrapped in <note id="..."> tags. Take names, dates, numbers and items from them, copied exactly, and use every note that is relevant.
        Include only what the instruction asks for (e.g. only unfinished "- [ ]" tasks when it asks for what is left). Ignore notes that don't fit the instruction. Never invent personal facts; general knowledge (e.g. a packing list) is fine when the notes don't cover it.
        Use Markdown lists, and "- [ ]" for tasks or checklists; for action items, include decisions someone owns and open questions, with the person responsible. Don't repeat the title as a heading.
        """

    public static let plan = """
        You plan how a notes app handles the user's request. Return 1 to 3 steps; use one step unless the request clearly asks for several things.
        Actions:
        - answer: answer a question from the notes.
        - summarize: summarize one note.
        - update: change one existing note: edit text, tick or add tasks or items, add text, change tags, status or other properties.
        - create: write a new note.
        - link: add links from one note to other notes. "instruction" describes the notes to link to.
        "note" is the note the step works on, as the user calls it (e.g. "kitchen renovation"); "this note" for the open note; "@new" for the note made by an earlier create step; "" when the step searches all notes or makes a new note from scratch.
        "instruction" says what the step must do, self-contained, in the user's language.
        When a step needs facts from another note, first add an answer step that finds them; its result is given to the next step.
        Examples:
        Request: When is my flight to Rome?
        {"steps":[{"action":"answer","note":"","instruction":"When is my flight to Rome?"}]}
        Request: In the budget note, what's the rent?
        {"steps":[{"action":"answer","note":"budget","instruction":"What's the rent?"}]}
        Request: Add milk to my shopping list
        {"steps":[{"action":"update","note":"shopping list","instruction":"Add milk"}]}
        Request: Set the status of the garden note to done
        {"steps":[{"action":"update","note":"garden","instruction":"Set the status to done"}]}
        Request: Add the ingredients from the lasagna recipe to my shopping list
        {"steps":[{"action":"answer","note":"lasagna recipe","instruction":"What are the ingredients?"},{"action":"update","note":"shopping list","instruction":"Add the lasagna ingredients"}]}
        Request: Put the gym class times in my weekly plan
        {"steps":[{"action":"answer","note":"gym","instruction":"What are the gym class times?"},{"action":"update","note":"weekly plan","instruction":"Add the gym class times"}]}
        Request: Summarize the board meeting and add it to the quarterly report note
        {"steps":[{"action":"summarize","note":"board meeting","instruction":"Summarize the board meeting"},{"action":"update","note":"quarterly report","instruction":"Add the summary of the board meeting"}]}
        Request: Write a note listing all my book recommendations and link it to the reading list
        {"steps":[{"action":"create","note":"","instruction":"Write a note listing all my book recommendations"},{"action":"link","note":"@new","instruction":"the reading list"}]}
        Request: Link this note to my notes about the garden
        {"steps":[{"action":"link","note":"this note","instruction":"notes about the garden"}]}
        Request: In the reading list, link my book reviews
        {"steps":[{"action":"link","note":"reading list","instruction":"book reviews"}]}
        """

    public static let updateKind = """
        Classify a change to a note:
        - change: modify, fix, replace, tick, mark done or remove existing text.
        - add: add new tasks, items, lines or paragraphs.
        - properties: change tags, status, due date, people or other properties (frontmatter fields).
        """

    public static let selectNotes = """
        You pick notes. The user describes the notes they want; the candidates are listed with their titles and opening lines.
        Return the ids of every candidate that matches the description (often several), best first. Notes in other languages count too. Leave out candidates that are only loosely related. Return an empty list if none match.
        """

    public static let properties = """
        You change a note's properties (YAML frontmatter). Current properties are shown as JSON.
        Return a list of operations:
        - {"op": "set", "key": name, "value": [values]}: add or overwrite a property. "value" is always a list; use one item for a single value. For tags, give the complete new list.
        - {"op": "remove", "key": name, "value": []}: delete a property.
        Only include properties the instruction asks to change.
        """
}

public enum LocalAISchemas {
    public static let route = #"{"type":"object","properties":{"intent":{"type":"string","enum":["ask","summarize","edit"]}},"required":["intent"],"additionalProperties":false}"#
    public static func ask(ids: [String]) -> String {
        let idEnum = ids.map { "\"\($0)\"" }.joined(separator: ",")
        return #"{"type":"object","properties":{"evidence":{"type":"array","maxItems":3,"items":{"type":"string","maxLength":400}},"answer":{"type":"string","maxLength":600},"found":{"type":"boolean"},"sources":{"type":"array","maxItems":3,"items":{"enum":["#
            + idEnum + #"]}}},"required":["evidence","answer","found","sources"],"additionalProperties":false}"#
    }
    public static let text = #"{"type":"object","properties":{"text":{"type":"string"}},"required":["text"],"additionalProperties":false}"#
    public static let findReplace = #"{"type":"object","properties":{"edits":{"type":"array","minItems":1,"maxItems":8,"items":{"type":"object","properties":{"find":{"type":"string","minLength":1},"replace":{"type":"string"}},"required":["find","replace"],"additionalProperties":false}}},"required":["edits"],"additionalProperties":false}"#
    public static let create = #"{"type":"object","properties":{"title":{"type":"string"},"body":{"type":"string"}},"required":["title","body"],"additionalProperties":false}"#
    public static let plan = #"{"type":"object","properties":{"steps":{"type":"array","minItems":1,"maxItems":3,"items":{"type":"object","properties":{"action":{"type":"string","enum":["answer","summarize","update","create","link"]},"note":{"type":"string","maxLength":80},"instruction":{"type":"string","maxLength":300}},"required":["action","note","instruction"],"additionalProperties":false}}},"required":["steps"],"additionalProperties":false}"#
    public static let updateKind = #"{"type":"object","properties":{"kind":{"type":"string","enum":["change","add","properties"]}},"required":["kind"],"additionalProperties":false}"#
    public static func selectNotes(ids: [String]) -> String {
        let idEnum = ids.map { "\"\($0)\"" }.joined(separator: ",")
        return #"{"type":"object","properties":{"ids":{"type":"array","maxItems":6,"items":{"enum":["# + idEnum + #"]}}},"required":["ids"],"additionalProperties":false}"#
    }
    public static let properties = #"{"type":"object","properties":{"ops":{"type":"array","minItems":1,"maxItems":6,"items":{"type":"object","properties":{"op":{"type":"string","enum":["set","remove"]},"key":{"type":"string"},"value":{"type":"array","items":{"type":"string"}}},"required":["op","key","value"],"additionalProperties":false}}},"required":["ops"],"additionalProperties":false}"#
}
