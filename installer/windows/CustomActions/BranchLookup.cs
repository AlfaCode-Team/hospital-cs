using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using WixToolset.Dtf.WindowsInstaller;

namespace NodeCustomActions
{
    /// <summary>
    /// The "Connect to your hospital" page and the branch list after it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE BRANCH ID IS A UUID AND NOBODY SHOULD TYPE ONE. A transposed
    /// character gives a node that starts, serves and syncs, and files the
    /// clinic's patients under a branch that does not exist. So the installer
    /// does what the node's setup screen does: an administrator signs in, the
    /// cloud sends its list, and the person picks.
    /// </para>
    /// <para>
    /// BOTH ACTIONS ALWAYS RETURN SUCCESS. A failure from a DoAction ends the
    /// installation; the verdict is HMS_BRANCH_LOOKUP_OK, which the dialogs read.
    /// </para>
    /// </remarks>
    public static class BranchLookup
    {
        /// <summary>The list box's property; its value is the picked branch id.</summary>
        private const string Pick = "HMS_BRANCH_PICK";

        /// <summary>
        /// The list's one built-in row (BranchSettingsDlg.wxs): "none of these".
        /// It is persistent, so it is never deleted, and picking it changes nothing.
        /// </summary>
        private const string Manual = "manual";

        /// <summary>
        /// Run by Next on ConnectCloudDlg. Signs in, fills the list box, and sets
        /// HMS_BRANCH_LOOKUP_OK and HMS_BRANCH_LOOKUP_MESSAGE.
        /// </summary>
        [CustomAction]
        public static ActionResult FindBranches(Session session)
        {
            session["HMS_BRANCH_LOOKUP_OK"] = "0";

            BranchLookupResult result;

            try
            {
                result = BranchDirectory.Find(
                    session["HMS_SYNC_PEER_URL"],
                    session["HMS_CLOUD_USER"],
                    session["HMS_CLOUD_PASSWORD"]);
            }
            catch (Exception exception)
            {
                // Logged by type and message only: nothing here holds the password.
                session.Log("FindBranches: {0}: {1}", exception.GetType().Name, exception.Message);
                result = new BranchLookupResult
                {
                    Message = "The branches could not be read: " + exception.Message
                        + " You can still type the branch id by hand.",
                };
            }

            // THE ADDRESS THAT ANSWERED IS THE ONE STORED, so "redsea.hms.local"
            // typed here reaches .env as the https:// or http:// form that worked.
            if (!string.IsNullOrEmpty(result.Root))
            {
                session["HMS_SYNC_PEER_URL"] = result.Root;
            }

            session.Log("FindBranches: {0} at {1}: {2}",
                result.Ok ? result.Branches.Count + " branch(es)" : "no list",
                result.Root ?? "(unreached)",
                result.Message);

            if (!result.Ok)
            {
                session["HMS_BRANCH_LOOKUP_MESSAGE"] = result.Message;
                return ActionResult.Success;
            }

            // The password has done its one job.
            session["HMS_CLOUD_PASSWORD"] = string.Empty;

            Fill(session, result.Branches);

            var choices = new StringBuilder();

            foreach (var branch in result.Branches)
            {
                choices.Append(branch.Id).Append('|').Append(branch.Code).Append(';');
            }

            session["HMS_BRANCH_CHOICES"] = choices.ToString();

            // PRESELECT THE BRANCH ALREADY ON FILE, on an upgrade, so pressing Next
            // keeps it; otherwise the first active one.
            var current = session["HMS_BRANCH_ID"] ?? string.Empty;
            var preselect = result.Branches.FirstOrDefault(b => string.Equals(b.Id, current, StringComparison.OrdinalIgnoreCase))
                ?? result.Branches.FirstOrDefault(b => b.IsActive)
                ?? result.Branches[0];

            session[Pick] = preselect.Id;
            session["HMS_BRANCH_LOOKUP_MESSAGE"] = result.Branches.Count == 1
                ? "Signed in to " + Host(result.Root) + ". This account sees one branch - check it is this PC's."
                : "Signed in to " + Host(result.Root) + ". Pick the branch this PC belongs to.";
            session["HMS_BRANCH_LOOKUP_OK"] = "1";

            return ActionResult.Success;
        }

