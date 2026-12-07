using System;
using System.Collections.Generic;

namespace Hospital.Data;

/// <summary>
/// How far this computer's clock is from the cloud's, and what to say about it.
/// </summary>
/// <remarks>
/// <para>
/// EVERY TIMESTAMP IN THIS DATABASE COMES FROM THE LOCAL CLOCK. A branch PC set
/// three hours out does not fail, does not warn, and does not look wrong: it
/// writes clinical record times, audit lines and queue entry times that are all
/// three hours out, and the cloud cannot repair them because this node is their
/// author. Synchronisation itself is unaffected — the <c>rev</c> cursor is a
/// local counter, not a time — which is exactly why nothing caught it.
/// </para>
/// <para>
/// THE CHECK IS FREE. Every HTTP response from the cloud carries a <c>Date</c>
/// header, and sign-in always requires the internet, so a measurement is
/// available at the start of every shift without asking for anything.
/// </para>
/// <para>
/// IT WARNS AND DOES NOT BLOCK, BY DEFAULT, AND THAT IS A DELIBERATE CHOICE
/// rather than timidity. A node that refused to sign anybody in because of a
/// clock would stop a hospital working for a reason the staff cannot fix from
/// the screen in front of them, and the failure mode of a wrong threshold — or
/// of a timezone bug in this very file — is the whole branch locked out. So the
/// default is loud: a red banner in the console, a line on the node screen, a
/// Warning in the log, and a sentence in the sign-in response. An operator who
/// would rather refuse can set a ceiling.
/// </para>
/// <para>
/// THE OFFSET IS NOT APPLIED. Correcting timestamps by a measured offset was the
/// other candidate and is rejected: an offset measured once and trusted for a
/// week drifts, a mis-measured one silently falsifies every row rather than one
/// screen, and the database would then disagree with the operating system's own
/// clock with nothing on the machine explaining why. Telling somebody to fix the
/// clock is a worse user experience and a better record.
/// </para>
/// </remarks>
public static class ClockCheck
{
    /// <summary>Past this, say something. Two minutes of drift is ordinary; ten is not.</summary>
    public const int WarnAtSeconds = 120;

    /// <summary>
    /// Past this, the wording stops being advice.
    /// </summary>
    /// <remarks>
    /// An hour is the number because it is what a wrong timezone or a dead CMOS
    /// battery produces, and a day of records stamped an hour wrong is a day
    /// whose charts cannot be read against each other.
    /// </remarks>
    public const int SevereAtSeconds = 3600;

    /// <summary>
    /// Measure, given what the cloud said and what this machine thinks.
    /// </summary>
    /// <param name="serverDate">The <c>Date</c> header from any cloud response.</param>
    /// <param name="localNow">This machine's clock at about the same moment.</param>
    /// <remarks>
    /// THE NETWORK ROUND TRIP IS NOT SUBTRACTED. It is tens of milliseconds on a
    /// link that works and the threshold is two minutes, so correcting for it
    /// would add arithmetic that cannot change any answer this type gives.
    /// </remarks>
    public static double SkewSeconds(DateTimeOffset serverDate, DateTimeOffset localNow) =>
        (localNow - serverDate).TotalSeconds;

    public static bool IsWorthSaying(double skewSeconds) => Math.Abs(skewSeconds) >= WarnAtSeconds;

    public static bool IsSevere(double skewSeconds) => Math.Abs(skewSeconds) >= SevereAtSeconds;

    /// <summary>
    /// The sentence a member of staff reads.
    /// </summary>
    /// <remarks>
    /// IT NAMES THE DIRECTION AND THE REMEDY. "Clock skew detected" tells a
    /// nurse nothing; "this computer's clock is 3 hours behind the hospital's —
    /// ask for it to be corrected, then sign in again" tells them who to call.
    /// </remarks>
    public static string? Explain(double skewSeconds)
    {
        if (!IsWorthSaying(skewSeconds))
        {
            return null;
        }

        var direction = skewSeconds > 0 ? "ahead of" : "behind";
        var amount = Readable(Math.Abs(skewSeconds));

        var sentence = $"This computer's clock is {amount} {direction} the hospital's. "
            + "Everything recorded here is stamped with this computer's time, so it will be "
            + $"{amount} out until the clock is corrected.";

        return IsSevere(skewSeconds)
            ? sentence + " Have it corrected before recording anything else."
            : sentence;
    }

    /// <summary>What to put in a log line.</summary>
    public static Dictionary<string, object?> Facts(double skewSeconds, DateTimeOffset serverDate) =>
        new(3)
        {
            ["skewSeconds"] = Math.Round(skewSeconds, 1),
            ["cloudTime"] = LocalStore.Stamp(serverDate),
            ["severe"] = IsSevere(skewSeconds),
        };

    /// <summary>
    /// A duration in the units a person would use.
    /// </summary>
    /// <remarks>
    /// NOT <c>TimeSpan.ToString()</c>, which renders four minutes as
    /// "00:04:00". This is read aloud over a phone to whoever looks after the
    /// computers.
    /// </remarks>
    private static string Readable(double seconds)
    {
        if (seconds < 90)
        {
            return $"{Math.Round(seconds)} seconds";
        }

        if (seconds < 5400)
        {
            var minutes = (int)Math.Round(seconds / 60);

            return minutes == 1 ? "1 minute" : $"{minutes} minutes";
        }

        if (seconds < 172800)
        {
            var hours = Math.Round(seconds / 3600, 1);

            return hours == 1 ? "1 hour" : $"{hours} hours";
        }

        var days = (int)Math.Round(seconds / 86400);

        return days == 1 ? "1 day" : $"{days} days";
    }
}
