using System.Collections.Generic;

namespace Hospital.Screens.Domain;

/// <summary>What one action does to the database.</summary>
public enum WriteOp
{
    /// <summary>A new row in the action's own table.</summary>
    Insert,

    /// <summary>A new row in a child table, carrying the parent's id.</summary>
    InsertChild,

    /// <summary>Change the columns the form collected, on the row named by the path.</summary>
    Update,

    /// <summary>Mark the row voided. This node never deletes.</summary>
    Void,

    /// <summary>Move the row's state on: a status, a timestamp, who did it.</summary>
    Transition,
}

/// <summary>
/// The plan for one action, resolved against the schema at startup.
/// </summary>
/// <remarks>
/// <para>
/// RESOLVED ONCE AND CHECKED, which is the point of the type. Every column named
/// here was looked up in the live schema when the node started; an action whose
/// table or columns are not there is not given a plan at all, it is recorded as
/// unsupported WITH THE REASON. That way the console can grey the button and say
/// why, instead of offering a write that fails halfway and leaves a row behind.
/// </para>
/// </remarks>
public sealed record WritePlan(
    string Key,
    string Table,
    WriteOp Op,
    string? ParentColumn,
    IReadOnlyList<string> Fields,
    IReadOnlyDictionary<string, StampValue> Stamps,
    IReadOnlyDictionary<string, StampValue> Fill,
    IReadOnlyCollection<string> Mandatory);

/// <summary>Where a stamped column's value comes from.</summary>
public enum StampKind
{
    /// <summary>The time of the write.</summary>
    Now,

    /// <summary>The signed-in person's user id.</summary>
    User,

    /// <summary>A constant the pattern fixes — a status name, a flag.</summary>
    Literal,

    /// <summary>A value the form collected, under its own name.</summary>
    Field,

    /// <summary>The branch's next document number of a kind.</summary>
    Number,

    /// <summary>A value read off the row another column points at.</summary>
    Copy,
}

/// <summary>
/// Where a copied value is read from: <c>Column</c> of <c>Table</c>, for the row
/// whose id is the value of <c>Via</c>.
/// </summary>
/// <remarks>
/// A LAB ORDER NEEDS THE PATIENT AND THE FORM ONLY NAMES THE VISIT. The cloud's
/// service reads the visit and copies the patient across; so does this, with the
/// same two facts and no guess in between. <c>Via</c> is either the parent id the
/// path carries or a field the form collected, never anything else.
/// </remarks>
public sealed record Copy(string Table, string Column, string Via);

/// <inheritdoc cref="StampKind"/>
public sealed record StampValue(StampKind Kind, string? Text, Copy? From = null);
