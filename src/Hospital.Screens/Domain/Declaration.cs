using System.Collections.Generic;

namespace Hospital.Screens.Domain;

/// <summary>
/// The console's declaration: which screens exist, which module gates each one,
/// and what each row shows.
/// </summary>
/// <remarks>
/// <para>
/// GENERATED HALF AND AUTHORED HALF, deliberately kept apart. Everything here
/// that describes a SCREEN comes from the cloud's own <c>ConsoleNav</c>,
/// <c>ConsoleDetail</c> and <c>ConsoleForms</c> through
/// <c>tools/console-manifest.py</c>, so a branch console cannot offer a screen
/// the cloud does not have, or gate one differently. Everything that describes a
/// QUERY is authored in <c>console-screens.json</c>, because the cloud keeps
/// that in PHP repositories this node cannot run.
/// </para>
/// <para>
/// The split matters when they disagree. A screen with no query spec is a build
/// failure in <c>ConsoleTests</c>, not a 500 at a reception desk, and a query
/// naming a column the schema does not have fails the same way.
/// </para>
/// </remarks>
public sealed record Declaration(
    IReadOnlyList<Section> Sections,
    IReadOnlyDictionary<string, Screen> Screens,
    IReadOnlyDictionary<string, DetailType> Details,
    IReadOnlyDictionary<string, ActionSpec> Actions,
    IReadOnlyDictionary<string, QuerySpec> Queries,
    IReadOnlyDictionary<string, string> ActionTables,
    IReadOnlyDictionary<string, PanelSpec> Panels);

/// <summary>One group in the sidebar — "Front desk", "Blood bank".</summary>
/// <param name="Hidden">
/// Kept out of the MENU on this deployment, and nothing more. The screens are
/// still declared, still routed and still permission-checked, so a bookmark to
/// one resolves exactly as before — see <c>ScreenService.NavAsync</c>. The flag
/// comes from the cloud's <c>ConsoleNav::HIDDEN</c> through the generator, so a
/// hospital that starts taking insurance gets its menu back by deleting a line
/// in the cloud, with nothing to change here.
///
/// Hiding a section is tidying, never a security control.
/// </param>
public sealed record Section(
    string Id,
    string Label,
    int Order,
    bool Hidden,
    IReadOnlyList<Screen> Items);

/// <summary>
/// One screen. <paramref name="Module"/> and <paramref name="Level"/> are the
/// gate: they are the SAME pair the cloud uses, read by the same
/// <c>PermissionMatrix</c>, so a role sees the same menu on both sides.
/// </summary>
public sealed record Screen(
    string Id,
    string Label,
    string? Icon,
    string? About,
    string? Module,
    string? Level,
    string Path,
    string Kind,
    string? Empty,
    RowSpec? Row);

/// <summary>How one row of a list reads: a title, some meta, and a pill.</summary>
public sealed record RowSpec(string? Title, IReadOnlyList<string> Meta, string? Pill, string? Link);

/// <summary>A record that can be opened, and the panels inside it.</summary>
public sealed record DetailType(
    string Slug,
    string Path,
    string Module,
    string Level,
    string Title,
    string? About,
    RowSpec? Row,
    IReadOnlyList<string> Head,
    IReadOnlyList<Panel> Panels,
    IReadOnlyList<string> Actions);

/// <summary>A list inside a detail screen — a patient's allergies, a bill's lines.</summary>
public sealed record Panel(
    string Id,
    string Label,
    string Path,
    string Kind,
    string? Module,
    string? Level,
    string? Empty,
    RowSpec? Row);

/// <summary>
/// One write the console offers, with the fields it collects.
/// </summary>
/// <remarks>
/// The fields, their types and their limits come from the cloud, so a value this
/// node accepts is a value the cloud would have accepted — which matters because
/// the row is going to be pushed there later, and a row the cloud refuses after
/// the fact is a row that was written at a desk and then silently lost.
/// </remarks>
public sealed record ActionSpec(
    string Key,
    string Method,
    string Path,
    IReadOnlyList<string> Args,
    string? Module,
    string? Level,
    string? Screen,
    string Title,
    string? Submit,
    string? Success,
    IReadOnlyList<FieldGroup> Groups);

/// <summary>A labelled block of fields on a form.</summary>
public sealed record FieldGroup(string? Label, IReadOnlyList<Field> Fields);

/// <summary>One input, and everything known about what it will accept.</summary>
public sealed record Field(
    string Name,
    string Label,
    string Type,
    bool Required,
    bool ArgsOnly,
    int? Max,
    int? Min,
    string? Help,
    int? Span,
    IReadOnlyDictionary<string, string>? Options);
