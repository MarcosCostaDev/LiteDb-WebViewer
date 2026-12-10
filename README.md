# LiteDB Studio (web)

A browser version of [LiteDB.Studio](https://github.com/mbdavid/LiteDB.Studio). It runs the real LiteDB 5 engine inside Blazor WebAssembly, so you can open, query and edit a `.db` file without installing anything. Your file never leaves the browser.

## Features

- Open a LiteDB v5 file by picking it or dropping it, create an empty database (collation and initial size), or try the built-in sample store.
- A collection tree with the desktop context menu: database info, import JSON and rebuild on the database; query, count, explain plan, indexes, export JSON, analyze, rename and drop on each collection.
- A SQL editor (Monaco) with LiteDB syntax highlighting and completion for keywords, functions and collections. You can open several query tabs and load or save `.sql` files.
- Shortcuts: **F5** or **Ctrl+Enter** runs the query (or only the selected text), and **Ctrl+S** downloads the database.
- Results as a grid, as JSON text, or as parameters. Double-click a grid cell to edit the value in place.
- Transactions (Begin, Commit, Rollback), checkpoint, and the page debugger (`$dump`, `$page_list`, or pasted hex).
- **Download** saves the modified file. Recent databases are kept in the browser's IndexedDB. The last one can reopen when the app starts.
- Light and dark themes.

## Limits in the browser

- **Encrypted databases can't be opened.** WebAssembly has no AES. Remove the password in the desktop Studio first with `REBUILD { password: null }`.
- LiteDB v4 files must be upgraded with the desktop tools first.
- Every tab shares one engine, which runs on a single thread. That means there is only one open transaction at a time.
- Results stop at 1000 documents unless the query has its own `LIMIT`.
- `$file()` reads from the browser's in-memory file system. **Import from JSON** copies your file there for you.
- The sample database isn't saved to the recent list. Download it if you want to keep your changes.

## Run locally

Requires the .NET 10 SDK.

```bash
dotnet run --project src/LiteDb.WebViewer --launch-profile http
# open http://localhost:5239
```

To publish:

```bash
dotnet publish src/LiteDb.WebViewer -c Release -o artifacts/publish
# static site in artifacts/publish/wwwroot
```

## Deploy to GitHub Pages

`.github/workflows/deploy.yml` builds and publishes the site on every push to `main`, and can also be started by hand.

1. Push the repository to GitHub.
2. Open **Settings → Pages**. Under **Build and deployment → Source**, choose **GitHub Actions**.
3. Push to `main`, or run the workflow from the **Actions** tab.

The workflow sets `<base href>` to `/LiteDb-WebStudio/` for the published site at `https://marcoscostadev.github.io/LiteDb-WebStudio/`. It also copies `index.html` to `404.html` and adds `.nojekyll`, so the `_framework` folder gets served.

## Stack

.NET 10 Blazor WebAssembly · Microsoft Fluent UI Blazor 4 · BlazorMonaco · LiteDB 5.0.21.

`LiteDB` is a trimmer root assembly because its SQL functions are found through reflection. The full ICU data loads so that every collation culture works.
