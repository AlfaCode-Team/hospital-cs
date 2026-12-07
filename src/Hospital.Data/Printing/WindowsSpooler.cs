using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Hospital.Data.Printing;

/// <summary>
/// Writing bytes straight into a Windows print queue.
/// </summary>
/// <remarks>
/// <para>
/// THE SPOOLER, NOT A DRIVER, AND NOT A PRINT DIALOG. PRN-1 asks for a receipt
/// "without a print dialog if possible", and this is what makes it possible: the
/// job is handed to the queue the operator chose once, in settings, and nobody
/// at the till ever sees a window. A print dialog per receipt is not a cosmetic
/// problem — it is a keystroke per patient, forty times a morning, and the
/// reason branches end up keeping a paper book instead.
/// </para>
/// <para>
/// TWO DATATYPES, AND THE CHOICE IS THE WHOLE TRICK.
/// </para>
/// <para>
/// <c>RAW</c> sends the bytes through to the device untouched, which is what an
/// ESC/POS thermal printer needs: its control codes ARE its language, and a
/// driver that "helped" would render them as text.
/// </para>
/// <para>
/// <c>TEXT</c> is the one that solves big paper. The spooler's own print
/// processor renders plain ASCII through whatever driver the printer has, so an
/// A4 laser prints a lab sheet correctly without this node knowing anything
/// about PCL, PostScript or that printer's make. The alternative was generating
/// a page description per driver family, or taking a PDF-rendering dependency
/// and still having nothing that could spool it — neither is worth it for
/// documents that are lines of text with rules between them.
/// </para>
/// <para>
/// A PDF CANNOT GO THROUGH HERE, and the refusal is explicit rather than a
/// silent mess of binary on paper: <c>RAW</c> would hand PDF source to a
/// printer that does not read PDF, and <c>TEXT</c> would print its source code.
/// Big paper on Windows goes as <c>TEXT</c>; a PDF goes to a folder or a CUPS
/// queue, both of which render it.
/// </para>
/// </remarks>
internal static class WindowsSpooler
{
    /// <summary>Hand a job to a named queue. Returns null on success, else the problem.</summary>
    internal static string? Send(string queue, byte[] bytes, string title, string datatype)
    {
        if (!OperatingSystem.IsWindows())
        {
            return "This node is not running on Windows, so it has no Windows print queues.";
        }

        var printer = IntPtr.Zero;

        if (!OpenPrinter(queue, out printer, IntPtr.Zero) || printer == IntPtr.Zero)
        {
            return Problem(
                $"Windows would not open the print queue '{queue}'. Check the name in Printers "
                + "& scanners — it must match exactly, including spaces.");
        }

        try
        {
            var info = new DocInfo
            {
                DocName = title,
                OutputFile = null,
                Datatype = datatype,
            };

            if (StartDocPrinter(printer, 1, ref info) == 0)
            {
                return Problem($"Windows accepted the queue '{queue}' but would not start the job.");
            }

            try
            {
                if (!StartPagePrinter(printer))
                {
                    return Problem("Windows would not start the page.");
                }

                var buffer = Marshal.AllocHGlobal(bytes.Length);

                try
                {
                    Marshal.Copy(bytes, 0, buffer, bytes.Length);

                    if (!WritePrinter(printer, buffer, bytes.Length, out var written)
                        || written != bytes.Length)
                    {
                        // A SHORT WRITE IS A FAILURE, not a warning. Half a
                        // receipt is worse than none: it has a total on it.
                        return Problem(
                            $"Only {written} of {bytes.Length} bytes reached the queue '{queue}'.");
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }

                EndPagePrinter(printer);
            }
            finally
            {
                EndDocPrinter(printer);
            }

            return null;
        }
        finally
        {
            ClosePrinter(printer);
        }
    }

    /// <summary>Every queue this machine can see.</summary>
    /// <remarks>
    /// LEVEL 4, which returns names and nothing else. Level 2 carries the
    /// driver, the port and the status, and fetching it means the spooler
    /// contacts every queue — including the one on a switched-off machine
    /// across the network, which blocks for its timeout. The settings screen
    /// needs the names.
    /// </remarks>
    internal static IReadOnlyList<string> Queues()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        const int LocalAndConnections = 2 | 4;

        // Ask for the size first: the call is defined to fail with
        // ERROR_INSUFFICIENT_BUFFER and report what it needs.
        EnumPrinters(LocalAndConnections, null, 4, IntPtr.Zero, 0, out var needed, out _);

        if (needed == 0)
        {
            return [];
        }

        var buffer = Marshal.AllocHGlobal((int)needed);

        try
        {
            if (!EnumPrinters(LocalAndConnections, null, 4, buffer, needed, out _, out var count)
                || count == 0)
            {
                return [];
            }

            var names = new List<string>((int)count);
            var size = Marshal.SizeOf<PrinterInfo4>();

            for (var index = 0; index < count; index++)
            {
                var entry = Marshal.PtrToStructure<PrinterInfo4>(buffer + (index * size));

                if (!string.IsNullOrWhiteSpace(entry.PrinterName))
                {
                    names.Add(entry.PrinterName);
                }
            }

            return names;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string Problem(string sentence)
    {
        var code = Marshal.GetLastWin32Error();

        return code == 0 ? sentence : sentence + $" (Windows error {code}.)";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DocInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string DocName;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? OutputFile;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string Datatype;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PrinterInfo4
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string PrinterName;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string ServerName;

        public uint Attributes;
    }

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true,
        CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenPrinter(string name, out IntPtr printer, IntPtr defaults);

    [DllImport("winspool.drv", EntryPoint = "ClosePrinter", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClosePrinter(IntPtr printer);

    [DllImport("winspool.drv", EntryPoint = "StartDocPrinterW", SetLastError = true,
        CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StartDocPrinter(IntPtr printer, int level, ref DocInfo info);

    [DllImport("winspool.drv", EntryPoint = "EndDocPrinter", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndDocPrinter(IntPtr printer);

    [DllImport("winspool.drv", EntryPoint = "StartPagePrinter", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartPagePrinter(IntPtr printer);

    [DllImport("winspool.drv", EntryPoint = "EndPagePrinter", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndPagePrinter(IntPtr printer);

    [DllImport("winspool.drv", EntryPoint = "WritePrinter", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WritePrinter(IntPtr printer, IntPtr bytes, int count, out int written);

    [DllImport("winspool.drv", EntryPoint = "EnumPrintersW", SetLastError = true,
        CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumPrinters(
        int flags, string? name, int level, IntPtr buffer, uint size, out uint needed, out uint count);
}
