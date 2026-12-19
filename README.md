# Simple Ledger

Simple bookkeeping for a small business, built for people who are not comfortable with computers.

Two standalone Windows programs:

| Program | What it does |
|---|---|
| **Simple Ledger** (`SimpleLedger.exe`) | The bookkeeping program. Write checks, record deposits, enter card charges and refunds, keep lists of names, accounts and classes, see where the money went, and save a Profit and Loss statement as a PDF. One company is open at a time and you can switch between companies. |
| **Portage** (`Portage.exe`) | Carries a company's existing books into Simple Ledger. It connects to QuickBooks® Desktop, reads the lists and transactions you choose, and writes them out as CSV files. It is read-only: it never changes anything in the company file. |

Nothing has to be installed. Each program is a single file that runs on its own.

## Download

Get both programs from the [latest release](../../releases/latest).

Requirements: 64-bit Windows 10 (version 2004 or later) or Windows 11. Portage also needs QuickBooks Desktop installed on the same computer.

The programs are not code-signed, so the first time a downloaded copy is started Windows may show "Windows protected your PC". To run it:

1. Click **More info**.
2. Click **Run anyway**.

Or, before starting it, right-click the file, choose **Properties**, tick **Unblock** and click **OK**.

## Updates

Each program looks for a new version when it starts. When there is one, a banner says so: click **Update now** and the program downloads it, closes, and opens again as the new version. In Portage, **Not now** hides the banner until the next start. Simple Ledger has no **Not now**: its banner stays until the update is installed, and a flashing **Update to version … now** button also stays in the bottom right corner. Simple Ledger checks again every 30 minutes while it is open, and always shows its version number in the bottom right corner. Simple Ledger also has **Check for updates** under **Settings**, and Portage has it at the bottom of its window.

Updating only replaces the program file. Companies, settings, backups and exports are never touched.

## Getting started

To start from scratch, run `SimpleLedger.exe` and choose **Start a new, empty company**.

To bring over existing books:

1. On the computer that has QuickBooks Desktop, open the company file as the Admin user in single-user mode.
2. Run `Portage.exe`, click **Connect to QuickBooks**, and answer the permission prompt that QuickBooks shows.
3. Choose what to export, or leave everything selected, and click **Export**. Portage writes a `Books-Export-<date>` folder on the Desktop.
4. Run `SimpleLedger.exe`, choose **Bring in data from QuickBooks**, and point it at that folder. Simple Ledger checks every account balance against the exported balances and tells you whether they all match.

Repeat for each company. In Portage, **Switch company** lets go of the company it is connected to, so you can open the next one in QuickBooks and export it to its own folder. In Simple Ledger, **Switch company** moves between them.

## What Simple Ledger does

- **Entry screens** for checks, deposits, credit card charges and credit card refunds, with split lines, classes and notes. Choosing a name fills in what was entered for it last time.
- **Transactions list** with search, filters by type, date, account, name and class, and sorting.
- **Lists** of names (customers, vendors and others), accounts with sub-accounts, classes and payment methods. Anything already used in a transaction is made inactive rather than deleted.
- **Reports**: income and expenses by month, expenses by account, and a Profit and Loss statement for any period, optionally for one class, saved as a PDF.
- **Backups**: a copy of each company is made the first time it is opened each day and before anything replaces it.
- **Cloud backup and sync** to an Amazon S3 bucket, described below.

## Where the data lives

- Each company is one SQLite file under `%LOCALAPPDATA%\SimpleLedger\Companies`.
- `%LOCALAPPDATA%\SimpleLedger\Backups` holds the backups. The 20 most recent per company are kept.
- `%LOCALAPPDATA%\SimpleLedger\Logs` holds error logs and saved error reports.
- `SimpleLedger.exe --data "<folder>"`, or the `SIMPLE_LEDGER_HOME` environment variable, uses a different data folder.

Keep the data folder out of folders that a file-sync program watches. Sync programs can damage a database file that is in use. Use the built-in cloud sync instead.

## Cloud backup and sync

Sync uploads a snapshot of the whole company file to an S3 bucket you own and downloads it on another computer. Set it up under **Settings → Cloud backup and sync** with a bucket name, a region, and either an access key and secret (stored encrypted on that computer with Windows DPAPI) or the name of an AWS profile.

If the same company is changed on two computers before either syncs, Simple Ledger asks which copy to keep. A backup of the other copy is kept either way.

Objects are stored as `<folder>/companies/<company id>/manifest.json` and `ledger-<snapshot id>.db`.

## When something goes wrong

Both programs explain failures in plain language and say what to do next. Where the cause is something the user cannot fix, an **Email this report** button opens a draft email containing the essentials and copies a full report to the clipboard to paste in. The same report is saved to a file. **Report a problem** builds one at any time.

