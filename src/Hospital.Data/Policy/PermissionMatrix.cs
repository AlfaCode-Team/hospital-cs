using System;
using System.Collections.Generic;

namespace Hospital.Data.Policy;

/// <summary>
/// SRS 3.2, transcribed cell for cell.
/// </summary>
/// <remarks>
/// <para>
/// THE CLOUD'S TABLE, PORTED — <c>hkm-plugin-hospital/Domain/Services/PermissionMatrix.php</c>.
/// This is a copy of a table that exists on the other side, which is a thing
/// worth being nervous about; the defence is <c>PermissionTests</c>, which
/// parses that PHP file and fails if a single cell differs. The alternative —
/// a branch node with its own idea of who may open the till — is worse than a
/// copy with a guard on it.
/// </para>
/// <para>
/// A MODULE NOT IN THE TABLE DENIES EVERYBODY. That direction is deliberate: a
/// new feature whose permissions were forgotten is unreachable, which somebody
/// reports on the first day. The other default — unlisted means open — is a
/// feature that silently ships to the whole hospital, which nobody reports at
/// all.
/// </para>
/// <para>
/// WHY A BRANCH NODE NEEDS THIS AT ALL. Until now every signed-in person could
/// reach every screen here, and the console said so in a warning card. That was
/// survivable while the node did registration, queues and triage — work the
/// whole clinical staff shares. It stops being survivable the moment a cashier's
/// till and a pharmacy's dispensing are on the same console, and the roles were
/// already present locally: <c>hms_users</c> and <c>hms_user_roles</c> sync down
/// with the password hash blanked.
/// </para>
/// </remarks>
public static class PermissionMatrix
{
    // A = all, C = create/edit, V = view, "" = no access.
    //
    // WRITTEN AS THE PRINTED MATRIX IS WRITTEN — one line per module, roles in a
    // fixed order — so it can be read against the SRS page and against the PHP
    // side by eye as well as by the test.
    //
    // THE ORDER IS THE PHP FILE'S ORDER and PermissionTests compares the two
    // position by position, so a role inserted in the middle on one side and
    // appended on the other is a test failure rather than a silent re-shuffle
    // of everybody's access.
    private static readonly string[] Roles =
        [
            Role.Owner, Role.Admin, Role.Cashier, Role.Triage, Role.Nurse, Role.Doctor, Role.Lab, Role.Pharmacy,
            Role.Radiographer, Role.Midwife, Role.Theatre, Role.BloodBank, Role.Records,
        ];

