using System;
using System.Runtime.InteropServices;

namespace Hospital.Node;

/// <summary>
/// Whether this process owns the window it is printing into, and what to do about it.
/// </summary>
/// <remarks>
/// <para>
/// THE REPORTED FAULT WAS "A BLACK WINDOW POPS UP AND THEN NOTHING". That is
/// precisely what a correct, unconfigured node looks like when it is launched
/// from Explorer: Windows creates a console for it, the node prints the list of
/// settings it was never given, returns 2 — and Windows destroys the console
/// along with the process, typically inside a tenth of a second. Everything the
/// node had to say was said, to a window that no longer existed.
/// </para>
/// <para>
/// THE TEST IS OWNERSHIP, NOT INTERACTIVITY. <c>Environment.UserInteractive</c>
/// is true for a node run from a developer's shell as well, and pausing there
/// would hang every script that invokes the node. The question that actually
/// distinguishes the two is how many processes are attached to this console:
/// one means this process created it and will take it away again, so the
/// person has no way to read what is in it. Two or more means a shell is
/// attached and the text survives this process exiting.
/// </para>
/// <para>
/// WINDOWS ONLY, AND SILENT EVERYWHERE ELSE. A macOS or Linux node is started
/// from a terminal, by launchd or by systemd, and in none of those three does
/// the output disappear when the process does.
/// </para>
/// </remarks>
internal static class ConsoleWindow
{
    /// <summary>
    /// Does this process have its console to itself — i.e. was it double-clicked?
    /// </summary>
    /// <remarks>
    /// Evaluated once. The answer cannot change during a run, and
    /// <c>GetConsoleProcessList</c> on a process with no console sets an error
    /// rather than returning cleanly, which is noise in a debugger if it is
    /// asked repeatedly.
    /// </remarks>
    public static bool OwnedByThisProcessAlone { get; } = Detect();

    /// <summary>
    /// Keep a double-clicked window open long enough to be read.
    /// </summary>
    /// <remarks>
    /// <para>
    /// DOES NOTHING unless this process owns its console, and nothing when the
    /// input has been redirected — a redirected stdin means something is
    /// driving this node, and <see cref="Console.ReadKey()"/> would either throw
    /// or wait for a key that is never coming.
    /// </para>
    /// <para>
    /// AND NOTHING WHEN THERE WERE ARGUMENTS, WHICH IS THE LOAD-BEARING GUARD.
    /// The MSI runs this executable four times as a deferred custom action —
    /// <c>install</c>, <c>start</c>, <c>stop</c>, <c>uninstall</c> — from a
    /// service that has no console of its own, so Windows allocates each one a
    /// fresh console that it alone is attached to. Ownership therefore does NOT
    /// distinguish those from a double-click, and a wait for a keypress inside a
    /// deferred action with <c>Return="check"</c> and no timeout is an installer
    /// that hangs for ever: strictly worse than the vanishing window this was
    /// written to fix. Every one of those four passes a verb, and a double-click
    /// passes nothing, so the argument count is what separates them.
    /// </para>
    /// </remarks>
    /// <param name="arguments">The process arguments, as given to the program.</param>
    public static void HoldOpen(string[] arguments)
    {
        if (arguments.Length > 0 || !OwnedByThisProcessAlone || Console.IsInputRedirected)
        {
            return;
        }

        try
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine("Press any key to close this window.");
            Console.ReadKey(intercept: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException)
        {
            // A console that cannot be read from is a console nobody is
            // watching. Closing is then the right thing, and it is certainly
            // not worth turning a clean exit into a crash.
        }
    }

    private static bool Detect()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            // The count is what is wanted, not the identities: a buffer of two
            // is enough to learn "more than one" for any number of attached
            // processes, because the function returns the TOTAL and not how
            // many it managed to write.
            var processes = new uint[2];

            return GetConsoleProcessList(processes, (uint)processes.Length) == 1;
        }
        catch (Exception exception) when (exception is EntryPointNotFoundException or DllNotFoundException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "GetConsoleProcessList", SetLastError = true, ExactSpelling = true)]
    private static extern uint GetConsoleProcessList(uint[] processList, uint count);
}
