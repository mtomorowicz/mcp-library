// Blazor marks this element while it has no connection. Once the server has forgotten the page, only a fresh copy helps.
document.getElementById("components-reconnect-modal")?.addEventListener("components-reconnect-state-changed", event => {
    if (event.detail.state === "rejected") {
        location.reload();
    }
});

// Every address on a page is read from the root (base href), so a link that names only a place on the page, or
// nothing at all, leads to the Shelf. These mean this page. On the way down (capture), because Blazor's own click
// listener on the document was registered first and would have navigated by the time this one ran.
document.addEventListener("click", event => {
    const link = event.target instanceof Element ? event.target.closest("a.skip, #components-reconnect-modal a, #blazor-error-ui a.reload") : null;
    if (!link) {
        return;
    }

    event.preventDefault();
    if (link.classList.contains("skip")) {
        const content = document.getElementById("content");
        content?.focus();
        content?.scrollIntoView();
    } else {
        location.reload();
    }
}, true);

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
    const result = form.querySelector("[data-upload-result]");
    if (uploading) {
        // Also the form of a page that was left and opened again while the files of the first one are on their way.
        if (!form.querySelector("progress:not([hidden])")) {
            result.textContent = "An upload is still on its way. Add these files when it has finished.";
        }
        return;
    }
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
        } else if (!Array.isArray(request.response?.files)) {
            // A proxy or a sign-in page in front of the library answered, not the library.
            failed("The answer did not come from the library. Reload the page to see what was added.");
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
