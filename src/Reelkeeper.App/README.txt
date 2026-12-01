Reelkeeper.App - the desktop shell
================================

Avalonia 11 + CommunityToolkit.Mvvm. The App calls Core services only
(SDD 2); it never opens the catalog itself. Owners: Bobby (the shell, this
folder apart from Viewer/), John Redcorn (Viewer/: viewer, filmstrip,
metadata and keyword panels, timeline).

Start it
--------
  Reelkeeper.App.exe                   normal start (start screen, or the
                                     catalog you open)
  Reelkeeper.App.exe --open <folder>   open that catalog at start
Debug builds only (compiled out of Release):
  --fake                             run on 20,000 generated clips
                                     (Dev/FakeCatalog.cs), no files needed
  --dev-editor / --dev-shift /       open one dialog on its own, for
  --dev-merge / --dev-files          screenshots

Layout (SDD 4.9)
----------------
  top bar      catalog menu, Import, Grid | Viewer | Timeline, sort, size
  left panel   catalog, trips, dates, folders, collections
  centre       filter bar + grid  (or the viewer, or the timeline)
  filmstrip    under the centre, in viewer mode (John's)
  right panel  metadata and keywords (John's)
  status strip below the centre. Notices go here, never over the video
               (LibVLC draws in its own window: nothing may overlap it).

Folders
-------
  Services/   BrowseState (scope + filter + sort, shared), BrowseContext
              (selection and the active item; also Core's
              ISelectionService), ICenterModeService, IShellSlot,
              Messages.cs, ThumbnailCache, DialogService
  Shell/      ViewModels/ and Views/: one View per ViewModel, found by
              ViewLocator (Foo.ViewModels.XViewModel -> Foo.Views.XView)
  Controls/   ClipTile (one grid cell, drawn directly, with skimming) and
              TileRow (one row of tiles)
  Styles/     Theme.axaml: the dark "safelight" palette; every colour and
              control style lives there
  Startup/    Composition.cs: AddShell() registers the shell's services
  Viewer/     John's
  Dev/        debug-only fakes and dev windows

The contract with the Viewer (agreed with John)
-----------------------------------------------
  IBrowseContext    Items (the grid's current view), Active, Selection,
                    SetActive(item)
  ICenterModeService  OpenViewer(item, startAt), ShowGrid, ShowTimeline
  IShellSlot        John registers Viewer, Filmstrip, RightPanel and
                    Timeline view models with services.AddViewer()
  BrowseState       the timeline narrows the grid with SetDateRange
  Messages (WeakReferenceMessenger): SelectionChanged, ActiveItemChanged,
    OpenViewerRequested, ItemsChanged(ClipId), ShellNotice.
  Core's ICatalogEvents.Changed covers every committed write.

Rules the shell keeps
---------------------
  - Core calls that can touch many rows run off the UI thread; the UI
    refreshes when they return (trips, batch edits, remove, time shift).
  - The grid pages lazily (200 items a page) and scrolls by rows, so
    20,000 clips stay responsive (BRW-F-006).
  - Every interactive control has AutomationProperties.Name and is
    reachable by Tab (NF-N-005; checked by Reelkeeper.Static.Tests).
  - Single-key shortcuts are ignored while a text box has focus.
  - Operations on more than 100 items ask first (SDD 4.13).
  - A read-only catalog shows a banner; writes say why they are off.
  - No network calls, no updater (NF-N-001).

Keys
----
  Arrows, Home, End   move (Shift extends)      Ctrl+A   select all
  0-5                 rating                    P / X / U  pick, reject,
  6-9                 colour labels (red, yellow, green, blue;  unflag
                      purple and "none" from the right-click menu)
  G grid   E or Enter viewer   Esc back / clear selection   Tab  panel
  Ctrl+F search   Ctrl+I import   Ctrl+N / Ctrl+O catalog
  Ctrl+B add to collection   Ctrl+Delete remove from catalog