        /// <summary>
        /// Run by Next on PickBranchDlg: the picked row becomes HMS_BRANCH_ID and HMS_BRANCH_CODE.
        /// </summary>
        [CustomAction]
        public static ActionResult UseBranch(Session session)
        {
            var picked = session[Pick] ?? string.Empty;

            foreach (var entry in (session["HMS_BRANCH_CHOICES"] ?? string.Empty).Split(';'))
            {
                var parts = entry.Split('|');

                if (parts.Length == 2 && string.Equals(parts[0], picked, StringComparison.OrdinalIgnoreCase))
                {
                    session["HMS_BRANCH_ID"] = parts[0];
                    session["HMS_BRANCH_CODE"] = parts[1];
                    session.Log("UseBranch: {0} ({1}).", parts[0], parts[1]);
                    break;
                }
            }

            return ActionResult.Success;
        }

        /// <summary>
        /// Replaces the list box's rows with these branches.
        /// </summary>
        /// <remarks>
        /// <para>
        /// TEMPORARY ROWS, BECAUSE THE DATABASE IS READ-ONLY while the UI runs.
        /// The ListBox table exists because the .wxs asks for it with EnsureTable.
        /// </para>
        /// <para>
        /// A LIST BOX READS ITS ROWS WHEN ITS DIALOG IS CREATED, which is why the
        /// list is on a page of its own that this action runs before: a box on
        /// the same page as the button would go on showing the rows it opened with.
        /// </para>
        /// <para>
        /// THE ORDER NUMBERS MOVE ON WITH EVERY LOOKUP. Back, then Find again,
        /// deletes the last lookup's rows first; if Windows Installer ever refuses
        /// that, fresh order numbers still cannot collide with them.
        /// </para>
        /// </remarks>
        private static void Fill(Session session, IList<BranchRow> branches)
        {
            int round;
            int.TryParse(session["HMS_BRANCH_LOOKUP_ROUND"], out round);
            round++;
            session["HMS_BRANCH_LOOKUP_ROUND"] = round.ToString();

            using (var old = session.Database.OpenView(
                "SELECT `Property`, `Order`, `Value`, `Text` FROM `ListBox` WHERE `Property` = '" + Pick
                + "' AND `Value` <> '" + Manual + "'"))
            {
                old.Execute();

                var rows = new List<Record>();

                for (var row = old.Fetch(); row != null; row = old.Fetch())
                {
                    rows.Add(row);
                }

                foreach (var row in rows)
                {
                    try
                    {
                        old.Modify(ViewModifyMode.Delete, row);
                    }
                    catch (InstallerException exception)
                    {
                        session.Log("FindBranches: an earlier row stays in the list: {0}", exception.Message);
                    }
                    finally
                    {
                        row.Dispose();
                    }
                }
            }

            using (var view = session.Database.OpenView("SELECT `Property`, `Order`, `Value`, `Text` FROM `ListBox`"))
            {
                view.Execute();

                var order = round * 1000;

                foreach (var branch in branches)
                {
                    using (var row = new Record(4))
                    {
                        row[1] = Pick;
                        row[2] = ++order;
                        row[3] = branch.Id;
                        row[4] = Label(branch);
                        view.Modify(ViewModifyMode.InsertTemporary, row);
                    }
                }
            }
        }

        private static string Label(BranchRow branch)
        {
            var label = string.IsNullOrEmpty(branch.Code) ? branch.Name : branch.Code + " - " + branch.Name;

            if (!branch.IsActive)
            {
                label += "   (closed on the cloud)";
            }

            // ListBox.Text is a 64-character column.
            return label.Length > 64 ? label.Substring(0, 61) + "..." : label;
        }

        private static string Host(string root)
        {
            Uri uri;
            return Uri.TryCreate(root, UriKind.Absolute, out uri) ? uri.Authority : root;
        }
    }
}
