using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hospital.Data.Policy;

namespace Hospital.Screens.Api.Contracts;

/// <summary>
/// The branch console's screens: which ones this person has, and what is on them.
/// </summary>
public interface IScreenService
{
    /// <summary>The sidebar this caller gets — only screens their roles may open.</summary>
    Task<NavView> NavAsync(Caller caller, CancellationToken cancellationToken = default);

    /// <summary>One page of one list screen.</summary>
    Task<ListView> ListAsync(ListQuery query, Caller caller, CancellationToken cancellationToken = default);

    /// <summary>One record, with its panels filled.</summary>
    Task<DetailView> DetailAsync(DetailQuery query, Caller caller, CancellationToken cancellationToken = default);

    /// <summary>The form one action asks for, so the console can draw it.</summary>
    /// <param name="id">
    /// The record the form is being opened on, where there is one. An action
    /// that CHANGES a row answers with that row's current values so the console
    /// can fill the boxes in; anything else ignores it.
    /// </param>
    Task<FormView> FormAsync(
        string action,
        string? id,
        Caller caller,
        CancellationToken cancellationToken = default);

    /// <summary>Carry out one action.</summary>
    Task<WriteResult> WriteAsync(WriteRequest request, Caller caller, CancellationToken cancellationToken = default);
}

/// <summary>A request to carry out one action.</summary>
public sealed class WriteRequest
{
    public string Action { get; set; } = "";

    /// <summary>The record the action acts on, where it acts on one.</summary>
    public string? Id { get; set; }

    public Dictionary<string, object?> Values { get; set; } = new();
}

/// <summary>What happened.</summary>
public sealed record WriteResult(string Id, string Message);

/// <summary>A form, as declared by the cloud, ready to draw.</summary>
/// <param name="Values">
/// The row's values today, keyed by field name, for an action that changes an
/// existing row. Null for everything else — an insert has nothing to show, and
/// a transition or a void asks for what comes NEXT, not for what is there now.
/// </param>
/// <param name="KeepsBlank">
/// True when leaving a box empty keeps the stored value rather than clearing
/// it, which is what an update does. The console says so
/// next to a filled-in form, because a person who clears a box and presses save
/// is otherwise told the save worked and sees the old value come back.
/// </param>
public sealed record FormView(
    string Action,
    string Title,
    string? Submit,
    bool NeedsId,
    IReadOnlyList<FormGroup> Groups,
    IReadOnlyDictionary<string, object?>? Values = null,
    bool KeepsBlank = false);

/// <summary>One labelled block of inputs.</summary>
public sealed record FormGroup(string? Label, IReadOnlyList<FormField> Fields);

/// <summary>One input.</summary>
public sealed record FormField(
    string Name,
    string Label,
    string Type,
    bool Required,
    int? Max,
    int? Min,
    string? Help,
    int? Span,
    IReadOnlyDictionary<string, string>? Options);

/// <summary>A request for a page of a list screen.</summary>
public sealed class ListQuery
{
    public string Screen { get; set; } = "";

    public string? Q { get; set; }

    public int Page { get; set; } = 1;

    public int Size { get; set; }

    /// <summary>
    /// Voided rows are hidden unless asked for.
    /// </summary>
    /// <remarks>
    /// This node never deletes: a cancelled visit and a corrected bill are still
    /// rows, carrying who voided them and why. They are out of the way by
    /// default and reachable on purpose, because "where did that record go" has
    /// to have an answer at a reception desk.
    /// </remarks>
    public bool Voided { get; set; }

    /// <summary>
    /// The day a screen of figures is about (<c>YYYY-MM-DD</c>), where it takes
    /// one. Empty means today, in this machine's time zone.
    /// </summary>
    public string? Date { get; set; }

    /// <summary>The first day of a range of figures, inclusive.</summary>
    public string? From { get; set; }

    /// <summary>The last day of a range of figures, inclusive.</summary>
    public string? To { get; set; }
}

/// <summary>A request for one record.</summary>
public sealed class DetailQuery
{
    public string Screen { get; set; } = "";

    public string Id { get; set; } = "";
}

/// <summary>The sidebar, already filtered.</summary>
public sealed record NavView(IReadOnlyList<NavSection> Sections);

/// <summary>One sidebar group and the rows in it this caller may open.</summary>
public sealed record NavSection(string Id, string Label, IReadOnlyList<NavItem> Items)
{
    /// <summary>
    /// True when this is the caller's own work: Overview and Messages, or a
    /// section where they may write at least one row. A section they may only
    /// read is somebody else's department; the console keeps it out of the
    /// way until asked, because a menu of every door in the hospital confuses.
    /// </summary>
    public bool Own { get; init; } = true;
}

/// <summary>One sidebar row.</summary>
public sealed record NavItem(
    string Id,
    string Label,
    string? Icon,
    string? About,
    string Kind,
    bool MayWrite);

/// <summary>A page of rows, and enough to draw the pager and the empty state.</summary>
public sealed record ListView(
    string Screen,
    string Label,
    string? About,
    string? Empty,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows,
    long Total,
    int Page,
    int Size,
    IReadOnlyList<string> Omitted,
    IReadOnlyList<ActionOffer> Actions,
    IReadOnlyList<string> Columns)
{
    /// <summary>
    /// <c>list</c>, or the kind of a screen of figures: <c>facts</c>,
    /// <c>dashboard</c> or <c>reports</c>. Those carry <see cref="Facts"/> and
    /// no rows.
    /// </summary>
    public string Kind { get; init; } = "list";

    /// <summary>The figures, shaped as the cloud's own endpoint shapes them.</summary>
    public IReadOnlyDictionary<string, object?>? Facts { get; init; }

    /// <summary>The arguments this screen takes (<c>date</c>, or <c>from</c> and <c>to</c>).</summary>
    public IReadOnlyList<string> Period { get; init; } = [];

    /// <summary>The values those arguments actually had, defaults included.</summary>
    public IReadOnlyDictionary<string, string> Args { get; init; } =
        new Dictionary<string, string>(0, StringComparer.Ordinal);

    /// <summary>Where a figure leads, keyed by its payload key (<c>queue:waiting_doctor</c>).</summary>
    public IReadOnlyDictionary<string, string> Links { get; init; } =
        new Dictionary<string, string>(0, StringComparer.Ordinal);
}

/// <summary>One record and its panels.</summary>
public sealed record DetailView(
    string Screen,
    string Title,
    string? About,
    IReadOnlyDictionary<string, object?> Record,
    IReadOnlyList<string> Head,
    IReadOnlyList<PanelView> Panels,
    IReadOnlyList<ActionOffer> Actions);

/// <summary>A panel's rows.</summary>
public sealed record PanelView(
    string Id,
    string Label,
    string? Empty,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows,
    IReadOnlyList<string> Columns);

/// <summary>
/// A write this caller may make from this screen.
/// </summary>
/// <remarks>
/// OFFERED ONLY WHERE IT WOULD SUCCEED. The console's rule throughout is that a
/// person is not shown a door that answers 403 — so an action whose module and
/// level this caller does not hold is not in this list at all, rather than
/// present and failing when pressed.
/// </remarks>
public sealed record ActionOffer(
    string Key,
    string Title,
    string? Submit,
    string Method,
    bool Supported,
    string? Unsupported);
