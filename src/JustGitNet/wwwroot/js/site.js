"use strict";

// Everything works without this file; it only saves a click or two.
document.documentElement.classList.add("js");

for (const select of document.querySelectorAll("select[data-submit]")) {
    select.addEventListener("change", () => select.form.requestSubmit());
}

// Hides what does not contain every word typed so far.
for (const field of document.querySelectorAll("[data-filter]")) {
    const items = document.querySelectorAll(`${field.dataset.filter} > li`);
    const none = document.querySelector(`${field.dataset.filter}-none`);
    const plain = text => text.toLocaleLowerCase("tr").replaceAll("ı", "i");
    field.addEventListener("input", () => {
        const words = plain(field.value).split(/\s+/);
        let shown = 0;
        for (const item of items) {
            item.hidden = !words.every(word => plain(item.textContent).includes(word));
            shown += item.hidden ? 0 : 1;
        }

        none.hidden = shown > 0;
    });
}

// On a narrow screen the train, or the open tab, may stand outside the part of its line that fits.
for (const map of document.querySelectorAll(".track-map, .tabs")) {
    const here = map.querySelector("[aria-current]");
    if (here) {
        map.scrollLeft = here.offsetLeft - (map.clientWidth - here.offsetWidth) / 2;
    }
}

document.addEventListener("click", async event => {
    const button = event.target.closest("[data-copy]");
    if (!button || button.dataset.busy) {
        return;
    }

    const label = button.textContent;
    button.dataset.busy = "true";
    button.textContent = await copy(button.dataset.copy) ? "Kopyalandı" : "Kopyalanamadı";
    setTimeout(() => {
        button.textContent = label;
        delete button.dataset.busy;
    }, 1500);
});

async function copy(text) {
    // Browsers offer the clipboard only over HTTPS; the older way also works on a plain HTTP address.
    if (navigator.clipboard) {
        try {
            await navigator.clipboard.writeText(text);
            return true;
        } catch {
            // Try the older way.
        }
    }

    const field = document.createElement("textarea");
    field.value = text;
    field.className = "off-screen";
    document.body.append(field);
    const focused = document.activeElement;
    field.select();
    const copied = document.execCommand("copy");
    field.remove();
    focused?.focus();
    return copied;
}
