"use strict";

// Loaded before the page is drawn, so that it does not flash in the other theme.
{
    const root = document.documentElement;
    const system = matchMedia("(prefers-color-scheme: dark)");
    const systemTheme = () => system.matches ? "dark" : "light";

    try {
        apply(localStorage.getItem("theme"));
    } catch {
        // The browser keeps nothing for this site; the device's setting is used.
    }

    document.addEventListener("click", event => {
        if (!event.target.closest("[data-theme-toggle]")) {
            return;
        }

        // Choosing what the device already uses means following the device again.
        const chosen = (root.dataset.theme ?? systemTheme()) === "dark" ? "light" : "dark";
        const theme = chosen === systemTheme() ? null : chosen;
        apply(theme);
        try {
            if (theme) {
                localStorage.setItem("theme", theme);
            } else {
                localStorage.removeItem("theme");
            }
        } catch {
            // It still holds for this page.
        }
    });

    function apply(theme) {
        if (theme === "light" || theme === "dark") {
            root.dataset.theme = theme;
        } else {
            delete root.dataset.theme;
        }
    }
}
