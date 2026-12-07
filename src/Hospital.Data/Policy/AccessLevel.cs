using System;

namespace Hospital.Data.Policy;

/// <summary>
/// The four cells of the SRS 3.2 matrix — "A = full access, V = view only,
/// C = create/edit, blank = no access."
/// </summary>
/// <remarks>
/// <para>
/// PORTED FROM <c>hkm-plugin-hospital/Domain/ValueObjects/AccessLevel.php</c>,
/// NOT INVENTED HERE. The strings are a vocabulary this node shares with the
/// cloud — they appear in <c>hms_access_grants.level</c>, which synchronises —
/// so a second spelling would be the same class of fault as the visit statuses
/// that did not match. <c>VocabularyTests</c> parses the PHP and fails if they
/// drift.
/// </para>
/// <para>
/// THE ORDER IS THE ORDER OF POWER and <see cref="Permits"/> depends on it.
/// <c>Create</c> and <c>All</c> differ in one thing, and it is the thing that
/// matters: an <c>All</c> may DESTROY — void a sale, cancel a visit, adjust
/// stock downwards. A nurse records what she did; she does not unrecord it.
/// </para>
/// </remarks>
public static class AccessLevel
{
    public const string None = "";

    public const string View = "view";

    public const string Create = "create";

    public const string All = "all";

    /// <summary>Where each level sits in the order of power.</summary>
    public static int Rank(string level) => level switch
    {
        All => 3,
        Create => 2,
        View => 1,
        _ => 0,
    };

    /// <summary>Does holding <paramref name="held"/> satisfy a need for <paramref name="needed"/>?</summary>
    /// <remarks>
    /// THE <c>!= None</c> IS NOT REDUNDANT. Without it, a requirement of
    /// <c>None</c> would be satisfied by holding <c>None</c> — so a module whose
    /// cell is blank would be reachable by anybody who asked for nothing, which
    /// is what a careless caller passing a default would do.
    /// </remarks>
    public static bool Permits(string held, string needed) =>
        !string.Equals(held, None, StringComparison.Ordinal) && Rank(held) >= Rank(needed);

    /// <summary>
    /// Read a level written any of the ways the matrix and the database write it.
    /// </summary>
    /// <remarks>
    /// THE SINGLE LETTERS ARE THE MATRIX'S OWN SPELLING and the long words are
    /// the column's, because <c>hms_access_grants.level</c> holds
    /// <c>view|create|all</c>. Both reach this method, so both are accepted —
    /// exactly as the cloud's <c>parse()</c> does.
    /// </remarks>
    public static string Parse(string? value)
    {
        var text = (value ?? "").Trim().ToLowerInvariant();

        return text switch
        {
            "a" or "all" or "write" or "manage" => All,
            "c" or "create" or "edit" => Create,
            "v" or "view" or "read" => View,
            "" or "none" => None,
            _ => throw new AlfacodeTeam.ServicePlatform.Exceptions.DomainException(
                $"Unknown access level \"{value}\". Expected one of: view, create, all."),
        };
    }

    public static string Label(string level) => level switch
    {
        All => "Full access",
        Create => "Create and edit",
        View => "View only",
        _ => "No access",
    };
}

/// <summary>
/// How WIDE a grant reaches — the two cells of SRS 3.2 that are not a letter.
/// </summary>
/// <remarks>
/// <para>
/// "Reports and dashboards" says <em>own shift</em> for the cashier and the
/// pharmacy; "Users, branches…" says <em>branch only</em> for the admin. Those
/// two cells are the whole reason this type exists. Collapsing them into the
/// letter grid would make the cashier's reports either invisible — wrong, 8.3
/// gives the cashier a dashboard — or the whole branch's, which is the kind of
/// wrong nobody notices until a cashier reads the hospital's takings.
/// </para>
/// <para>
/// A SCOPE NARROWS AND NEVER WIDENS. A level of <c>None</c> at any scope is
/// still no access.
/// </para>
/// </remarks>
public static class Scope
{
    /// <summary>Every branch — the owner, and only the owner.</summary>
    public const string Global = "global";

    /// <summary>This branch's rows.</summary>
    public const string Branch = "branch";

    /// <summary>Only what this user recorded on this shift.</summary>
    public const string OwnShift = "own_shift";

    public static int Rank(string scope) => scope switch
    {
        Global => 2,
        Branch => 1,
        _ => 0,
    };

    public static bool Reaches(string held, string needed) => Rank(held) >= Rank(needed);

    public static string Label(string scope) => scope switch
    {
        Global => "Every branch",
        Branch => "This branch",
        _ => "Own shift only",
    };
}

/// <summary>
/// One cell of the matrix: what somebody may do, and how far it reaches.
/// </summary>
public sealed record Grant
{
    public string Level { get; init; } = AccessLevel.None;

    public string Scope { get; init; } = Policy.Scope.OwnShift;

    public static readonly Grant None = new();

    public static Grant Of(string level, string scope = Policy.Scope.Branch) =>
        string.Equals(level, AccessLevel.None, StringComparison.Ordinal)
            ? None
            : new Grant { Level = level, Scope = scope };

    public bool Denied => string.Equals(Level, AccessLevel.None, StringComparison.Ordinal);

    public bool Allows(string needed) => AccessLevel.Permits(Level, needed);

    /// <summary>
    /// The wider of two grants.
    /// </summary>
    /// <remarks>
    /// A PERSON MAY HOLD SEVERAL ROLES (SRS 3.1: "One person can hold more than
    /// one role if the Branch Admin allows it"), and holding one must never take
    /// away what another gives. Level and scope widen INDEPENDENTLY: a doctor who
    /// is also an owner reads reports globally at the owner's level, and nothing
    /// about combining the two can produce a grant narrower than either.
    /// </remarks>
    public Grant WidenedBy(Grant other)
    {
        if (Denied)
        {
            return other;
        }

        if (other.Denied)
        {
            return this;
        }

        return new Grant
        {
            Level = AccessLevel.Permits(Level, other.Level) ? Level : other.Level,
            Scope = Policy.Scope.Reaches(Scope, other.Scope) ? Scope : other.Scope,
        };
    }
}
