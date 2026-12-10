// Browser-side helpers for LiteDB Studio (web). Loaded as an ES module through IJSRuntime.

// ---------------------------------------------------------------------------
// Files
// ---------------------------------------------------------------------------

/** Triggers a browser download of the given bytes (Uint8Array, marshalled from byte[]). */
export function downloadBytes(fileName, bytes, contentType) {
    const blob = new Blob([bytes], { type: contentType || "application/octet-stream" });
    const url = URL.createObjectURL(blob);
    const a = document.createElement("a");
    a.href = url;
    a.download = fileName;
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}

/** Opens the native file picker of an <input type=file> found by id. */
export function clickElement(id) {
    document.getElementById(id)?.click();
}

/** Resolves after the browser has painted, so a "Running" state is visible before blocking work. */
export function nextPaint() {
    return new Promise(resolve => requestAnimationFrame(() => setTimeout(resolve, 0)));
}

/** Focuses the first element matching the selector once it exists (used for menus). */
export function focusFirst(selector) {
    requestAnimationFrame(() => document.querySelector(selector)?.focus());
}

export function viewportSize() {
    return [window.innerWidth, window.innerHeight];
}

// ---------------------------------------------------------------------------
// Recent databases (IndexedDB) + settings (localStorage)
// ---------------------------------------------------------------------------

const DB_NAME = "litedb-studio";
const STORE = "databases";

function openStore() {
    return new Promise((resolve, reject) => {
        const req = indexedDB.open(DB_NAME, 1);
        req.onupgradeneeded = () => {
            const store = req.result.createObjectStore(STORE, { keyPath: "id" });
            store.createIndex("savedAt", "savedAt");
        };
        req.onsuccess = () => resolve(req.result);
        req.onerror = () => reject(req.error);
    });
}

function tx(mode, work) {
    return openStore().then(db => new Promise((resolve, reject) => {
        const t = db.transaction(STORE, mode);
        const store = t.objectStore(STORE);
        let result;
        Promise.resolve(work(store, r => result = r)).catch(reject);
        t.oncomplete = () => { db.close(); resolve(result); };
        t.onerror = () => { db.close(); reject(t.error); };
        t.onabort = () => { db.close(); reject(t.error); };
    }));
}

/** Lists recent databases (metadata only, newest first). */
export function recentList() {
    return tx("readonly", (store, done) => {
        const items = [];
        store.openCursor().onsuccess = e => {
            const cursor = e.target.result;
            if (cursor) {
                const v = cursor.value;
                items.push({ id: v.id, name: v.name, size: v.size, savedAt: v.savedAt, readOnly: !!v.readOnly });
                cursor.continue();
            } else {
                items.sort((a, b) => b.savedAt - a.savedAt);
                done(items);
            }
        };
    });
}

/** Stores (or replaces) a database copy, then trims the list to maxItems. */
export async function recentPut(id, name, readOnly, bytes, maxItems) {
    await tx("readwrite", store => {
        store.put({ id, name, readOnly, size: bytes.length, savedAt: Date.now(), bytes });
    });
    const items = await recentList();
    const extra = items.slice(Math.max(1, maxItems));
    if (extra.length) {
        await tx("readwrite", store => extra.forEach(x => store.delete(x.id)));
    }
}

/** Updates only the timestamp, so a reopened database moves to the top. */
export function recentTouch(id) {
    return tx("readwrite", store => {
        const req = store.get(id);
        req.onsuccess = () => {
            if (req.result) {
                req.result.savedAt = Date.now();
                store.put(req.result);
            }
        };
    });
}

/** Returns the stored bytes of a database, or null. */
export function recentGet(id) {
    return tx("readonly", (store, done) => {
        const req = store.get(id);
        req.onsuccess = () => done(req.result ? req.result.bytes : null);
    });
}

export function recentDelete(id) {
    return tx("readwrite", store => { store.delete(id); });
}

export function recentClear() {
    return tx("readwrite", store => { store.clear(); });
}