    private static readonly Dictionary<string, string[]> Cells = new(StringComparer.Ordinal)
    {
        //                      owner admin cashier triage nurse doctor lab pharmacy
        //                      radiographer midwife theatre bloodbank records
        // The eight roles of SRS 3.1, and the five the December 2026 departments
        // brought with them. A = all, C = create/edit, V = view, "" = no access.
        //
        // ════════════════════════════════════════════════════════════════════
        // `owner` AND `admin` ARE 'A' ON EVERY MODULE — the clinical ones too.
        // ════════════════════════════════════════════════════════════════════
        //
        // This node was 'V' for owner on 23 of these rows, and for admin on
        // vitals, consultations and lab, until it was brought level with the
        // cloud. PermissionMatrix.php had already changed in December 2026 and
        // this file had not, so for a while the same person was refused here and
        // allowed there — which is the one way a permission matrix can be worse
        // than either answer, because nobody can predict which they will get.
        //
        // The cloud's reasoning, which is not repeated here beyond this: the old
        // rule made the owner's console a gallery — 98 of 100 screens visible and
        // 49 of 250 buttons pressable — so the person who had bought the system
        // could not add a medicine to their own price list. A clinic whose only
        // doctor has gone home still has to be able to close a consultation.
        //
        // WHAT KEEPS IT HONEST IS THE WRITE STAMP, NOT THE PERMISSION. Every row
        // records the signed-in user who made it, so a consultation written by the
        // owner is visibly written by the owner; and since the audit fallback
        // landed, an act with no audit line of its own still produces one. Nothing
        // is hidden by allowing this.
        //
        // The two roles are still not the same thing, and the difference is SCOPE:
        // owner sees every branch, admin sees this one.
        //
        // DO NOT NARROW THESE WITHOUT CHANGING THE CLOUD FIRST. PermissionTests
        // reads PermissionMatrix.php out of the plugin checkout and fails on the
        // first cell that differs, which is how this drift was found.
        // `cashier` NARROWED to C in December 2026, with the cloud: the desk
        // registers and corrects, and merging two records or deciding who is
        // private belongs to the records office. "Add means create but not
        // undo." The cloud moved first; this follows it, as the note above says
        // it must.
        ["patients"] =      ["A", "A", "C", "V", "V", "V", "V", "V",
                             "V", "V", "V", "V", "A"],
        ["visits"] =        ["A", "A", "A", "C", "C", "C", "C", "C",
                             "C", "C", "C", "V", "V"],
        ["vitals"] =        ["A", "A", "V", "A", "A", "V", "", "",
                             "", "A", "V", "", ""],
        ["consultations"] = ["A", "A", "", "", "V", "A", "", "V",
                             "V", "C", "V", "", "V"],
        ["lab"] =           ["A", "A", "V", "", "V", "C", "A", "",
                             "", "V", "V", "C", ""],
        ["procedures"] =    ["A", "A", "V", "", "A", "C", "", "",
                             "C", "C", "A", "", ""],

        // The ward. A doctor admits and discharges; a nurse runs the bed board,
        // the rounds and the drug trolley all day, so nursing is 'A' here while
        // remaining 'C' on procedures - the ward IS the nurse's screen. A midwife
        // runs the maternity ward on exactly the same terms.
        ["inpatient"] =     ["A", "A", "V", "V", "A", "C", "", "V",
                             "V", "A", "C", "V", "V"],

        // Money. The new departments raise the charge for the work they do - a
        // scan, a delivery, a theatre list - which is a 'C', the same as the
        // pharmacy's. Taking payment and reversing one stays with the desk.
        ["billing"] =       ["A", "A", "A", "", "", "", "", "C",
                             "C", "C", "C", "C", ""],

        // The diary. Reception runs it; a doctor books a review from the
        // consulting room, so they create too. Only an admin edits the rota or
        // decides leave - both are management, not clinical, acts.
        ["appointments"] =  ["A", "A", "C", "V", "C", "C", "", "",
                             "C", "C", "C", "", "V"],

        // Who pays. The cashier runs it day to day - attaching a card at
        // reception is a C - and only an admin may DECIDE a claim or take a bill
        // back off a payer, because both move money between a company and a
        // patient after the fact.
        ["payers"] =        ["A", "A", "C", "", "", "", "", "",
                             "", "", "", "", "V"],
        ["debts"] =         ["A", "A", "A", "", "", "", "", "",
                             "", "", "", "", ""],
        ["stock"] =         ["A", "A", "V", "", "", "V", "", "A",
                             "V", "V", "C", "C", ""],

        // Buying and the store. The pharmacy runs it - raising orders, booking
        // deliveries in, counting - and only an admin APPROVES: an order is the
        // hospital's money and a stock take posts irreversible adjustments.
        ["procurement"] =   ["A", "A", "", "", "V", "", "V", "C",
                             "V", "V", "V", "V", ""],
        ["pos"] =           ["A", "A", "C", "", "", "", "", "A",
                             "", "", "", "", ""],

        // The accounts office. Nobody clinical, and the cashier only looks: a
        // till reconciles against cash in a drawer (3.3), and the bank
        // reconciles against somebody else's statement. Different job.
        ["accounting"] =    ["A", "A", "V", "", "", "", "", "",
                             "", "", "", "", ""],
        ["expenses"] =      ["A", "A", "C", "", "", "", "", "",
                             "", "", "", "", ""],

        // The asset register. The pharmacy and the lab look after the machines
        // they use, so they can record a service; buying and retiring equipment
        // is the administrator's. An X-ray tube, an anaesthetic machine and a
        // blood fridge are the same arrangement.
        ["assets"] =        ["A", "A", "", "", "C", "V", "C", "C",
                             "C", "C", "C", "C", ""],
        ["reports"] =       ["A", "A", "V", "", "", "", "", "V",
                             "V", "V", "V", "V", "A"],

        // Asking somebody else first. EVERYBODY may raise a request - the clerk
        // who needs a visit reopened is the one who knows why - and only an
        // administrator decides one. A 'V' here is the right to ask and to see
        // your own; 'A' is the approvals desk.
        ["approvals"] =     ["A", "A", "V", "V", "V", "V", "V", "V",
                             "V", "V", "V", "V", "V"],
        ["admin"] =         ["A", "A", "", "", "", "", "", "",
                             "", "", "", "", ""],

        // Not a row of the printed matrix. Sync is machine-to-machine (SRS 7)
        // and the branch server authenticates with its own key, not a login; the
        // row exists so the admin's "Sync now" button (SYNC-2) has a permission
        // to sit behind.
        ["sync"] =          ["A", "A", "", "", "", "", "", "",
                             "", "", "", "", ""],

        // ====================================================================
        // THE DEPARTMENTS ADDED IN DECEMBER 2026
        // ====================================================================
        //
        // THIS NODE HAS NO SCREEN FOR ANY OF THEM, and the rows belong here
        // anyway. The matrix answers "what may this person do", and the people
        // holding these roles do ordinary front-desk work on this console - a
        // midwife opens a visit, a records officer registers a patient. Omitting
        // the rows did not withhold a theatre screen that does not exist; it
        // withheld the queue.
        //
        // Each row follows the shape of the eight above: the department that OWNS
        // the work gets 'A', the clinician who ORDERS it gets 'C', and everybody
        // who must read a result to treat the patient gets 'V'.
        ["radiology"] =     ["A", "A", "V", "", "V", "C", "", "",
                             "A", "V", "V", "", "V"],
        ["maternity"] =     ["A", "A", "V", "V", "C", "C", "", "",
                             "V", "A", "V", "V", "V"],
        ["theatre"] =       ["A", "A", "V", "", "C", "C", "", "V",
                             "V", "C", "A", "V", "V"],
        ["bloodbank"] =     ["A", "A", "V", "", "C", "C", "C", "",
                             "", "C", "C", "A", "V"],
        ["coding"] =        ["A", "A", "V", "V", "V", "C", "V", "V",
                             "V", "C", "V", "V", "A"],
        ["dhis2"] =         ["A", "A", "", "", "", "", "", "",
                             "", "", "", "", "A"],
        ["mobilemoney"] =   ["A", "A", "C", "", "", "", "", "C",
                             "", "", "", "", "V"],
    };

