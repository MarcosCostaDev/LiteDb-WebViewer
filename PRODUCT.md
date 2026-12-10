# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Stack

Blazor WebAssembly (standalone, .NET 10) with Microsoft Fluent UI Blazor v4, Monaco editor, and the LiteDB 5 engine running in the browser. Deployed as static files to GitHub Pages via GitHub Actions. (Chosen by the user: "blazor webassembly project", "github pages"; Fluent UI Blazor chosen over Bootstrap 5 — use only one UI framework.)

## Users

Two audiences, weighted equally (confirmed):

- **Developers** who use LiteDB in their own apps and need to open a `.db` file on any machine, without installing the Windows-only desktop LiteDB Studio, to inspect collections, run queries, fix data, and download the file back.
- **Learners / evaluators** trying LiteDB's SQL dialect in the browser with a sample database, without bringing a file of their own.

## Product Purpose

A browser port of LiteDB Studio (the WinForms desktop GUI for LiteDB v5): the same feature set — collection tree, multi-tab SQL editor with completion, grid/text/parameters result views, inline grid editing, transactions, checkpoint, page debugger — but running entirely client-side in WebAssembly. Success: a developer can drop a `.db` file in, do what they would do in the desktop Studio, and get the modified file back.

## Positioning

The real LiteDB engine runs inside the page. The database file never leaves the user's machine; there is no server.

## Operating Context

- Files come from the user's disk (picker or drag-and-drop) and go back out as downloads. SQL scripts load and save the same way.
- Recently opened databases are kept in browser storage (IndexedDB) between visits, with a recent list, a "load last database on startup" option, and a way to clear them (confirmed).
- Used on desktop browsers next to an IDE; keyboard-driven (F5 / Ctrl+Enter to run, Ctrl+Space for completion).

## Capabilities and Constraints

- Everything runs in one browser thread: a long query blocks the UI until it finishes. Transactions are shared across query tabs (the desktop Studio had one thread, and so one transaction, per tab).
- Encrypted (password-protected) databases need AES, which .NET does not support in the browser. They cannot be opened, and the app must say so plainly.
- `$file(...)` SQL import/export points at the WebAssembly virtual filesystem, not the user's disk; collection export/import to JSON is offered as download/upload actions instead.
- Results are capped at 1000 documents unless the query has its own LIMIT (same as desktop Studio).
- UI language: English.

## Brand Commitments

Name: "LiteDB Studio" (web). It continues the open-source LiteDB.Studio project (MIT); its app icon, SQL keyword definitions (SQL-Mode.xshd) and page-dump debugger are carried over; toolbar and tree icons come from Fluent UI System Icons.

## Evidence on Hand

- Original source: `../LiteDb-studio/LiteDB.Studio` (WinForms), icons in its `Resources/`.
- No users, testimonials, or metrics exist; none may be invented.

## Product Principles

1. Parity with the desktop Studio first. A user of the original should find every command where they expect it.
2. The file is the user's. Never upload it, and always make getting the modified file back obvious.
3. Fail loudly and specifically: query errors show the position in the SQL; unsupported features (encryption) say why.
4. Keyboard-first and dense: this is a work tool, not a showcase.
