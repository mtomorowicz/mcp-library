// Blazor marks this element while it has no connection. Once the server has forgotten the page, only a fresh copy helps.
document.getElementById("components-reconnect-modal")?.addEventListener("components-reconnect-state-changed", event => {
    if (event.detail.state === "rejected") {
        location.reload();
    }
});

// The server reads the cookie (Hosting/Theme.cs), so the next page comes in the right theme from the start.
document.addEventListener("click", event => {
    const choice = event.target instanceof Element ? event.target.closest("[data-theme-set]") : null;
    if (choice) {
        const theme = choice.dataset.themeSet;
        document.documentElement.dataset.theme = theme;
        document.cookie = `library-theme=${theme}; path=/; max-age=31536000; samesite=lax`;
        for (const button of document.querySelectorAll("[data-theme-set]")) {
            button.setAttribute("aria-pressed", button === choice);
        }
        choice.closest("[popover]").hidePopover();
        document.dispatchEvent(new Event("themechange"));
    }
});

// Uploads. The listeners sit on the document because Blazor replaces the page content without loading this file again.
const dropZone = event => event.target instanceof Element ? event.target.closest("form[data-upload]") : null;
let uploading = false;

document.addEventListener("change", event => {
    const form = dropZone(event);
    if (form && event.target.type === "file" && event.target.files.length > 0) {
        upload(form, event.target.files);
    }
});

for (const type of ["dragenter", "dragover", "dragleave", "drop"]) {
    document.addEventListener(type, event => {
        const form = dropZone(event);
        if (!form) {
            return;
        }
        event.preventDefault();
        form.classList.toggle("over", type === "dragenter" || type === "dragover");
        if (type === "drop" && event.dataTransfer.files.length > 0) {
            upload(form, event.dataTransfer.files);
        }
    });
}

window.addEventListener("beforeunload", event => {
    if (uploading) {
        event.preventDefault();
    }
});

function upload(form, files) {
    if (uploading) {
        return;
    }
    const result = form.querySelector("[data-upload-result]");
    const progress = form.querySelector("progress");
    const input = form.querySelector("input[type=file]");
    const body = new FormData();
    for (const file of files) {
        body.append("files", file, file.name);
    }
    const count = files.length;

    const done = lines => {
        uploading = false;
        input.value = "";
        input.disabled = false;
        progress.hidden = true;
        const list = document.createElement("ul");
        for (const { text, error } of lines) {
            const line = document.createElement("li");
            line.textContent = text;
            line.className = error ? "error" : "";
            list.append(line);
        }
        result.replaceChildren(list);
    };
    const failed = text => done([{ text, error: true }]);

    // fetch cannot report how much has been sent.
    const request = new XMLHttpRequest();
    request.open("POST", form.dataset.upload);
    request.setRequestHeader("RequestVerificationToken", form.querySelector("input[name=__RequestVerificationToken]").value);
    request.responseType = "json";
    request.upload.addEventListener("progress", event => {
        progress.value = event.lengthComputable ? event.loaded / event.total : 0;
    });
    request.addEventListener("error", () => failed("The connection was lost. Nothing was added; try again."));
    request.addEventListener("load", () => {
        if (request.status === 401) {
            uploading = false;
            location.reload();
        } else if (request.status !== 200) {
            failed(request.response?.detail ?? "The server could not store the files. Nothing was added.");
        } else {
            done(request.response.files.map(file => file.error
                ? { text: `${file.name}: ${file.error}`, error: true }
                : { text: `${file.name}: uploaded`, error: false }));
        }
    });

    uploading = true;
    input.disabled = true;
    progress.hidden = false;
    progress.value = 0;
    result.textContent = `Uploading ${count} file${count === 1 ? "" : "s"}…`;
    request.send(body);
}
