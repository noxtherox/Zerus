using System.Text.Json;

namespace Zerus.Core.Properties;

/// <summary>The inspector sections (<c>MacPaneSection</c>), in their default order.</summary>
public enum PaneSection
{
    Properties,
    Revisions,
    Relations,
    Outline,
    Attachments,
}

/// <summary>A change to the shared pane layout (<c>MacPaneChange</c>).</summary>
public abstract record PaneChange
{
    private PaneChange() { }

    public sealed record Collapse(PaneSection Section, bool Collapsed) : PaneChange;

    /// <summary>Moves one place up (-1) or down (+1).</summary>
    public sealed record MoveBy(PaneSection Section, int Direction) : PaneChange;

    /// <summary>Puts <see cref="Section"/> where <see cref="Target"/> is.</summary>
    public sealed record Move(PaneSection Section, PaneSection Target) : PaneChange;

    public sealed record Reset : PaneChange;
}

/// <summary>The inspector's section order and collapsed sections (<c>MacPaneLayout</c>).</summary>
public sealed record PaneLayout(IReadOnlyList<PaneSection> Order, IReadOnlySet<PaneSection> Collapsed)
{
    public static PaneLayout Default { get; } = new(Enum.GetValues<PaneSection>(), new HashSet<PaneSection>());

    public static string Id(PaneSection section) => section.ToString().ToLowerInvariant();

    public static string Title(PaneSection section) => section.ToString();

    internal static PaneSection? Parse(string id) =>
        Enum.GetValues<PaneSection>().Cast<PaneSection?>().FirstOrDefault(section => Id(section!.Value) == id);

    internal static List<string> Ids(object? value) => value is List<object?> list ? list.OfType<string>().ToList() : [];

    internal static PaneLayout From(Dictionary<string, object?> value)
    {
        var order = Ids(value.GetValueOrDefault("order")).Select(Parse).OfType<PaneSection>()
            .Concat(Enum.GetValues<PaneSection>()).Distinct().ToList();
        var collapsed = Ids(value.GetValueOrDefault("collapsed")).Select(Parse).OfType<PaneSection>().ToHashSet();
        return new PaneLayout(order, collapsed);
    }

    public bool Equivalent(PaneLayout other) => Order.SequenceEqual(other.Order) && Collapsed.SetEquals(other.Collapsed);
}

/// <summary>
/// <c>.zerus/properties-pane.json</c>, the inspector layout shared by every
/// device using the vault (native-macos/Sources/MacPropertiesPane.swift
/// <c>macPaneSnapshot</c>/<c>macChangePane</c>). Unknown section ids keep their
/// slots, unknown fields survive, and the file is written like
/// <c>JSONSerialization</c> (pretty, sorted keys) through the Apple transaction journal.
/// </summary>
public static class PropertiesPane
{
    public const string FilePath = ".zerus/properties-pane.json";

    private static (string? Text, Dictionary<string, object?> Object) Snapshot(string root)
    {
        var file = SchemaSnapshot.Full(root, FilePath);
        if (!File.Exists(file))
        {
            return (null, new Dictionary<string, object?>(StringComparer.Ordinal));
        }
        var text = VaultFiles.ReadText(file);
        object? parsed;
        try
        {
            parsed = AppleJson.Parse(NoteEdit.Utf8.GetBytes(text));
        }
        catch (JsonException)
        {
            parsed = null;
        }
        return (text, parsed as Dictionary<string, object?> ?? throw new NoteOperationException("The properties pane layout has an unsupported format. Its file was preserved."));
    }

    public static PaneLayout Read(string root) => PaneLayout.From(Snapshot(root).Object);

    public static PaneLayout Change(string root, PaneChange change)
    {
        var (text, value) = Snapshot(root);
        var after = Changed(value, change, out var layout);
        VaultTransaction.Apply(root, [new FileChange(FilePath, text is null ? null : NoteEdit.Utf8.GetBytes(text), NoteEdit.Utf8.GetBytes(after))]);
        return layout;
    }

    /// <summary>The new file text for <paramref name="change"/>.</summary>
    internal static string Changed(Dictionary<string, object?> value, PaneChange change, out PaneLayout result)
    {
        var current = PaneLayout.From(value);
        var order = current.Order.ToList();
        var collapsed = current.Collapsed.ToHashSet();
        void Move(PaneSection section, PaneSection target)
        {
            var from = order.IndexOf(section);
            var to = order.IndexOf(target);
            if (from < 0 || to < 0 || from == to) return;
            order.RemoveAt(from);
            order.Insert(to, section);
        }
        switch (change)
        {
            case PaneChange.Collapse(var section, var on):
                if (on) collapsed.Add(section);
                else collapsed.Remove(section);
                break;
            case PaneChange.Move(var section, var target):
                Move(section, target);
                break;
            case PaneChange.MoveBy(var section, var direction):
                var index = order.IndexOf(section);
                if (index >= 0 && direction is -1 or 1 && index + direction >= 0 && index + direction < order.Count)
                {
                    Move(section, order[index + direction]);
                }
                break;
            case PaneChange.Reset:
                order = Enum.GetValues<PaneSection>().ToList();
                collapsed.Clear();
                break;
        }
        // Keep future section IDs in their existing slots while changing the
        // known sections. Unknown fields and collapsed IDs survive every edit.
        var remaining = new Queue<string>(order.Select(PaneLayout.Id));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var written = new List<object?>();
        foreach (var id in PaneLayout.Ids(value.GetValueOrDefault("order")).Where(seen.Add))
        {
            if (PaneLayout.Parse(id) is not null)
            {
                if (remaining.Count > 0) written.Add(remaining.Dequeue());
            }
            else
            {
                written.Add(id);
            }
        }
        written.AddRange(remaining);
        var updated = (Dictionary<string, object?>)AppleJson.Clone(value)!;
        updated["order"] = written;
        var unknown = PaneLayout.Ids(value.GetValueOrDefault("collapsed")).Where(id => PaneLayout.Parse(id) is null).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        updated["collapsed"] = unknown.Concat(order.Where(collapsed.Contains).Select(PaneLayout.Id)).Cast<object?>().ToList();
        result = new PaneLayout(order, collapsed);
        try
        {
            return AppleJson.Write(updated, pretty: true, emptyContainers: true, fractions: false);
        }
        catch (AppleJsonUnsupportedException error)
        {
            throw new NoteOperationException($"The properties pane layout has a value Zerus on Windows can’t yet write exactly like the Mac ({error.Message}). Its file was preserved.");
        }
    }
}