    /// <summary>The two cells the matrix writes in words rather than a letter.</summary>
    private static readonly Dictionary<string, Dictionary<string, string>> Scopes = new(StringComparer.Ordinal)
    {
        ["reports"] = new(StringComparer.Ordinal)
        {
            [Role.Cashier] = Scope.OwnShift,
            [Role.Pharmacy] = Scope.OwnShift,
        },

        // "branch only"
        ["admin"] = new(StringComparer.Ordinal) { [Role.Admin] = Scope.Branch },
    };

    /// <summary>Every module name the matrix knows, in the printed order.</summary>
    public static IReadOnlyList<string> Modules { get; } = [.. Cells.Keys];

    public static bool Exists(string module) => Cells.ContainsKey(Key(module));

    /// <summary>What ONE role may do with one module.</summary>
    public static Grant ForRole(string role, string module)
    {
        if (!Cells.TryGetValue(Key(module), out var row))
        {
            return Grant.None;
        }

        var index = Array.IndexOf(Roles, role);

        if (index < 0)
        {
            // A ROLE THE MATRIX DOES NOT KNOW GETS NOTHING. The roles come from
            // hms_user_roles, which synchronises — so a cloud that adds a ninth
            // role reaches this node before this table does, and the safe answer
            // to "what may a role I have never heard of do" is nothing.
            return Grant.None;
        }

        var level = AccessLevel.Parse(row[index]);

        if (string.Equals(level, AccessLevel.None, StringComparison.Ordinal))
        {
            return Grant.None;
        }

        var scope = Scopes.TryGetValue(Key(module), out var named) && named.TryGetValue(role, out var written)
            ? written
            : Role.SeesEveryBranch(role) ? Scope.Global : Scope.Branch;

        return Grant.Of(level, scope);
    }

    /// <summary>
    /// What a PERSON may do, holding every role they hold.
    /// </summary>
    /// <remarks>
    /// SRS 3.1: "One person can hold more than one role if the Branch Admin
    /// allows it." Holding one role must never take away what another gives, so
    /// the grants widen rather than being looked up in priority order.
    /// </remarks>
    public static Grant ForRoles(IEnumerable<string>? roles, string module)
    {
        var grant = Grant.None;

        if (roles is null)
        {
            return grant;
        }

        foreach (var role in roles)
        {
            grant = grant.WidenedBy(ForRole(role, module));
        }

        return grant;
    }

    public static bool Allows(IEnumerable<string>? roles, string module, string needed) =>
        ForRoles(roles, module).Allows(needed);

    /// <summary>
    /// The whole matrix for one person, which is what the console renders.
    /// </summary>
    /// <remarks>
    /// SENT ONCE AT SIGN-IN SO THE CLIENT NEVER GUESSES, and never shows a
    /// control that answers 403. UI-2 asks for "only the modules allowed for the
    /// user's role"; a console that worked it out from the role names would be a
    /// third copy of this table.
    /// </remarks>
    public static IReadOnlyDictionary<string, Grant> Describe(IEnumerable<string>? roles)
    {
        var described = new Dictionary<string, Grant>(Cells.Count, StringComparer.Ordinal);

        foreach (var module in Modules)
        {
            var grant = ForRoles(roles, module);

            if (!grant.Denied)
            {
                described[module] = grant;
            }
        }

        return described;
    }

    private static string Key(string module) => (module ?? "").Trim().ToLowerInvariant();
}
