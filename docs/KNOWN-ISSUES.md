# myDitto – Known issues

## KI-1: Pasting loses rich formatting (CAP-3)

- **Reported:** 2026-12-10, during the first manual test.
- **Symptom:** text copied with formatting (for example from Word or a web page) pastes as plain text.
- **Expected:** a normal paste keeps the formatting; only Shift+Enter ("paste as plain text") drops it.
- **Likely cause (not yet confirmed):** capture stores `HTML Format` and `Rich Text Format` next to
  `CF_UNICODETEXT`, but `PasteService.BuildClipboardData` puts `CF_UNICODETEXT` on the clipboard
  first. Apps that take the first format they understand then paste plain text. Source apps list
  the richer formats first.
- **Fix idea:** on paste, place RTF and HTML before `CF_UNICODETEXT`, or better, keep the format
  order the source app used (store an order column in `ClipFormat`).
- **To confirm:** copy from Word or a browser, paste into Word, and check that both rich formats
  were captured.
- **Status:** open, deferred.
