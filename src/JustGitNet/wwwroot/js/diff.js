"use strict";

// The server sends each change line by line. Here it can also be laid out with the old file beside the new one.
{
    const root = document.documentElement;
    const isWide = matchMedia("(min-width: 60rem)");
    const button = document.querySelector("[data-diff-split]");
    const tables = [...document.querySelectorAll("details.file > .diff-scroll > table.diff")];
    let isWanted = false;
    try {
        isWanted = localStorage.getItem("diff") === "split";
    } catch {
        // The browser keeps nothing for this site.
    }

    button.addEventListener("click", () => {
        isWanted = !isWanted;
        show();
        try {
            if (isWanted) {
                localStorage.setItem("diff", "split");
            } else {
                localStorage.removeItem("diff");
            }
        } catch {
            // It still holds for this page.
        }
    });
    isWide.addEventListener("change", show);
    show();

    const fold = document.querySelector("[data-diff-fold]");
    fold?.addEventListener("click", () => {
        const files = [...document.querySelectorAll("details.file")];
        const isOpen = files.some(file => file.open);
        for (const file of files) {
            file.open = !isOpen;
        }

        fold.textContent = isOpen ? "Hepsini aç" : "Hepsini kapat";
    });

    // A link from the list of files must lead to something that can be seen.
    addEventListener("hashchange", unfold);
    unfold();

    function unfold() {
        const file = /^#f\d+$/.test(location.hash) && document.querySelector(location.hash);
        if (file && !file.open) {
            file.open = true;
            file.scrollIntoView();
        }
    }

    function show() {
        const isSplit = isWanted && isWide.matches;
        root.classList.toggle("split", isSplit);
        button.setAttribute("aria-pressed", isSplit);
        for (const table of tables) {
            const [lines, pairs] = table.tBodies;
            if (isSplit && !pairs) {
                table.append(split(lines));
            }

            // The first line can be one cell, which would leave the widths to chance.
            table.querySelector("colgroup")?.remove();
            if (isSplit) {
                const columns = document.createElement("colgroup");
                for (let i = 0; i < 4; i++) {
                    columns.append(document.createElement("col"));
                }

                table.prepend(columns);
            }

            lines.hidden = isSplit;
            if (table.tBodies[1]) {
                table.tBodies[1].hidden = !isSplit;
            }
        }
    }

    function split(lines) {
        const body = document.createElement("tbody");
        let removed = [];
        let added = [];
        for (const row of lines.rows) {
            if (row.className === "removed") {
                removed.push(row);
            } else if (row.className === "added") {
                added.push(row);
            } else {
                flush();
                if (row.className === "note") {
                    const note = body.insertRow();
                    note.className = "note";
                    const cell = note.insertCell();
                    cell.colSpan = 4;
                    cell.textContent = row.cells[1].textContent;
                } else {
                    add(row, row);
                }
            }
        }

        flush();
        return body;

        function flush() {
            for (let i = 0; i < Math.max(removed.length, added.length); i++) {
                add(removed[i], added[i]);
            }

            removed = [];
            added = [];
        }

        function add(before, after) {
            const row = body.insertRow();
            for (const [side, number] of [[before, 0], [after, 1]]) {
                const at = row.insertCell();
                const text = row.insertCell();
                at.className = `number ${side ? side.className : "nothing"}`;
                text.className = side ? side.className : "nothing";
                if (side) {
                    at.textContent = side.cells[number].textContent;
                    text.append(...side.cells[3].cloneNode(true).childNodes);
                }
            }
        }
    }
}
