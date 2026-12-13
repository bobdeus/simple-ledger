using System.IO;
using System.Runtime.InteropServices;
using Portage.Core;

namespace Portage.App;

/// <summary>A connection failure in plain English, plus the technical detail for whoever helps over the phone.</summary>
public sealed record ConnectionProblem(string Message, string Detail)
{
    private const string IfItKeepsHappening = " If it keeps happening, click \"Email this report\".";

    public const string LostDuringExport =
        "QuickBooks closed or stopped answering while the export was running. Open QuickBooks and your company file again, "
        + "then click Try again and export again.";

    private const string NotRunning =
        "QuickBooks isn't running, or no company file is open. Open QuickBooks, open your company file, then click Try again.";
    private const string Permission =
        "QuickBooks did not give permission. Click Try again, switch to QuickBooks, and in the box that appears choose "
        + "\"Yes, always\" (or \"Yes, whenever this QuickBooks company file is open\"), then Continue.";
    private const string SingleUser =
        "QuickBooks needs to be in single-user mode. In QuickBooks open the File menu, choose \"Switch to Single-user Mode\", "
        + "then click Try again.";
    private const string ModalBox =
        "QuickBooks has one of its own boxes open and won't talk to other programs until it is closed. "
        + "Switch to QuickBooks and close any open box. It may be hiding behind the main window: hold Alt and press Tab to look for it. "
        + "If you can't find one, close QuickBooks completely, open it again, wait for the company's home screen, then click Try again.";
    private const string DifferentCompany =
        "QuickBooks has a different company open, and it only lets other programs work with the company that is open. "
        + "In QuickBooks, open the company you want (File, then Open Previous Company) and wait for its home screen. "
        + "Then empty the box under \"Use a different company file\" and click Try again.";

    // QBXMLRP2's documented connection errors. Matching the message text below catches the same situations when a
    // QuickBooks version reports a different code.
    private static readonly Dictionary<uint, string> ByCode = new()
    {
        [0x80040401] = NotRunning,
        [0x80040403] = "QuickBooks couldn't open the company file you chose. Check the file under \"Use a different company file\", "
            + "or leave that box empty to use the company that is open in QuickBooks, then click Try again.",
        [0x80040408] = NotRunning,
        [0x8004040A] = DifferentCompany,
        [0x80040414] = ModalBox,
        [0x80040416] = NotRunning,
        [0x80040417] = NotRunning,
        [0x80040418] = "The first time, QuickBooks must be opened as the Admin user to allow this program. Open your company file "
            + "in QuickBooks as Admin, click Try again, and answer the box that appears with \"Yes, always\".",
        [0x8004041A] = Permission,
        [0x8004041D] = Permission,
        [0x80040420] = Permission,
        [0x80040422] = SingleUser,
        [0x80040424] = "QuickBooks is still starting up. Wait a minute, then click Try again.",
    };

    /// <summary>Failures this screen knows how to explain; anything else is a bug and also goes to the error dialog.</summary>
    public static bool IsExpected(Exception ex) => ex is ConnectorNotInstalledException or SessionCallException or RequestStatusException
        or BadResponseException or SessionLostException or OperationCanceledException or COMException or IOException;

    public static ConnectionProblem From(Exception ex)
    {
        var detail = $"{ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}";
        var text = ex.Message;

        string message = ex switch
        {
            ConnectorNotInstalledException { Only32Bit: true } =>
                "QuickBooks is installed, but its connection component only works with 32-bit programs, and this program is 64-bit. "
                + "Please click \"Email this report\" so the person who looks after this program can send you a version that works.",
            ConnectorNotInstalledException =>
                "QuickBooks is not installed on this computer, or its connection component is missing. "
                + "This program has to run on the computer where QuickBooks Desktop is installed.",
            OperationCanceledException => "You stopped waiting for QuickBooks. When you're ready, click Try again.",
            SessionLostException =>
                "QuickBooks stopped answering. Close any windows that are open in QuickBooks (or restart QuickBooks), then click Try again.",
            RequestStatusException s =>
                $"QuickBooks answered, but wouldn't share the company information (error {s.StatusCode}: {s.StatusMessage}). "
                + "Make sure the company file is open, then click Try again." + IfItKeepsHappening,
            BadResponseException => "QuickBooks sent a reply this program couldn't read. Click Try again." + IfItKeepsHappening,
            _ when ByCode.TryGetValue(unchecked((uint)ex.HResult), out var known) => known,
            _ when Mentions(text, "timed out", "time out", "timeout") =>
                "QuickBooks' permission box wasn't answered in time. Click Try again, then switch to QuickBooks straight away and answer the box.",
            _ when Mentions(text, "denied", "permission", "not allowed", "access to the company") => Permission,
            _ when Mentions(text, "does not match", "doesn't match", "different company", "another company", "different from the one requested") =>
                DifferentCompany,
            _ when Mentions(text, "not running", "could not start", "is not open", "must include the name", "no company", "could not access") => NotRunning,
            _ when Mentions(text, "modal dialog", "dialog box is showing") => ModalBox,
            _ when Mentions(text, "single user", "single-user", "multi-user", "mode other than") => SingleUser,
            _ => $"Something went wrong while connecting to QuickBooks (error 0x{ex.HResult:X8}). Make sure QuickBooks is open with your "
                 + "company file, then click Try again." + IfItKeepsHappening,
        };
        return new ConnectionProblem(message, detail);
    }

    private static bool Mentions(string text, params string[] phrases) =>
        phrases.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));
}