export function settingsGet(key) {
    return localStorage.getItem("litedb-studio:" + key);
}

export function settingsSet(key, value) {
    if (value === null || value === undefined) localStorage.removeItem("litedb-studio:" + key);
    else localStorage.setItem("litedb-studio:" + key, value);
}

// ---------------------------------------------------------------------------
// Keyboard: F5 / Ctrl+Enter run, Ctrl+S save SQL, Ctrl+O open
// Captured on window so they work inside Monaco and stop the browser default.
// ---------------------------------------------------------------------------

let keyHandler = null;

export function registerShortcuts(dotnetRef) {
    unregisterShortcuts();
    keyHandler = e => {
        // Leave dialogs alone.
        if (document.querySelector("fluent-dialog:not([hidden])")) return;
        let action = null;
        if (e.key === "F5" && !e.ctrlKey && !e.shiftKey) action = "run";
        else if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) action = "run";
        else if ((e.ctrlKey || e.metaKey) && !e.shiftKey && e.key.toLowerCase() === "s") action = "save-sql";
        if (!action) return;
        e.preventDefault();
        e.stopPropagation();
        dotnetRef.invokeMethodAsync("OnShortcutAsync", action);
    };
    window.addEventListener("keydown", keyHandler, true);
}

export function unregisterShortcuts() {
    if (keyHandler) window.removeEventListener("keydown", keyHandler, true);
    keyHandler = null;
}

// ---------------------------------------------------------------------------
// Monaco: LiteDB SQL language, completion and themes
// ---------------------------------------------------------------------------

let languageRegistered = false;
let completionItems = [];

/**
 * Registers the "litedb-sql" language. Keyword groups come from the original
 * LiteDB Studio SQL-Mode.xshd definition, parsed in .NET.
 */
