using System.Collections.Generic;

namespace Hospital.Screens.Domain;

/// <summary>
/// Where one screen's rows come from: a table, an order, and the columns the
/// row needs that the table itself does not hold.
/// </summary>
/// <remarks>
/// <para>
/// THE CLOUD DOES NOT DECLARE THIS, which is the whole reason this type exists.
/// Its console says a visit row shows a <c>patient_name</c>; which table that
/// comes from and how it is reached lives in PHP repositories. So the mapping is
/// authored in <c>console-screens.json</c> and checked, every column of it,
/// against the embedded schema by <c>ScreenTests</c>, which runs every one of
/// the statements; <c>ListQueryTests</c> reads the rows back.
/// </para>
/// <para>
/// A COLUMN IS NEVER INVENTED. Where the branch schema genuinely cannot answer a
/// column the cloud's row asks for, it is named in <see cref="Omit"/> and the
/// slot renders empty. That is a declaration with a reason beside it, rather
/// than a plausible value nobody can trace to a record.
/// </para>
/// </remarks>
public sealed record QuerySpec(
    string Screen,
    string Table,
    string? Order,
    string? Where,
    IReadOnlyList<string> Search,
    IReadOnlyDictionary<string, Derived> Columns,
    IReadOnlyList<string> Omit,

    // ONE COLUMN TO COLLAPSE THE ROWS ONTO, AND ONE SCREEN NEEDS IT.
    // `referral-partners` is a row per FACILITY, not a row per referral: the
    // cloud reads it as a GROUP BY facility_name with three counts beside it,
    // and without this the same hospital would appear once for every patient
    // ever sent there. Every other screen leaves it null, and the builder adds
    // no GROUP BY at all when it is.
    string? Group = null);

/// <summary>
/// A column assembled rather than selected: the same column under another name,
/// one hop through a foreign key, or an expression.
/// </summary>
/// <remarks>
/// EXACTLY ONE OF THE THREE IS SET. <see cref="Expr"/> is raw SQL and is the
/// reason this type is not built from anything a request carries: it comes from
/// a file in the assembly, never from a caller, and <c>ConsoleReader</c> has no
/// path that would let a parameter reach it.
/// </remarks>
public sealed record Derived(string? Alias, Join? Join, string? Expr);

/// <summary>One hop: read <c>Column</c> from <c>Table</c> where its id matches <c>Via</c>.</summary>
public sealed record Join(string Via, string Table, string Column);

/// <summary>
/// A panel's rows: the same query a list screen runs, hung off a parent.
/// </summary>
/// <remarks>
/// A patient's allergies are <c>hms_patient_allergies</c> where
/// <c>patient_id</c> is this patient. The only thing a panel adds to a list
/// query is which column points back at the record it is shown inside, and that
/// column is declared rather than guessed — the guess that nearly wrote a
/// purchase order into the birth register was a parent column inferred from a
/// path.
/// </remarks>
public sealed record PanelSpec(QuerySpec Query, string Parent);
