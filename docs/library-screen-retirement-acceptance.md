# R04.1 — permanent library screen retirement

Permanent retirement uses the existing PlayerPanelActivation commit/rollback contract, not MAUI Unloaded. A covered parent, a provisional transition rollback, and a temporary catalog/folder switch must retain their data. Library Cancel now independently attempts each cleanup even if a cancellation callback or visual cleanup throws. It clears the folder tree, listings, search forest and index, selection, saved folder state, catalog, scan rows and callbacks. Search bars distinguish temporary Unloaded (cancel work, retain data) from final Retire (cancel, clear source/index, detach results and reject further input). Catalog retirement no longer starts a new query. Size measurement ignores stale generations and handles provider failures without an unobserved task fault.

Native acceptance (Windows and Android, shared and fallback configurations):
- Open a large library, expand folders, filter and sort, open an artist or track information page and return. Verify the covered parent retains query, selection, scroll and expansion.
- Switch composition/folder mode and import/saved folder mode, including a failed transition and rollback. Verify the active parent is not retired.
- Close a library with a slow search, folder expansion or size provider, reopen a new library and complete the old provider (including a provider ignoring cancellation). Verify no old rows, listing entries or errors republish. Cancellation must invalidate the worker reference before invoking callbacks.
- Repeat open/search/close 30 times, use a heap snapshot or weak references after asynchronous operations drain, and inspect retained folder/index/catalog objects. Do not equate process working set with live managed objects.
- Close the window while metadata, scan and size work are active. Verify cancellation and no late visual updates; a background notification analysis remains an application-owned operation on normal panel close.
- Retire a detached candidate and repeat retirement: no second cleanup or new query. Inject a throwing cancellation callback and verify independent cleanup still runs.

This increment does not change library navigation history or saved preferences, the shared UI package, information page replay retention, or settings animation lifecycle. A provider ignoring cancellation can still retain its local snapshots until it returns. No native test or measured memory improvement is claimed.

## Targeted follow-up: detached root worker and hidden list cleanup

Folder providers and detached row construction now execute off the UI owner even when the provider completes synchronously. Snapshot expanded keys before dispatch; only the completed candidate is published on the owner. Row expansion checks cancellation while flattening large trees. No change to navigation scope, root rollback, hierarchy identity, ordering or saved scroll. The existing list refresh skips hidden non-empty lists, but a forced empty replacement also releases realized bindings while hidden. The queue's existing keep-attached rule remains intact.

Acceptance: compare page.opened timing plus UI frame intervals around player → library and back with 100, 1,000 and 10,000 rows, with scan idle and running. Repeat with a synchronous in-memory root and Android document provider. Close library while catalog or scan view is visible; verify hidden tree rows are unbound, previews cancelled, and no new provider publication. Reopen, verify same order, selection and scroll behavior for import/rollback. This change addresses confirmed code-path work, not a measured improvement; native numbers are pending.
