# myDitto – Requirements Overview

> Status: Draft v0.2 · Last updated: 2026-12-10

## 1. Purpose

myDitto is a lightweight, fast clipboard history manager for Windows, inspired by
[Ditto](https://github.com/sabrogden/Ditto). It runs in the system tray, records
everything copied or cut to the clipboard, and lets the user find and paste any of
the last 1000 entries from a searchable popup. Unlike Ditto, images in the history
are shown as real thumbnails and can be filtered by type and metadata, instead of
showing up as an opaque `CF_DIB` entry.

## 2. Goals and non-goals

### Goals
- Capture every clipboard change (copy and cut) from any application, without changing
  how Ctrl+C / Ctrl+X / Ctrl+V behave.
- Keep a persistent history of up to **1000** items.
- Open a searchable popup with **Ctrl+`** (the `~` key), filter as you type, and paste
  the selected item into the app you were using.
- Make images easy to find: thumbnails, an "images only" filter and metadata filters.
- Be fast: the popup appears immediately and search keeps up with typing.
- Live in the system tray with a small memory and CPU footprint.

### Non-goals (v1)
- Intercepting or replacing the system Ctrl+C / Ctrl+X / Ctrl+V keystrokes.
- Network sync between machines (Ditto has this; it's out of scope for v1).
- OCR or AI-based image content search. These are possible later (see §10).
- Platforms other than Windows 10/11.

## 3. Technology

| Area            | Choice                                                                 |
|-----------------|------------------------------------------------------------------------|
| Language        | C# 12                                                                  |
| Runtime         | .NET 8 (LTS), `net8.0-windows`                                         |
| UI              | WPF (virtualized lists for thumbnails and large histories)            |
| Tray icon       | `H.NotifyIcon.Wpf` (or WinForms `NotifyIcon` interop)                  |
| Win32 interop   | P/Invoke (`AddClipboardFormatListener`, `RegisterHotKey`, `SendInput`) |
| Storage         | Hybrid: SQLite (`Microsoft.Data.Sqlite`) for the index and small payloads, plus content-addressed blob files for large payloads |
| Distribution    | Self-contained single-file `win-x64` publish with ReadyToRun          |

## 4. Functional requirements

Priority: **M** = must have (MVP), **S** = should have, **C** = could have.

### 4.1 Clipboard capture

| ID    | Requirement | Pri |
|-------|-------------|-----|
| CAP-1 | Listen for clipboard changes with `AddClipboardFormatListener` on a hidden message-only window (`WM_CLIPBOARDUPDATE`). Copy, cut and programmatic clipboard writes are all captured. Normal Ctrl+C / Ctrl+X / Ctrl+V behavior is unchanged. | M |
| CAP-2 | Capture these formats: Unicode text (`CF_UNICODETEXT`), images (`PNG`, `CF_DIBV5`, `CF_DIB`, `CF_BITMAP`) and file lists (`CF_HDROP`). | M |
| CAP-3 | Also store rich formats when present (`HTML Format`, `Rich Text Format`) so a later paste keeps formatting. | S |
| CAP-4 | Record metadata for each item: timestamp, source process name and window title (from `GetClipboardOwner`, falling back to the foreground window), content type, and size in bytes. Images also record width, height and source format. | M |
| CAP-5 | De-duplicate: if the new content matches an existing item (by content hash), move that item to the top and update its timestamp instead of adding a copy. | M |
| CAP-6 | Respect privacy markers. Skip content that carries `ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory = 0` or `Clipboard Viewer Ignore` (these are used by password managers). | M |
| CAP-7 | Ignore clipboard changes that myDitto makes itself while pasting. | M |
| CAP-8 | Tray menu option to pause and resume monitoring. | S |
| CAP-9 | Configurable list of excluded applications (by process name). | S |
| CAP-10 | Configurable size limits per item (default: 10 MB of text, 50 MB per image). Larger items are skipped. | S |
| CAP-11 | Retry when the clipboard is locked by another process (`OpenClipboard` fails) with a short backoff, and never block the UI thread. | M |

### 4.2 History storage

| ID    | Requirement | Pri |
|-------|-------------|-----|
| STO-1 | Persist history with a **hybrid store** so it survives restarts: a SQLite database (`%LOCALAPPDATA%\myDitto\history.db`) for the index, metadata and small payloads, plus a folder of blob files (`%LOCALAPPDATA%\myDitto\blobs\`) for large payloads. See §6.1. | M |
| STO-2 | Keep at most **N = 1000** items (configurable). When the limit is exceeded, delete the oldest unpinned items, including their blob files. | M |
| STO-3 | Store images losslessly as PNG. Also store a pre-generated thumbnail (max 256 px on the long side), always inline in SQLite. | M |
| STO-4 | Users can pin items. Pinned items are never evicted automatically and appear first or in their own section. | S |
| STO-5 | Users can delete one item, or clear all unpinned items from the popup or tray menu. | M |
| STO-6 | Write to the database and blob files on a background thread. SQLite runs in WAL mode. | M |
| STO-7 | Import history from an existing Ditto database (`Ditto.db`). | C |
| STO-8 | Save any payload larger than **64 KB** (adjustable constant) as a blob file instead of inline in the database. Name the file after the SHA-256 hash of its content, so identical content is stored only once. | M |
| STO-9 | Write in a crash-safe order. Write the blob to a temp file, flush it, and rename it into place, and only then commit the database row. On delete, commit the row removal first, then delete files that are no longer referenced. | M |
| STO-10 | At startup, clean up in the background when idle. Delete blob files that no database row references, and remove rows whose blob file is missing (logging each one). | M |
| STO-11 | At startup, load only metadata, text previews and thumbnails into memory. Read full payloads (large text, full images, rich formats) from disk only when an item is pasted or previewed. | M |

### 4.3 Popup and hotkey

| ID    | Requirement | Pri |
|-------|-------------|-----|
| UI-1  | A global hotkey, **Ctrl+`** by default (`RegisterHotKey`, `MOD_CONTROL \| MOD_NOREPEAT`, `VK_OEM_3`), opens the popup. The hotkey can be changed. If registration fails, the app shows a tray notification. | M |
| UI-2  | The popup appears near the mouse cursor or caret (configurable), stays on top, takes keyboard focus, and puts focus in the search box. | M |
| UI-3  | The list shows the newest items first. Each row shows a one-line text preview (or a thumbnail for images), a type icon, the source app and a relative time. | M |
| UI-4  | The list is virtualized, so 1000 rows with thumbnails scroll smoothly. | M |
| UI-5  | Keyboard: Up/Down to move · Enter to paste · Shift+Enter to paste as plain text · Ctrl+1…9 to quick-paste items 1 to 9 · Delete to remove an item · Ctrl+P to pin or unpin · Esc to close. | M |
| UI-6  | Mouse: double-click pastes; right-click opens a context menu (Paste, Paste as plain text, Copy only, Pin, Delete, Save image as…). | S |
| UI-7  | Hovering over or pressing Space on an item opens a preview panel: full text, or the image at a larger size with its dimensions. | S |
| UI-8  | The popup closes on Esc, when it loses focus, and after a paste. It is hidden rather than destroyed, so it reopens instantly. | M |
| UI-9  | Light and dark themes that follow the Windows app theme. | C |

### 4.4 Paste

| ID    | Requirement | Pri |
|-------|-------------|-----|
| PST-1 | Before the popup opens, remember the foreground window. When the user selects an item: put it on the clipboard (with all stored formats), hide the popup, bring the previous window back to the foreground, and send Ctrl+V with `SendInput`. | M |
| PST-2 | "Paste as plain text" places only `CF_UNICODETEXT`. | M |
| PST-3 | "Copy only" mode puts the item on the clipboard without sending Ctrl+V. | S |
| PST-4 | The pasted item moves to the top of the history. | S |
| PST-5 | Known limitation: a non-elevated myDitto cannot send keystrokes to elevated (admin) windows because of UIPI. In that case the item is still placed on the clipboard, and the user sees a hint. | M |

### 4.5 Search and filtering

| ID    | Requirement | Pri |
|-------|-------------|-----|
| SRC-1 | Instant search as you type, across text content, file names, source app and window title. | M |
| SRC-2 | Search is case-insensitive and diacritics-insensitive (for example, `zolw` matches `żółw`). | M |
| SRC-3 | Multiple words are combined with AND, in any order. Text in quotes matches an exact phrase. | M |
| SRC-4 | Matching text is highlighted in the preview. | S |
| SRC-5 | Type filter chips (toggle by mouse or with Alt+1…4): **All · Text · Images · Files**. | M |
| SRC-6 | Query prefixes that can be combined with free text: `type:image\|text\|file`, `app:<name>`, `pinned`. For images: `w>800`, `h<600`, `size>1mb`, `fmt:png\|dib`. | S |
| SRC-7 | Date filters: `today`, `yesterday`, `after:2026-12-01`, `before:...`. | C |
| SRC-8 | Searching all 1000 items finishes in under 16 ms, so results update every frame while typing. Text is searched in memory; the full text index (SQLite FTS5) is used only if the history limit is raised a lot. | M |

### 4.6 Images

| ID    | Requirement | Pri |
|-------|-------------|-----|
| IMG-1 | Images appear as thumbnails, not as `CF_DIB`. The row also shows the dimensions, size and source app. | M |
| IMG-2 | Image items are recognized whatever the source format (DIB, DIBV5, PNG, BITMAP) and normalized to a single "Image" type, while the original format is kept in metadata. | M |
| IMG-3 | When pasted, an image is placed on the clipboard as both `PNG` and `CF_DIB` (plus `CF_DIBV5` with alpha), so it works in both old and new apps. | M |
| IMG-4 | Thumbnails are decoded lazily and cached in memory (LRU) to keep memory use bounded. | M |
| IMG-5 | Option to save an image to a file. | S |

### 4.7 Tray and application lifecycle

| ID    | Requirement | Pri |
|-------|-------------|-----|
| APP-1 | Runs as a tray app with no taskbar button. Tray menu: Show history · Pause/Resume · Settings · Clear history · About · Exit. | M |
| APP-2 | Only one instance can run (named mutex). Starting a second instance tells the running one to show the popup. | M |
| APP-3 | Start-with-Windows option (registry key `HKCU\…\Run`). | S |
| APP-4 | Settings are stored in `%LOCALAPPDATA%\myDitto\settings.json`. They include: hotkey, max items, popup position, paste mode, excluded apps, size limits and autostart. | S |
| APP-5 | A settings window to edit the options listed in APP-4. | S |
| APP-6 | Rolling log file in `%LOCALAPPDATA%\myDitto\logs` for diagnostics. | S |

## 5. Non-functional requirements

| ID     | Requirement | Target |
|--------|-------------|--------|
| PERF-1 | Time from hotkey to a visible, focused popup | < 100 ms (window is pre-created) |
| PERF-2 | Search latency over 1000 items | < 16 ms |
| PERF-3 | Time from clipboard change to stored item, off the UI thread | < 50 ms for text |
| PERF-4 | Cold start to tray icon | < 1 s |
| PERF-5 | Idle memory (working set) | < 80 MB |
| PERF-6 | Idle CPU | ~0 % (event-driven only, no polling) |
| REL-1  | A failure while handling one clipboard item never crashes the app; the error is logged and the item is skipped. | — |
| REL-2  | Database corruption is detected at startup. The corrupted file is backed up and a fresh database is created. Blob files that are still valid are kept, and the cleanup in STO-10 removes the ones no longer referenced. | — |
| SEC-1  | Data stays local. No network access. | — |
| SEC-2  | Privacy markers are honored (CAP-6). | — |
| COMP-1 | Windows 10 (version 1809 or later) and Windows 11, x64. Per-monitor DPI aware (v2). | — |

## 6. Architecture overview

```
┌─────────────────────────── myDitto.exe (WPF, single process) ───────────────────────────┐
│                                                                                          │
│  ClipboardMonitor ──(item)──► CaptureService ──► HistoryRepository ─┬► SQLite (index)    │
│  (msg-only HWND,               normalize, hash,        ▲            └► BlobStore (files) │
│   WM_CLIPBOARDUPDATE)          dedupe, thumbnail       │ load / evict / pin              │
│                                       │                │                                 │
│                                       ▼                │                                 │
│                              HistoryStore (in-memory list, 1000 items, search index)    │
│                                       ▲                                                  │
│  HotkeyService ──(Ctrl+`)──► PopupWindow (search box, filter chips, virtualized list)    │
│  (RegisterHotKey)                     │                                                  │
│                                       ▼                                                  │
│                               PasteService (set clipboard, restore focus, SendInput)     │
│                                                                                          │
│  TrayIcon · SettingsService · SingleInstance · Logging                                   │
└──────────────────────────────────────────────────────────────────────────────────────────┘
```

### 6.1 Storage design (hybrid)

| Data | Where | Why |
|------|-------|-----|
| Item metadata, plain text for search, small payloads (≤ 64 KB) | SQLite `history.db` | A single query loads the whole history at startup. Small blobs read faster from SQLite than from separate files, and writes are atomic. |
| Thumbnails (≤ 256 px PNG) | SQLite | Needed as soon as the popup opens. Small enough to keep inline. |
| Large payloads (> 64 KB): full images, long text, large HTML/RTF | `blobs\<aa>\<sha256>.bin` | Large blobs are faster as files and keep the database small. Naming by content hash removes duplicates. |

Rules:
- **Folder layout**: blob files are grouped into subfolders named after the first two hex
  characters of their hash (`blobs\3f\3f9a…c1.bin`). This keeps any one folder from growing too large.
- **Shared files**: several rows can point to the same blob. Delete a blob file only when no
  row references it anymore.
- **Writes**: write to a temp file, flush, rename, then commit the database transaction
  (see STO-9). A crash can leave an unreferenced file behind but never a row pointing to a
  missing file. The startup cleanup (STO-10) removes leftover files.
- **Reads**: thumbnails and previews come from memory. Blob files are opened only when an
  item is pasted or shown at full size.
- **Clear history**: delete the rows in one transaction, then delete the unreferenced blob files.

### 6.2 Data model (initial)

```
ClipItem
  Id            INTEGER PK
  CreatedUtc    DATETIME
  LastUsedUtc   DATETIME
  Kind          TEXT  (Text | Image | Files)
  Hash          BLOB  (SHA-256 of normalized primary content, unique)
  PlainText     TEXT  NULL   -- text or joined file paths, used for search
  SourceApp     TEXT  NULL
  SourceTitle   TEXT  NULL
  SizeBytes     INTEGER
  Pinned        INTEGER (0/1)
  ImgWidth      INTEGER NULL
  ImgHeight     INTEGER NULL
  ImgFormat     TEXT  NULL   -- original: PNG | DIBV5 | DIB | BITMAP
  Thumbnail     BLOB  NULL   -- PNG, ≤256 px

