function triggerFileDownload(fileName, url) {
    const anchorElement = document.createElement('a');
    anchorElement.href = url;
    anchorElement.download = fileName ?? 'file';
    anchorElement.click();
    anchorElement.remove();
}

// Downloads what the URL answers with, or calls the .NET method with the reason if the server refuses. In a hidden frame,
// because there the browser downloads a file as it comes, however large, but loads a refusal as a page.
function downloadOrReport(url, dotNetReference, refusedMethod) {
    const frame = document.createElement('iframe');
    frame.hidden = true;
    frame.addEventListener('load', () => {
        let reason = null;

        try {
            if (frame.contentWindow.location.href === 'about:blank')
                return;

            reason = JSON.parse(frame.contentDocument.body.textContent).detail ?? null;
        } catch {
            // Shown in a way scripts can't read, e.g. Firefox's JSON viewer.
        }

        frame.remove();
        dotNetReference.invokeMethodAsync(refusedMethod, reason);
    });
    frame.src = url;
    document.body.appendChild(frame);
}

function downloadJsonText(fileName, jsonText) {
    var anchorElement = document.createElement('a')
    anchorElement.href = "data:text/plain;charset=utf-8," + encodeURIComponent(jsonText.toString())
    anchorElement.download = fileName ?? 'file'
    anchorElement.click()
    anchorElement.remove()
}