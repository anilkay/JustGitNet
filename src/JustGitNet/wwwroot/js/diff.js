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
    writeOnLines();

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
        // Side by side, the row with this id is hidden and another one shows the same.
        const said = /^#(s\d+|yaz)$/.test(location.hash) && [...document.querySelectorAll(`${location.hash}, [data-at="${location.hash.slice(1)}"]`)].find(place => place.offsetParent);
        if (said) {
            said.scrollIntoView({ block: "center" });
        }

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
                if (row.className === "said") {
                    const said = row.cloneNode(true);
                    for (const place of [said, ...said.querySelectorAll("[id]")]) {
                        if (place.id) {
                            place.dataset.at = place.id;
                            place.removeAttribute("id");
                        }
                    }

                    body.append(said);
                } else if (row.className === "note") {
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
                    const link = side.cells[number].querySelector("a");
                    at.append(link ? link.cloneNode(true) : side.cells[number].textContent);
                    text.append(...side.cells[3].cloneNode(true).childNodes);
                }
            }
        }
    }
    // In a pull request the number of a line leads to a form for a comment. Here it opens without loading the page again.
    function writeOnLines() {
        const template = document.getElementById("line-form");
        if (!template) {
            return;
        }

        // One stop for the Tab key in each file; the arrow keys go from line to line.
        const linksOf = place => [...place.querySelectorAll("td.number a")].filter(link => link.offsetParent);
        const reset = () => {
            for (const table of tables) {
                linksOf(table).forEach((link, index) => link.tabIndex = index === 0 ? 0 : -1);
            }
        };
        reset();
        button.addEventListener("click", reset);
        document.addEventListener("keydown", event => {
            const step = { ArrowDown: 1, ArrowUp: -1 }[event.key];
            const link = step && event.target.closest?.("td.number a");
            if (link) {
                event.preventDefault();
                const links = linksOf(link.closest("table"));
                const next = links[links.indexOf(link) + step];
                if (next) {
                    link.tabIndex = -1;
                    next.tabIndex = 0;
                    next.focus();
                }
            }
        });

        document.addEventListener("click", event => {
            const closing = event.target.closest("[data-close-form]");
            if (closing) {
                event.preventDefault();
                const row = closing.closest("tr");
                row.previousElementSibling?.querySelector("td.number a")?.focus();
                row.remove();
                return;
            }

            const link = event.target.closest("td.number a");
            if (!link || event.ctrlKey || event.metaKey || event.shiftKey) {
                return;
            }

            event.preventDefault();
            let row = link.closest("tr");
            while (row.nextElementSibling?.className === "said") {
                row = row.nextElementSibling;
            }

            if (!row.querySelector(".line-form")) {
                const [, side, line] = /-([no])(\d+)/.exec(link.getAttribute("href"));
                const place = document.createElement("tr");
                const cell = place.insertCell();
                const inner = document.createElement("div");
                place.className = "said";
                cell.colSpan = 4;
                inner.className = "said-in";
                inner.append(template.content.cloneNode(true));
                cell.append(inner);
                row.after(place);
                const form = inner.querySelector("form");
                form.elements.path.value = link.closest("table").dataset.path;
                form.elements.side.value = side === "o" ? "old" : "new";
                form.elements.line.value = line;
                row = place;
            }

            row.querySelector("textarea").focus();
        });
    }
}
