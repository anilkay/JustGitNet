"use strict";

// Shortcuts for the keyboard, and a window that finds a file by its name.
{
    const head = document.querySelector("[data-repo]");
    const repo = head?.dataset.repo;
    const query = head?.dataset.branch ? `?branch=${encodeURIComponent(head.dataset.branch)}` : "";
    const places = {
        c: ["Commitler", ""], f: ["Dosyalar", "/files"], b: ["Branch'ler", "/branches"], m: ["PR'lar", "/pulls"], t: ["Tag'ler", "/tags"], p: ["Push'lar", "/pushes"], i: ["İstatistik", "/stats"],
    };
    let isGoing = false;

    document.addEventListener("keydown", event => {
        if (event.ctrlKey || event.altKey || event.metaKey || event.target.closest?.("input, select, textarea, dialog")) {
            return;
        }

        const key = event.key.toLowerCase();
        if (isGoing) {
            isGoing = false;
            if (key === "r") {
                location.assign("/");
            } else if (repo && places[key]) {
                location.assign(repo + places[key][1] + (key === "c" || key === "f" || key === "i" ? query : ""));
            }

            return;
        }

        if (key === "g") {
            isGoing = true;
            setTimeout(() => isGoing = false, 1500);
        } else if (key === "?") {
            showKeys();
        } else if (key === "t" && repo) {
            event.preventDefault();
            findFile();
        } else if (key === "/") {
            const field = document.querySelector("input[type=search]");
            if (field) {
                event.preventDefault();
                field.focus();
            } else if (repo) {
                location.assign(`${repo}/search${query}`);
            }
        }
    });
    document.addEventListener("click", event => {
        if (event.target.closest("[data-show-keys]")) {
            showKeys();
        } else if (event.target.closest("[data-find-file]")) {
            findFile();
        }
    });

    function open(title, className) {
        const dialog = element("dialog", className);
        const label = element("h2", null, title);
        label.id = "dialog-title";
        dialog.setAttribute("aria-labelledby", label.id);
        const close = element("button", "secondary small", "Kapat");
        close.type = "button";
        close.addEventListener("click", () => dialog.close());
        const top = element("div", "dialog-head");
        top.append(label, close);
        dialog.append(top);
        dialog.addEventListener("close", () => dialog.remove());
        dialog.addEventListener("click", event => {
            // The dark area around it belongs to it too.
            if (event.target === dialog) {
                dialog.close();
            }
        });
        document.body.append(dialog);
        return dialog;
    }

    function showKeys() {
        const dialog = open("Klavye kısayolları", "keys-window");
        const list = element("dl");
        const add = (keys, text) => {
            const term = element("dt");
            term.append(...keys.map(key => element("kbd", null, key)));
            list.append(term, element("dd", null, text));
        };
        add(["?"], "Bu pencere");
        add(["/"], "Aramaya geç");
        add(["g", "r"], "Repolar");
        if (repo) {
            add(["t"], "Dosya bul");
            for (const [key, [name]] of Object.entries(places)) {
                add(["g", key], name);
            }
        }

        dialog.append(list, element("p", "hint", repo ? "İki tuşlu olanlarda tuşlara art arda basın." : "Bir repo açıkken burada daha fazlası çıkar."));
        dialog.showModal();
    }

    let files = null;

    async function findFile() {
        const dialog = open("Dosya bul", "find-window");
        const field = element("input");
        const list = element("ul");
        const note = element("p", "hint", "Yükleniyor…");
        field.type = "search";
        field.placeholder = "Adının ya da yolunun bir kısmı";
        field.autocomplete = "off";
        field.spellcheck = false;
        list.id = "found-files";
        list.setAttribute("role", "listbox");
        note.setAttribute("role", "status");
        for (const [name, value] of Object.entries({ role: "combobox", "aria-label": "Dosya bul", "aria-expanded": "true", "aria-controls": list.id })) {
            field.setAttribute(name, value);
        }

        dialog.append(field, note, list);
        dialog.showModal();
        field.focus();
        let chosen = 0;
        field.addEventListener("input", show);
        field.addEventListener("keydown", event => {
            const step = { ArrowDown: 1, ArrowUp: -1 }[event.key];
            if (step && list.children.length > 0) {
                event.preventDefault();
                choose((chosen + step + list.children.length) % list.children.length);
            } else if (event.key === "Enter") {
                event.preventDefault();
                list.children[chosen]?.firstChild.click();
            }
        });

        try {
            if (!files) {
                const response = await fetch(`${repo}/file-list${query}`);
                if (!response.ok || response.redirected) {
                    throw new Error(response.status);
                }

                files = await response.json();
            }
        } catch {
            note.textContent = "Dosya listesi alınamadı. Sayfayı yenileyip yeniden deneyin.";
            return;
        }

        show();

        function show() {
            if (!files) {
                return;
            }

            const wanted = plain(field.value).replaceAll(" ", "");
            const found = files.paths.map(path => [path, rate(plain(path), wanted)]).filter(item => item[1] !== null)
                .sort((a, b) => b[1] - a[1] || a[0].length - b[0].length).slice(0, 50);
            list.replaceChildren(...found.map(([path], index) => {
                const item = element("li");
                const link = element("a");
                const at = path.lastIndexOf("/") + 1;
                item.id = `found-${index}`;
                item.setAttribute("role", "option");
                link.tabIndex = -1;
                link.href = `${repo}/files/${path.split("/").map(encodeURIComponent).join("/")}${query}`;
                link.append(element("span", "muted", path.slice(0, at)), element("strong", null, path.slice(at)));
                item.append(link);
                return item;
            }));
            note.textContent = found.length === 0 ? "Uyan dosya yok." : files.isCut ? "Repo çok büyük; dosyaların yalnızca bir kısmı aranıyor." : "↑ ↓ ile seçin, Enter ile açın.";
            choose(0);
        }

        function choose(index) {
            list.children[chosen]?.removeAttribute("aria-selected");
            chosen = index;
            const item = list.children[index];
            item?.setAttribute("aria-selected", "true");
            item?.scrollIntoView({ block: "nearest" });
            field.setAttribute("aria-activedescendant", item?.id ?? "");
        }
    }

    // Null if the letters are not all there in this order. Better if they stand together, begin a word or are in the file's own name.
    function rate(path, wanted) {
        const name = path.lastIndexOf("/") + 1;
        if (wanted && path.includes(wanted)) {
            const at = path.lastIndexOf(wanted);
            return 1000 + (at >= name ? 500 : 0) + (at === name ? 200 : 0);
        }

        let score = 0;
        let last = -2;
        for (const letter of wanted) {
            const at = path.indexOf(letter, last < 0 ? 0 : last + 1);
            if (at < 0) {
                return null;
            }

            score += (at === last + 1 ? 5 : 0) + (at === 0 || /[^\p{L}\p{N}]/u.test(path[at - 1]) ? 4 : 0) + (at >= name ? 2 : 0);
            last = at;
        }

        return score;
    }

    function plain(text) {
        return text.toLocaleLowerCase("tr").replaceAll("ı", "i");
    }

    function element(name, className, text) {
        const made = document.createElement(name);
        if (className) {
            made.className = className;
        }

        if (text) {
            made.textContent = text;
        }

        return made;
    }
}
