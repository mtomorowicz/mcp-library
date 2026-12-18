// Blazor marks this element while it has no connection. Once the server has forgotten the page, only a fresh copy helps.
document.getElementById("components-reconnect-modal")?.addEventListener("components-reconnect-state-changed", event => {
    if (event.detail.state === "rejected") {
        location.reload();
    }
});
