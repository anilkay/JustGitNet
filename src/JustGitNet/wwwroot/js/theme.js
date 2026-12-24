"use strict";

// Loaded before the page is drawn, so that it does not flash in the other theme or jump when the lessons appear.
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

    // Teaching mode: short lessons that are on every page but hidden until someone asks for them.
    try {
        root.toggleAttribute("data-teach", localStorage.getItem("teach") === "on");
    } catch {
        // They stay hidden.
    }

    document.addEventListener("DOMContentLoaded", showTeaching);
    document.addEventListener("click", event => {
        if (!event.target.closest("[data-teach-toggle]")) {
            return;
        }

        const isOn = root.toggleAttribute("data-teach");
        showTeaching();
        try {
            if (isOn) {
                localStorage.setItem("teach", "on");
            } else {
                localStorage.removeItem("teach");
            }
        } catch {
            // It still holds for this page.
        }
    });

    function showTeaching() {
        for (const button of document.querySelectorAll("[data-teach-toggle]")) {
            button.setAttribute("aria-pressed", root.hasAttribute("data-teach"));
        }
    }

    function apply(theme) {
        if (theme === "light" || theme === "dark") {
            root.dataset.theme = theme;
        } else {
            delete root.dataset.theme;
        }
    }
}
