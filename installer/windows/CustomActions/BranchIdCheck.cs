using System;
using WixToolset.Dtf.WindowsInstaller;

namespace NodeCustomActions
{
    /// <summary>
    /// Run by the branch page's Next button (DoAction), before the page is left.
    /// </summary>
    public static class BranchIdCheck
    {
        /// <summary>
        /// Sets HMS_BRANCH_ID_OK to "1" when HMS_BRANCH_ID is a UUID, and
        /// rewrites HMS_BRANCH_ID into the cloud's own form; "0" otherwise.
        /// </summary>
        /// <remarks>
        /// THE CLOUD STORES BRANCH IDS AS DASHED LOWERCASE UUIDS (hms_branches.id,
        /// CHAR(36)), and the node compares them as strings. So the 32-digit form
        /// without dashes is accepted - it is what a copy from some tools gives -
        /// and normalised, rather than written to .env in a form that would never
        /// match. A branch CODE pasted into this box, the commonest mistake, fails.
        ///
        /// ALWAYS RETURNS SUCCESS. A failure from a DoAction ends the whole
        /// installation; the verdict is a property the dialog reads instead.
        /// </remarks>
        [CustomAction]
        public static ActionResult CheckBranchId(Session session)
        {
            var raw = (session["HMS_BRANCH_ID"] ?? string.Empty).Trim();

            if (Guid.TryParseExact(raw, "D", out var id) || Guid.TryParseExact(raw, "N", out id))
            {
                session["HMS_BRANCH_ID"] = id.ToString("D");
                session["HMS_BRANCH_ID_OK"] = "1";
            }
            else
            {
                session["HMS_BRANCH_ID_OK"] = "0";
                session.Log("CheckBranchId: '{0}' is not a branch id.", raw);
            }

            // THE CLOUD ADDRESS MAY BE TYPED WITHOUT A SCHEME OR A PORT, such as
            // redsea.hms.local on the hospital's own network. The node needs an
            // absolute URL, so it is completed here: kept as typed when it says
            // http:// or https://, otherwise whichever scheme answers /ping.
            // Empty stays empty - the node is then installed unpaired.
            var peer = (session["HMS_SYNC_PEER_URL"] ?? string.Empty).Trim();

            if (peer.Length > 0)
            {
                try
                {
                    session["HMS_SYNC_PEER_URL"] = BranchDirectory.Complete(peer);
                }
                catch (Exception exception)
                {
                    session.Log("CheckBranchId: the cloud address was left as typed: {0}", exception.Message);
                }
            }

            return ActionResult.Success;
        }
    }
}