A report describes the program, the computer, the steps that led up to the problem and the error itself. It does not contain access keys, anything that was typed, or any names, amounts or other bookkeeping records.

The address that reports are sent to is set when the programs are built (see below). The published releases are built without one, so the draft opens with no recipient. A copy built with an address writes it to `support-contact.txt` in the data folder, so after it updates itself to a published release its reports still go to the same address.

## Building from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows.

```powershell
.\publish.ps1        # writes dist\SimpleLedger.exe and dist\Portage.exe
```

Build output goes to `%LOCALAPPDATA%\SimpleLedgerBuild\artifacts` rather than into the source tree (see `Directory.Build.props`).

To have **Email this report** address its drafts to you, create a `Local.props` file next to `Directory.Build.props` before building. The file is ignored by git.

```xml
<Project>
  <PropertyGroup>
    <SupportEmail>you@example.com</SupportEmail>
  </PropertyGroup>
</Project>
```

To have the programs update themselves, also set `UpdateRepository` to the GitHub repository whose releases they should install, in the form `owner/repository`. A build without it never checks for updates.

```xml
    <UpdateRepository>owner/repository</UpdateRepository>
```

`Portage.exe --replay "<an export folder>"` runs Portage without QuickBooks by replaying an earlier export, which is useful for development on a computer that does not have QuickBooks installed. `--out "<folder>"` sets where the export is written.

Portage always writes a debug log, line by line as it happens, to `%LOCALAPPDATA%\SimpleLedger\Portage\Logs\portage-debug-<date>-<process>.log` (under `SIMPLE_LEDGER_HOME` when that is set); logs older than two weeks are deleted. It records each call into QuickBooks and how long it took, what QuickBooks' windows and processes looked like while Portage waited, and new lines from QuickBooks' own SDK log. The **Debug log** link at the bottom of the window shows it live. `--debug` opens that window at startup, and `--debug-xml` also saves every raw request and reply beside the log (these contain company records).

For even more detail, QuickBooks' own SDK log can be made verbose by hand: in `qbsdk.ini` (beside `qbsdklog.txt`, usually in `C:\ProgramData\Intuit\QuickBooks`) set `Level=verbose` and `UnlimitedSize=Y` under `[Log]`, then restart QuickBooks. Set it back afterwards, because verbose logging slows QuickBooks down.

### Releasing a new version

1. Set `<Version>` in `Directory.Build.props`. Both programs take their version from there.
2. Commit and push to `main`. The body of the commit message becomes the release notes.

GitHub does the rest: the workflow in `.github/workflows/release.yml` runs on every push to `main`, and when `v<version>` has not been released yet it runs `release.ps1` on a Windows machine at GitHub. A push that leaves the version alone finds the release already there and stops. Progress is under the repository's **Actions** tab, where the workflow can also be started by hand.

`release.ps1` checks that everything is committed and pushed, builds both programs without a support address and with `UpdateRepository` set to this repository, and publishes them as release `v<version>` on GitHub. It can still be run from a developer's computer with `.\release.ps1`, where it uses `$env:GITHUB_TOKEN` when set, otherwise the GitHub sign-in that Git already has. `-DryRun` does everything except publishing.

The programs install the newest release that is newer than themselves, so a release is picked up the next time each program starts.

### Layout

| Project | Purpose |
|---|---|
| `src/Ledger.Core` | Company files (SQLite), the importer, lists, transactions, reports, the Profit and Loss PDF, and cloud sync. |
| `src/Ledger.App` | The Simple Ledger window (WPF). |
| `src/Portage.Core` | The connection to QuickBooks Desktop, the export catalogue, and the conversion of responses to CSV. |
| `src/Portage.App` | The Portage window (WPF). |
| `src/Updates.Core` | Checking for, downloading and installing a new version of either program, and the support address that survives an update. |

### Libraries

[CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet), [Microsoft.Data.Sqlite](https://learn.microsoft.com/dotnet/standard/data/sqlite/), [Dapper](https://github.com/DapperLib/Dapper), [LiveCharts2](https://github.com/beto-rodriguez/LiveCharts2), [PDFsharp and MigraDoc](https://github.com/empira/PDFsharp) and the [AWS SDK for .NET](https://github.com/aws/aws-sdk-net). Each is used under its own licence. PDFsharp-MigraDoc is pinned to 6.2.4, the last release under the MIT licence.

## Licence

Public domain, under [the Unlicense](LICENSE). Use it, copy it, change it or sell it, for any purpose, with no conditions.

## Trademarks

Intuit and QuickBooks are registered trademarks of Intuit Inc. Simple Ledger and Portage are independent programs. They are not affiliated with, endorsed by or approved by Intuit.
