REELKEEPER TESTS: HOW TO TAG A TEST SO THE REQUIREMENT TABLE COUNTS IT
Owner: Boomhauer. Spec: docs/SRS.txt section 4, docs/TRACE.txt, SDD 9.
==============================================================================

THE RULE
A test counts toward a requirement only if it is tagged with the
requirement id AND the tool that runs it. tools/test-all reads the tags
from the xUnit results and prints, for every requirement, whether each tool
that docs/TRACE.txt lists for it has a passing check (<tool>:<ID>).
An untagged test still runs, but proves nothing in the table.

TAGGING (reference Reelkeeper.TestKit)
    using Reelkeeper.TestKit;

    [IntegFact("CAT-F-004")]                 // tool integ, one requirement
    public void ReimportAddsOnlyNewFiles() { ... }

    [CliFact("CAT-F-004,CAT-F-005")]         // several ids: no spaces
    public void ...

    [ReqFact("NF-N-002", Tool.Integ)]        // the general form
    [UnitTheory("ORG-F-001")]  + [InlineData(...)]   // theories work too

Shortcuts: UnitFact, IntegFact, CliFact, PerfFact, StaticFact, and the
theories UnitTheory, IntegTheory, CliTheory. Avalonia.Headless tests
(tool ui) use Reelkeeper.UiTestKit (added with the App's first UI test).
The test name shown in the results becomes "[integ:CAT-F-004] Reimport adds
only new files", made from the method name; do not set DisplayName yourself.

WHICH TOOL
    unit    Core/Catalog logic: temp SQLite catalog, Reelkeeper.Testing fakes.
    integ   the REAL FFmpeg on the READ-ONLY fixture copy; crash, process and
            lock tests.
    ui      Avalonia.Headless flows on Reelkeeper.App.
    cli     end-to-end runs of Reelkeeper.Cli (exit codes, --json).
    perf    measurements; the thresholds are in the SRS.
    static  scans of source and assemblies.
Two more checks are not tests: receipt (test-all's byte-for-byte check of
the fixtures over the whole run, CAT-F-003) and manual (a dated entry in
tools/records/manual-evidence.txt, format below).

THE TEST PROJECTS (tests/)
    Reelkeeper.Core/Catalog/Media/Cli/App.Tests   unit tests of each project
                       (App.Tests also holds the ui flows: Avalonia.Headless)
    Reelkeeper.E2e.Tests      black-box reelkeeper.exe on the real FFmpeg: cli and
                       integ tests, crash tests (kill the process; a hooks
                       build in a temp folder for deterministic kills)
    Reelkeeper.Perf.Tests     perf: a synthetic 20,000-clip catalog
    Reelkeeper.Static.Tests   static: scans of the source and built assemblies
    Reelkeeper.Playback.Tests integ: real playback under the network watcher
    Reelkeeper.Harness.Tests  the harness itself (not evidence for the SRS)
    Reelkeeper.TestKit        tags, TestEnv, the Cli runner, NetWatcher
    Reelkeeper.TestKit.Core   SyntheticCatalog (N clips, no video files)
ui tests tag themselves with the attribute's DisplayName (the Avalonia
attribute cannot be subclassed):
    [AvaloniaFact(DisplayName = "[ui:BRW-F-001] Grid shows tiles ...")]
They run on the real services over a synthetic catalog (UiWorld) and must
dispose the previous test's service provider first: the headless harness
builds a fresh Application, and so a fresh provider, per test.

THE FIXTURES (integ, cli, ui, perf tests that need video)
Generate them once: powershell -File tools\fixtures\make-fixtures.ps1.
test-all copies tools\fixtures\out to tools\out\fixtures-ro, makes the copy
read-only (file attribute plus a deny-write ACL for your account) and sets
REELKEEPER_FIXTURES to it. Read the path with TestEnv.FixturesDir. A test that
needs a writable video folder (XMP, locate, rename) copies files into a
TestEnv.TempDir first. Never write into FixturesDir: the write fails and the
receipt would catch it. A missing fixture is a test FAILURE (Assert), never
a skip.

OTHER RULES
- A skipped test is not a pass: [Fact(Skip=...)] on a tagged test makes its
  requirement FAIL until it is un-skipped.
- A test tagged with an id that is not in the SRS fails the whole run
  (typos). So does an SRS id missing from docs/TRACE.txt.
- Tests must not touch the network or a real user folder; use
  TestEnv.TempDir. They must be order-independent and leave no process
  behind.
- Run one project while developing:  dotnet test tests\X.Tests
  Run everything with the table:      tools\test-all.cmd
  Only some projects:                 tools\test-all.cmd --only Catalog
  The run of record (clean checkout of a commit):  tools\run-of-record.cmd

MANUAL EVIDENCE: tools/records/manual-evidence.txt
One entry per line, '#' for comments:
    ID | YYYY-MM-DD | commit | by | PASS or FAIL | note
Example:
    BRW-F-003 | 2026-12-02 | 1a2b3c4 | John | PASS | played HEVC, stepped
The latest entry for an id decides. It counts only if its commit is an
ancestor of the commit under test (a clean-checkout run therefore ignores
evidence recorded on a later commit). A FAIL entry fails the requirement.

CHECK LINES (what test-all prints)
    CHECK integ:CAT-F-004 PASS 3 tests
    CHECK receipt:CAT-F-003 PASS 29 entries identical before and after ...
    CHECKS-DONE 87
A project that does not finish cleanly (build error, crashed host, timeout)
voids everything it produced.
