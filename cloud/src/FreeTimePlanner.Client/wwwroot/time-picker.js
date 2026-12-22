const initialized = new WeakSet();
export function focusPicker(dialog, column) {
    if (!dialog?.isConnected) return;
    if (!initialized.has(dialog)) {
        dialog.addEventListener("keydown", event => {
            if (["ArrowUp", "ArrowDown", "Home", "End"].includes(event.key) && event.target.dataset.timeColumn) event.preventDefault();
            if (event.key !== "Tab") return;
            const buttons = [...dialog.querySelectorAll('button:not([disabled]):not([tabindex="-1"])')];
            const first = buttons[0], last = buttons[buttons.length - 1];
            if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus(); }
            else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus(); }
        });
        initialized.add(dialog);
    }
    for (const name of column === "both" ? ["minute", "hour"] : [column]) {
        const selected = dialog.querySelector(`[data-time-column="${name}"][aria-pressed="true"]`);
        selected?.scrollIntoView({block: "nearest"});
        selected?.focus({preventScroll: true});
    }
}