ClipFormat                    -- every stored clipboard format of an item
  ItemId        INTEGER FK
  Format        TEXT          -- e.g. "CF_UNICODETEXT", "HTML Format", "PNG"
  SizeBytes     INTEGER
  Data          BLOB  NULL    -- inline payload (≤ 64 KB)
  BlobHash      TEXT  NULL    -- SHA-256 hex of the blob file (> 64 KB)
  CHECK ((Data IS NULL) <> (BlobHash IS NULL))  -- exactly one is set
```

### Proposed solution layout

```
myDitto.sln
src/
  MyDitto.App/          WPF app: tray, popup, settings windows, view models
  MyDitto.Core/         domain: ClipItem, search/filter parser, history store
  MyDitto.Native/       P/Invoke: clipboard, hotkey, SendInput, focus helpers
  MyDitto.Storage/      SQLite repository, migrations, BlobStore (content-addressed files)
tests/
  MyDitto.Core.Tests/   search, filter parser, dedupe, eviction
  MyDitto.Storage.Tests/ hybrid store: threshold routing, crash recovery, orphan cleanup
docs/
  REQUIREMENTS.md
```

## 7. Milestones

| #  | Milestone | Contents |
|----|-----------|----------|
| M0 | Skeleton | Repo, solution, tray icon, single instance, logging |
| M1 | Capture & store | Clipboard listener, text, image and file capture, dedupe, hybrid store (SQLite + blob files), 1000-item limit |
| M2 | Popup & paste | Hotkey, popup, virtualized list, keyboard navigation, paste into the previous window |
| M3 | Search | Instant text search, diacritics folding, highlighting, type chips |
| M4 | Images | Thumbnails, image metadata filters, multi-format paste, preview panel |
| M5 | Polish | Settings window, autostart, pinning, excluded apps, themes, publish pipeline |
| M6 | Extras | Ditto import, date filters, optional OCR |

## 8. Risks and notes

- **Ctrl+` conflicts**: VS Code, Windows Terminal and some games use Ctrl+`. A global
  `RegisterHotKey` takes priority over them, which is why the hotkey must be configurable.
- **Keyboard layouts**: `VK_OEM_3` is the `` ` ``/`~` key on US and Polish layouts, but
  this key varies on other layouts (for example, German). The settings should capture the
  hotkey by actually pressing it.
- **Elevated windows**: see PST-5. One option is to run myDitto elevated through a
  scheduled task.
- **Locked clipboard / delayed rendering**: some apps hold the clipboard open or render
  data lazily. Capture must use retries and time limits (CAP-11).
- **Large images**: decoding a 4K screenshot on the UI thread causes stutter. Decode and
  generate thumbnails in the background.
- **WPF and Native AOT**: WPF does not support Native AOT, so startup performance comes
  from ReadyToRun and a small startup path instead.

## 9. Open questions

1. Should pinned items count toward the 1000 limit?
2. Popup position: at the mouse cursor, at the text caret, or a fixed location on screen?
3. Should items expire after some time (for example, 30 days), in addition to the count limit?
4. Is importing existing Ditto history needed for v1?

## 10. Future ideas

- OCR text search inside images with `Windows.Media.Ocr` (offline, built into Windows).
- Groups and folders, and saved snippets.
- Paste transformations: trim, change case, strip formatting.
- Encrypted history database.