export function registerSqlLanguage(groups) {
    if (languageRegistered || !window.monaco) return;
    languageRegistered = true;

    const upper = list => list.map(x => x.toUpperCase());

    monaco.languages.register({ id: "litedb-sql", extensions: [".sql"], aliases: ["LiteDB SQL"] });
    monaco.languages.setLanguageConfiguration("litedb-sql", {
        comments: { lineComment: "--" },
        brackets: [["{", "}"], ["[", "]"], ["(", ")"]],
        autoClosingPairs: [
            { open: "{", close: "}" }, { open: "[", close: "]" }, { open: "(", close: ")" },
            { open: "'", close: "'", notIn: ["string"] }, { open: "\"", close: "\"", notIn: ["string"] }
        ],
        wordPattern: /(-?\d*\.\d\w*)|([$@]?[\w$]+)/g
    });
    monaco.languages.setMonarchTokensProvider("litedb-sql", {
        ignoreCase: true,
        keywords: upper(groups.keywords),
        methods: upper(groups.methods),
        values: upper(groups.values),
        wordOps: upper(groups.wordOperators),
        tokenizer: {
            root: [
                [/--.*$/, "comment"],
                [/'/, { token: "string.quote", next: "@sqString" }],
                [/"/, { token: "string.quote", next: "@dqString" }],
                [/@[\w$]*/, "variable"],
                [/\$[\w$]*/, "type.identifier"],
                [/[a-zA-Z_][\w]*/, {
                    cases: {
                        "@keywords": "keyword",
                        "@wordOps": "operator.word",
                        "@values": "constant",
                        "@methods": "predefined",
                        "@default": "identifier"
                    }
                }],
                [/\d+(\.\d+)?([eE][-+]?\d+)?/, "number"],
                [/[{}()\[\]]/, "@brackets"],
                [/[<>=!%&+\-*/|~^:;,.]/, "operator"],
                [/\s+/, "white"]
            ],
            sqString: [[/[^']+/, "string"], [/''/, "string"], [/'/, { token: "string.quote", next: "@pop" }]],
            dqString: [[/[^"]+/, "string"], [/""/, "string"], [/"/, { token: "string.quote", next: "@pop" }]]
        }
    });

    monaco.languages.registerCompletionItemProvider("litedb-sql", {
        provideCompletionItems: (model, position) => {
            const word = model.getWordUntilPosition(position);
            const range = {
                startLineNumber: position.lineNumber, endLineNumber: position.lineNumber,
                startColumn: word.startColumn, endColumn: word.endColumn
            };
            const K = monaco.languages.CompletionItemKind;
            const kinds = { method: K.Function, keyword: K.Keyword, collection: K.Class, system: K.Module };
            return {
                suggestions: completionItems.map(x => ({
                    label: x.label,
                    kind: kinds[x.kind] ?? K.Text,
                    detail: x.detail || undefined,
                    insertText: x.label,
                    sortText: (x.kind === "collection" ? "0" : x.kind === "keyword" ? "1" : x.kind === "method" ? "2" : "3") + x.label,
                    range
                }))
            };
        }
    });

    // Text results contain /* n */ separators: keep JSON highlighting, drop validation.
    monaco.languages.json?.jsonDefaults?.setDiagnosticsOptions({ validate: false, allowComments: true });
}

/** Replaces the completion list (keywords, methods, collections). */
export function setCompletionItems(items) {
    completionItems = items || [];
}

/** Defines and applies a Monaco theme that sits on the current Fluent layer colour. */
export function applyMonacoTheme(dark) {
    document.documentElement.dataset.theme = dark ? "dark" : "light";
    if (!window.monaco) return;
    const css = getComputedStyle(document.body);
    const layer = (css.getPropertyValue("--neutral-layer-1") || (dark ? "#272727" : "#ffffff")).trim();
    const rules = dark
        ? [
            { token: "keyword", foreground: "7FB8F0", fontStyle: "bold" },
            { token: "predefined", foreground: "D7A6F0" },
            { token: "operator.word", foreground: "A9B1BA" },
            { token: "constant", foreground: "A9B1BA" },
            { token: "type.identifier", foreground: "5FD0C4" },
            { token: "variable", foreground: "E8C07A" }
        ]
        : [
            { token: "keyword", foreground: "0B5CAD", fontStyle: "bold" },
            { token: "predefined", foreground: "8A2BB5" },
            { token: "operator.word", foreground: "5F6B76" },
            { token: "constant", foreground: "5F6B76" },
            { token: "type.identifier", foreground: "0F766E" },
            { token: "variable", foreground: "9A5B00" }
        ];
    monaco.editor.defineTheme("litedb", {
        base: dark ? "vs-dark" : "vs",
        inherit: true,
        rules,
        colors: {
            "editor.background": layer,
            "editorGutter.background": layer,
            "minimap.background": layer
        }
    });
    monaco.editor.setTheme("litedb");
}

// ---------------------------------------------------------------------------
// Page debugger: delegate clicks on page/list links to .NET
// ---------------------------------------------------------------------------

export function attachDebuggerLinks(element, dotnetRef) {
    if (!element || element.__litedbLinks) return;
    element.__litedbLinks = true;
    element.addEventListener("click", e => {
        const link = e.target.closest("[data-page],[data-list],[data-anchor]");
        if (!link || !element.contains(link)) return;
        e.preventDefault();
        if (link.dataset.page !== undefined || link.dataset.list !== undefined) {
            dotnetRef.invokeMethodAsync("OnDebuggerLinkAsync",
                link.dataset.page !== undefined ? parseInt(link.dataset.page, 10) : -1,
                link.dataset.list !== undefined ? parseInt(link.dataset.list, 10) : -1,
                link.dataset.anchor ?? null);
        } else {
            scrollToSegment(element, link.dataset.anchor);
        }
    });
}

export function scrollToSegment(element, anchor) {
    if (!element || anchor === null || anchor === undefined) return;
    const target = element.querySelector(`[data-seg="${CSS.escape(String(anchor))}"]`);
    if (!target) return;
    target.scrollIntoView({ block: "center", behavior: "smooth" });
    target.classList.remove("flash");
    void target.offsetWidth;
    target.classList.add("flash");
}
